using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Poultry.Infrastructure.Database;

/// <summary>Marks a string that already contains JSON (jsonb columns) so it is written verbatim.</summary>
public sealed record RawJson(string Json);

/// <summary>JS undefined in Prisma data objects: the column is omitted.</summary>
public sealed class Undefined
{
    public static readonly Undefined Value = new();
    private Undefined() { }
}

/// <summary>Wraps a value so it is bound as jsonb.</summary>
public sealed record JsonbValue(object? Value);

/// <summary>A result row keyed by column name (camelCase, as in the Prisma schema).</summary>
public sealed class Row : Dictionary<string, object?>
{
    public Row() : base(StringComparer.Ordinal) { }

    public string Str(string key) => this[key] as string ?? "";
    public string? StrN(string key) => TryGetValue(key, out var v) ? v as string : null;
    public decimal Dec(string key) => this[key] is decimal d ? d : Convert.ToDecimal(this[key] ?? 0m, CultureInfo.InvariantCulture);
    public decimal? DecN(string key) => TryGetValue(key, out var v) && v is not null ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : null;
    /// <summary>Decimal#toNumber()</summary>
    public double Num(string key) => TryGetValue(key, out var v) && v is not null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0;
    public double? NumN(string key) => TryGetValue(key, out var v) && v is not null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : null;
    public DateTime Date(string key) => (DateTime)this[key]!;
    public DateTime? DateN(string key) => TryGetValue(key, out var v) ? v as DateTime? : null;
    public bool Bool(string key) => this[key] is true;
    public int Int(string key) => Convert.ToInt32(this[key], CultureInfo.InvariantCulture);
    public long Long(string key) => Convert.ToInt64(this[key], CultureInfo.InvariantCulture);

    /// <summary>Copy with only the requested keys (Prisma select), in the given order.</summary>
    public Row Pick(params string[] keys)
    {
        var row = new Row();
        foreach (var k in keys)
            row[k] = TryGetValue(k, out var v) ? v : null;
        return row;
    }

    public Row With(string key, object? value)
    {
        this[key] = value;
        return this;
    }

    public Row Without(params string[] keys)
    {
        var row = new Row();
        foreach (var (k, v) in this)
            if (!keys.Contains(k))
                row[k] = v;
        return row;
    }

    public Row Clone()
    {
        var row = new Row();
        foreach (var (k, v) in this)
            row[k] = v;
        return row;
    }
}

/// <summary>
/// Thin SQL Server wrapper used by the ported services. One instance = one connection, optionally inside a transaction.
/// Statements are written in the PostgreSQL style of the original queries and translated by <see cref="SqlServerDialect"/>.
/// Timestamps are stored as UTC wall-clock values in datetime2(3) columns, like Prisma does.
/// String lists (Prisma String[]) and Json columns are stored as JSON text in nvarchar(max) columns.
/// </summary>
public sealed class Db : IAsyncDisposable
{
    private readonly SqlConnection _connection;
    private SqlTransaction? _transaction;
    private readonly bool _ownsConnection;

    private Db(SqlConnection connection, SqlTransaction? transaction, bool ownsConnection)
    {
        _connection = connection;
        _transaction = transaction;
        _ownsConnection = ownsConnection;
    }

    public static async Task<Db> OpenAsync(Poultry.Application.Database.IDatabaseConnectionFactory factory, CancellationToken ct = default)
    {
        var connection = (SqlConnection)await factory.OpenConnectionAsync(ct);
        return new Db(connection, null, true) { Factory = factory };
    }

    public Poultry.Application.Database.IDatabaseConnectionFactory? Factory { get; private init; }

    /// <summary>
    /// The global Prisma client (not the interactive transaction). Some original helpers (e.g. generateNumber)
    /// query through it even when called inside a transaction, so they do not see uncommitted rows.
    /// </summary>
    public async Task<T> GlobalAsync<T>(Func<Db, Task<T>> work)
    {
        if (_transaction is null || Factory is null)
            return await work(this);
        await using var separate = await OpenAsync(Factory);
        // Without READ_COMMITTED_SNAPSHOT a plain read would wait for this request's own open transaction (a deadlock
        // SQL Server cannot detect). Reads on the separate connection then skip locked rows, which, like PostgreSQL's
        // snapshot, leaves out the uncommitted ones.
        _snapshotReads ??= await separate.ScalarAsync<bool>(
            "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()");
        separate.SkipLockedRows = _snapshotReads != true;
        return await work(separate);
    }

    private static bool? _snapshotReads;

