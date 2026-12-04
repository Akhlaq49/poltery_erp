using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Poultry.Infrastructure.Database;

/// <summary>
/// Database backup and restore without external tools (replaces pg_dump/pg_restore, which do not exist on the
/// SQL Server host). A backup is a gzip-compressed JSON-lines file: a header line, then for every table a line with
/// its columns followed by one line per row (values as strings in invariant format, or null).
/// A restore replaces the contents of every table in one transaction, with foreign keys checked again at the end.
/// </summary>
public static class SqlServerBackup
{
    private const string Format = "poultry-sqlserver-backup";

    public static async Task DumpAsync(string connectionString, string path, Func<string, Task>? log = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tables = await TablesAsync(connection, transaction);
        await using var file = File.Create(path);
        await using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(gzip, new UTF8Encoding(false));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { format = Format, version = 1, createdAt = DateTime.UtcNow, tables = tables.Count }));
        foreach (var table in tables)
        {
            await using var command = new SqlCommand($"SELECT * FROM [{table}]", connection, transaction) { CommandTimeout = 0 };
            await using var reader = await command.ExecuteReaderAsync();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            var rows = new List<string?[]>();
            while (await reader.ReadAsync())
            {
                var row = new string?[columns.Length];
                for (var i = 0; i < columns.Length; i++)
                    row[i] = reader.IsDBNull(i) ? null : ToText(reader.GetValue(i));
                rows.Add(row);
            }
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { table, columns, rows = rows.Count }));
            foreach (var row in rows)
                await writer.WriteLineAsync(JsonSerializer.Serialize(row));
            if (log is not null)
                await log($"dumped {table} ({rows.Count} rows)\n");
        }
        await transaction.CommitAsync();
    }

    /// <summary>Returns 0 on success, 1 on failure (like a process exit code); progress and errors go to the log.</summary>
    public static async Task<int> RestoreAsync(string connectionString, string path, Func<string, string, Task>? log = null)
    {
        Task Log(string type, string text) => log is null ? Task.CompletedTask : log(type, text);
        try
        {
            var data = await ReadAsync(path);
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
            var tables = await TablesAsync(connection, transaction);
            async Task Exec(string sql)
            {
                await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
                await command.ExecuteNonQueryAsync();
            }
            foreach (var table in tables)
                await Exec($"ALTER TABLE [{table}] NOCHECK CONSTRAINT ALL");
            foreach (var table in tables)
                await Exec($"DELETE FROM [{table}]");
            foreach (var (table, (columns, rows)) in data)
            {
                if (!tables.Contains(table))
                {
                    await Log("stderr", $"skipping unknown table {table}\n");
                    continue;
                }
                var target = new DataTable();
                await using (var schema = new SqlCommand($"SELECT TOP 0 * FROM [{table}]", connection, transaction))
                await using (var reader = await schema.ExecuteReaderAsync())
                    target.Load(reader);
                foreach (DataColumn column in target.Columns)
                {
                    column.AllowDBNull = true;
                    column.ReadOnly = false;
                    column.AutoIncrement = false;
                }
                target.Constraints.Clear();
                var indexes = columns.Select(c => target.Columns.Contains(c) ? target.Columns[c]!.Ordinal : -1).ToArray();
                foreach (var row in rows)
                {
                    var values = new object?[target.Columns.Count];
                    for (var i = 0; i < values.Length; i++)
                        values[i] = DBNull.Value;
                    for (var i = 0; i < columns.Length; i++)
                        if (indexes[i] >= 0)
                            values[indexes[i]] = row[i] is null ? DBNull.Value : FromText(row[i]!, target.Columns[indexes[i]].DataType);
                    target.Rows.Add(values);
                }
                using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.KeepNulls, transaction)
                {
                    DestinationTableName = $"[{table}]", BulkCopyTimeout = 0
                };
                foreach (DataColumn column in target.Columns)
                    bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                await bulk.WriteToServerAsync(target);
                await Log("stdout", $"restored {table} ({rows.Count} rows)\n");
            }
            foreach (var table in tables)
                await Exec($"ALTER TABLE [{table}] WITH CHECK CHECK CONSTRAINT ALL");
            await transaction.CommitAsync();
            return 0;
        }
        catch (Exception e)
        {
            await Log("stderr", e.Message + "\n");
            return 1;
        }
    }

    private static async Task<Dictionary<string, (string[] Columns, List<string?[]> Rows)>> ReadAsync(string path)
    {
        await using var file = File.OpenRead(path);
        var magic = new byte[2];
        if (await file.ReadAsync(magic) < 2 || magic[0] != 0x1f || magic[1] != 0x8b)
            throw new InvalidDataException("This file is not a backup created by this application (unsupported format).");
        file.Position = 0;
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var header = JsonDocument.Parse(await reader.ReadLineAsync() ?? "{}").RootElement;
        if (!header.TryGetProperty("format", out var format) || format.GetString() != Format)
            throw new InvalidDataException("This file is not a backup created by this application (unsupported format).");
        var result = new Dictionary<string, (string[], List<string?[]>)>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Length == 0)
                continue;
            var section = JsonDocument.Parse(line).RootElement;
            var table = section.GetProperty("table").GetString()!;
            var columns = section.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray();
            var count = section.GetProperty("rows").GetInt32();
            var rows = new List<string?[]>(count);
            for (var i = 0; i < count; i++)
                rows.Add(JsonSerializer.Deserialize<string?[]>(await reader.ReadLineAsync() ?? "[]")!);
            result[table] = (columns, rows);
        }
        return result;
    }

    private static async Task<List<string>> TablesAsync(SqlConnection connection, SqlTransaction transaction)
    {
        await using var command = new SqlCommand(
            "SELECT name FROM sys.tables WHERE is_ms_shipped = 0 AND schema_id = SCHEMA_ID('dbo') ORDER BY name", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new List<string>();
        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));
        return tables;
    }

    private static string ToText(object value) => value switch
    {
        DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        byte[] bytes => Convert.ToBase64String(bytes),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static object FromText(string text, Type type)
    {
        if (type == typeof(string)) return text;
        if (type == typeof(DateTime)) return DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        if (type == typeof(DateTimeOffset)) return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
        if (type == typeof(bool)) return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
        if (type == typeof(byte[])) return Convert.FromBase64String(text);
        if (type == typeof(Guid)) return Guid.Parse(text);
        return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
    }
}