    /// <summary>True on a global-client connection when the database has no row versioning: use <see cref="ReadPast"/>.</summary>
    public bool SkipLockedRows { get; private set; }

    /// <summary>Table hint for reads that must not wait for uncommitted rows (empty when row versioning is on).</summary>
    public string ReadPast => SkipLockedRows ? " WITH (READPAST)" : "";

    /// <summary>updateMany: UPDATE "Table" SET ... WHERE {where}; maintains updatedAt like Prisma.</summary>
    public Task<int> UpdateManyAsync(string table, string where, object? args, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        var data = values.Where(kv => kv.Value is not Undefined).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (TableColumns.HasUpdatedAt(table) && !data.ContainsKey("updatedAt"))
            data["updatedAt"] = Poultry.Domain.Dates.UtcNow;
        CheckEnums(table, data);
        var parameters = Arguments(args).ToDictionary(a => a.Name, a => a.Value);
        var sets = new List<string>();
        var i = 0;
        foreach (var (column, value) in data)
        {
            var name = "__set" + i;
            sets.Add($"\"{column}\" = @{name}");
            parameters[name] = value;
            i++;
        }
        return ExecAsync($"UPDATE \"{table}\" SET {string.Join(", ", sets)} WHERE {where}", parameters, ct);
    }

    /// <summary>Shorthand for updateMany({ where, data: { isArchived } }).</summary>
    public Task<int> SetArchivedAsync(string table, string where, object? args, bool archived) =>
        UpdateManyAsync(table, where, args, new Dictionary<string, object?> { ["isArchived"] = archived });

    public bool InTransaction => _transaction is not null;

    /// <summary>prisma.$transaction(async tx => ...) — runs on this connection; rolls back on exception.</summary>
    public async Task<T> TransactionAsync<T>(Func<Db, Task<T>> work, CancellationToken ct = default)
    {
        if (_transaction is not null)
            return await work(this);
        _transaction = (SqlTransaction)await _connection.BeginTransactionAsync(ct);
        try
        {
            var result = await work(this);
            await _transaction.CommitAsync(ct);
            return result;
        }
        catch
        {
            try { await _transaction.RollbackAsync(CancellationToken.None); } catch { }
            throw;
        }
        finally
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public Task TransactionAsync(Func<Db, Task> work, CancellationToken ct = default) =>
        TransactionAsync<bool>(async db => { await work(db); return true; }, ct);

    public async Task<List<Row>> QueryAsync(string sql, object? args = null, CancellationToken ct = default)
    {
        await using var command = Create(sql, args);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<Row>();
        var names = new string[reader.FieldCount];
        for (var i = 0; i < reader.FieldCount; i++)
            names[i] = reader.GetName(i);
        while (await reader.ReadAsync(ct))
        {
            var row = new Row();
            for (var i = 0; i < names.Length; i++)
                row[names[i]] = ReadValue(reader, i, names[i]);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<Row?> FirstAsync(string sql, object? args = null, CancellationToken ct = default) =>
        (await QueryAsync(sql, args, ct)).FirstOrDefault();

    public async Task<T?> ScalarAsync<T>(string sql, object? args = null, CancellationToken ct = default)
    {
        await using var command = Create(sql, args);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null or DBNull)
            return default;
        if (value is T t)
            return t;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
    }

    public async Task<int> ExecAsync(string sql, object? args = null, CancellationToken ct = default)
    {
        await using var command = Create(sql, args);
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>INSERT INTO "Table" (...) VALUES (...) RETURNING * — id/createdAt/updatedAt are filled like Prisma's client.</summary>
    public async Task<Row> InsertAsync(string table, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        var data = PrepareInsert(table, values);
        CheckEnums(table, data);
        var columns = data.Keys.ToList();
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) OUTPUT INSERTED.* " +
                  $"VALUES ({string.Join(", ", columns.Select((c, i) => "@p" + i))})";
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        for (var i = 0; i < columns.Count; i++)
            command.Parameters.Add(ToParameter("p" + i, data[columns[i]]));
        return (await ReadAll(command, ct)).First();
    }

    /// <summary>createMany: inserts each row (no RETURNING needed by callers).</summary>
    public async Task InsertManyAsync(string table, IEnumerable<IDictionary<string, object?>> rows, CancellationToken ct = default)
    {
        foreach (var row in rows)
            await InsertAsync(table, row, ct);
    }

    /// <summary>UPDATE "Table" SET ... WHERE id = @id RETURNING * (updatedAt maintained like Prisma).</summary>
    public async Task<Row?> UpdateByIdAsync(string table, string id, IDictionary<string, object?> values, CancellationToken ct = default)
    {
        var data = values.Where(kv => kv.Value is not Undefined).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (TableColumns.HasUpdatedAt(table) && !data.ContainsKey("updatedAt"))
            data["updatedAt"] = Poultry.Domain.Dates.UtcNow;
        CheckEnums(table, data);
        var columns = data.Keys.ToList();
        var sql = $"UPDATE \"{table}\" SET {string.Join(", ", columns.Select((c, i) => $"\"{c}\" = @p{i}"))} " +
                  $"OUTPUT INSERTED.* WHERE \"id\" = @id";
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        for (var i = 0; i < columns.Count; i++)
            command.Parameters.Add(ToParameter("p" + i, data[columns[i]]));
        command.Parameters.Add(ToParameter("id", id));
        return (await ReadAll(command, ct)).FirstOrDefault();
    }

    /// <summary>Enum columns are nvarchar on SQL Server: reject values outside the Prisma enum, as PostgreSQL did.</summary>
    private static void CheckEnums(string table, IEnumerable<KeyValuePair<string, object?>> data)
    {
        foreach (var (column, value) in data)
        {
            if (value is not string text || TableColumns.EnumType(table, column) is not { } type)
                continue;
            if (SqlServerColumns.Enums.TryGetValue(type, out var allowed) && !allowed.Contains(text))
                throw new InvalidOperationException($"22P02: invalid input value for enum \"{type}\": \"{text}\"");
        }
    }

    private static Dictionary<string, object?> PrepareInsert(string table, IDictionary<string, object?> values)
    {
        var data = new Dictionary<string, object?>(values);
        if (!data.ContainsKey("id") || data["id"] is null)
            data["id"] = Cuid.Next();
        var now = Poultry.Domain.Dates.UtcNow;
        foreach (var column in TableColumns.NowColumns(table))
            if (!data.ContainsKey(column) || data[column] is null)
                data[column] = now;
        if (TableColumns.HasUpdatedAt(table) && (!data.ContainsKey("updatedAt") || data["updatedAt"] is null))
            data["updatedAt"] = now;
        // Explicit nulls for columns with DB defaults would override those defaults; drop them like Prisma does for undefined.
        foreach (var key in data.Where(kv => kv.Value is Undefined).Select(kv => kv.Key).ToList())
            data.Remove(key);
        return data;
    }

    private async Task<List<Row>> ReadAll(SqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<Row>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Row();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = ReadValue(reader, i, reader.GetName(i));
            rows.Add(row);
        }
        return rows;
    }

    private SqlCommand Create(string sql, object? args)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        var text = SqlServerDialect.Translate(sql);
        foreach (var (name, value) in Arguments(args))
        {
            // column = ANY(@list) → column IN (literals): no table-valued parameters, no 2100-parameter limit.
            if (value is not string && value is IEnumerable list && AnyPattern(name).IsMatch(text))
            {
                var literals = list.Cast<object?>().Select(Literal).ToList();
                text = AnyPattern(name).Replace(text, literals.Count == 0 ? " IN (SELECT NULL WHERE 1 = 0)" : $" IN ({string.Join(", ", literals)})");
                continue;
            }
            command.Parameters.Add(ToParameter(name, value));
        }
        command.CommandText = text;
        return command;
    }

    private static Regex AnyPattern(string name) =>
        new($@"\s*=\s*ANY\s*\(\s*@{Regex.Escape(name)}\s*\)", RegexOptions.CultureInvariant);

    private static string Literal(object? value) => value switch
    {
        null => "NULL",
        string s => "N'" + s.Replace("'", "''") + "'",
        bool b => b ? "1" : "0",
        int or long or decimal or double => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        _ => "N'" + Convert.ToString(value, CultureInfo.InvariantCulture)!.Replace("'", "''") + "'"
    };

    private static IEnumerable<(string Name, object? Value)> Arguments(object? args)
    {
        switch (args)
        {
            case null:
                yield break;
            case IDictionary<string, object?> dictionary:
                foreach (var (k, v) in dictionary)
                    yield return (k, v);
                yield break;
            default:
                foreach (var property in args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    yield return (property.Name, property.GetValue(args));
                yield break;
        }
    }

    private static SqlParameter ToParameter(string name, object? value)
    {
        name = "@" + name;
        switch (value)
        {
            case null:
                return new SqlParameter(name, DBNull.Value);
            case DateTime dt:
                return new SqlParameter(name, SqlDbType.DateTime2)
                {
                    Scale = 3,
                    Value = DateTime.SpecifyKind(Poultry.Domain.Dates.TruncateMs(dt), DateTimeKind.Unspecified)
                };
            case double d:
                return Decimal(name, Poultry.Domain.Js.Dec(d));
            case decimal m:
                return Decimal(name, m);
            case JsonbValue j:
                return Text(name, j.Value is null ? null : Json.Serialize(j.Value));
            case RawJson raw:
                return Text(name, raw.Json);
            case string s:
                return Text(name, s);
            case IEnumerable<string> list:
                return Text(name, System.Text.Json.JsonSerializer.Serialize(list.ToArray()));
            case bool b:
                return new SqlParameter(name, SqlDbType.Bit) { Value = b };
            case int i:
                return new SqlParameter(name, SqlDbType.Int) { Value = i };
            case long l:
                return new SqlParameter(name, SqlDbType.BigInt) { Value = l };
            default:
                return new SqlParameter(name, value);
        }
    }

    private static SqlParameter Text(string name, string? value) =>
        new(name, SqlDbType.NVarChar, value is null || value.Length <= 4000 ? 4000 : -1) { Value = (object?)value ?? DBNull.Value };

    private static SqlParameter Decimal(string name, decimal value)
    {
        // Fixed precision keeps one cached plan per statement; scale follows the value (columns round like numeric(p,s)).
        var scale = (byte)Math.Min(18, (decimal.GetBits(value)[3] >> 16) & 0xFF);
        return new SqlParameter(name, SqlDbType.Decimal) { Precision = 38, Scale = scale, Value = value };
    }

    private static object? ReadValue(SqlDataReader reader, int index, string column)
    {
        if (reader.IsDBNull(index))
            // Prisma returns an empty list for NULL scalar-list columns (String[]).
            return SqlServerColumns.Lists.Contains(column) ? Array.Empty<string>() : null;
        var value = reader.GetValue(index);
        switch (value)
        {
            case string s when SqlServerColumns.Lists.Contains(column):
                return s.Length == 0 ? Array.Empty<string>() : System.Text.Json.JsonSerializer.Deserialize<string[]>(s) ?? [];
            case string s when SqlServerColumns.Json.Contains(column):
                return new RawJson(s);
            case DateTime dt:
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            case byte or short:
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            case float f:
                return (double)f;
            case string or decimal or bool or int or long or double:
                return value;
            default:
                return value is IConvertible ? Convert.ToString(value, CultureInfo.InvariantCulture) : value;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
            await _transaction.DisposeAsync();
        if (_ownsConnection)
            await _connection.DisposeAsync();
    }

    /// <summary>Distinct non-null ids for "= ANY(@ids)" filters (expanded to IN lists by <see cref="Create"/>).</summary>
    public static string[] Ids(IEnumerable<string?> ids) => ids.Where(i => i is not null).Select(i => i!).Distinct().ToArray();
}

/// <summary>Minimal JSON helper for jsonb writes.</summary>
public static class Json
{
    public static System.Text.Json.JsonSerializerOptions Options { get; set; } = new(System.Text.Json.JsonSerializerDefaults.Web);
    public static string Serialize(object? value) => System.Text.Json.JsonSerializer.Serialize(value, Options);
}

/// <summary>Prisma cuid() (v1 format: c + time + counter + fingerprint + random).</summary>
public static class Cuid
{
    private static int _counter = RandomNumberGenerator.GetInt32(0, 1_679_616);
    private static readonly string Fingerprint = BuildFingerprint();

    public static string Next()
    {
        var timestamp = ToBase36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var counter = Pad(ToBase36(Interlocked.Increment(ref _counter) % 1_679_616), 4);
        var random = Pad(ToBase36(RandomNumberGenerator.GetInt32(0, 1_679_616)), 4) +
                     Pad(ToBase36(RandomNumberGenerator.GetInt32(0, 1_679_616)), 4);
        return "c" + timestamp + counter + Fingerprint + random;
    }

    private static string BuildFingerprint()
    {
        var pid = Environment.ProcessId;
        var host = Environment.MachineName;
        var hostSum = host.Aggregate(host.Length + 36, (acc, ch) => acc + ch);
        return Pad(ToBase36(pid), 2) + Pad(ToBase36(hostSum), 2);
    }

    private static string Pad(string value, int size) => value.Length >= size ? value[^size..] : value.PadLeft(size, '0');

    private static string ToBase36(long value)
    {
        const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0)
            return "0";
        var result = new System.Text.StringBuilder();
        while (value > 0)
        {
            result.Insert(0, chars[(int)(value % 36)]);
            value /= 36;
        }
        return result.ToString();
    }
}
