// Copies the Poultry ERP database from PostgreSQL to SQL Server (2012 or later).
//
//   dotnet run -- --pg "<npgsql connection string>" --mssql "<sqlclient connection string>" [--schema-out schema.sql] [--replace]
//
// Connection strings can also come from the PG_CONNECTION and MSSQL_CONNECTION environment variables.
// The schema is read from PostgreSQL (information_schema / pg_catalog) and translated:
//   text -> nvarchar(max) (nvarchar(450) when the column is part of a key or index), enums -> nvarchar(64),
//   timestamp -> datetime2(3), boolean -> bit, numeric(p,s) -> decimal(p,s), jsonb and text[] -> nvarchar(max) (JSON).
// Tables are created, data is bulk copied, then indexes and foreign keys are added.
// --replace drops the existing tables in the SQL Server database first; without it the target must be empty.
using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Npgsql;

var options = ParseArgs(args);
var pgConnectionString = options.GetValueOrDefault("pg") ?? Environment.GetEnvironmentVariable("PG_CONNECTION")
    ?? throw new ArgumentException("--pg or PG_CONNECTION is required");
var sqlConnectionString = options.GetValueOrDefault("mssql") ?? Environment.GetEnvironmentVariable("MSSQL_CONNECTION")
    ?? throw new ArgumentException("--mssql or MSSQL_CONNECTION is required");
var replace = options.ContainsKey("replace");
var schemaOnly = options.ContainsKey("schema-only");

await using var pg = new NpgsqlConnection(pgConnectionString);
await pg.OpenAsync();
await using var sql = new SqlConnection(sqlConnectionString);
await sql.OpenAsync();
Console.WriteLine($"PostgreSQL: {pg.Database}  ->  SQL Server: {sql.Database} ({sql.ServerVersion})");

var schema = await ReadSchemaAsync(pg);
Console.WriteLine($"{schema.Tables.Count} tables, {schema.Indexes.Count} indexes, {schema.ForeignKeys.Count} foreign keys");

var ddl = BuildDdl(schema);
if (options.GetValueOrDefault("schema-out") is { } schemaOut)
{
    await File.WriteAllTextAsync(schemaOut, string.Join("\nGO\n", ddl.CreateTables.Concat(ddl.CreateIndexes).Concat(ddl.CreateForeignKeys)) + "\nGO\n");
    Console.WriteLine($"Schema written to {schemaOut}");
}

var existing = await ScalarAsync<int>(sql, "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0");
if (existing > 0 && !replace)
    throw new InvalidOperationException($"Target database already has {existing} tables; pass --replace to drop them.");
if (replace && existing > 0)
{
    await ExecAsync(sql, """
        DECLARE @sql nvarchar(max) = N'';
        SELECT @sql = @sql + N'ALTER TABLE ' + QUOTENAME(SCHEMA_NAME(t.schema_id)) + N'.' + QUOTENAME(t.name) + N' DROP CONSTRAINT ' + QUOTENAME(f.name) + N';'
        FROM sys.foreign_keys f JOIN sys.tables t ON t.object_id = f.parent_object_id;
        EXEC sp_executesql @sql;
        SET @sql = N'';
        SELECT @sql = @sql + N'DROP TABLE ' + QUOTENAME(SCHEMA_NAME(schema_id)) + N'.' + QUOTENAME(name) + N';' FROM sys.tables WHERE is_ms_shipped = 0;
        EXEC sp_executesql @sql;
        """);
    Console.WriteLine($"Dropped {existing} existing tables");
}

foreach (var statement in ddl.CreateTables)
    await ExecAsync(sql, statement);
Console.WriteLine("Tables created");

if (!schemaOnly)
{
    foreach (var table in schema.Tables)
        await CopyTableAsync(pg, sql, table);
}

foreach (var statement in ddl.CreateIndexes)
    await ExecAsync(sql, statement);
Console.WriteLine("Indexes created");
var fkFallbacks = 0;
foreach (var (statement, fallback) in ddl.CreateForeignKeys.Zip(ddl.ForeignKeyFallbacks))
{
    try
    {
        await ExecAsync(sql, statement);
    }
    catch (SqlException e) when (e.Number == 1785)
    {
        // SQL Server refuses cascade paths that PostgreSQL allows. Ids are never updated, so first drop only the
        // ON UPDATE CASCADE (Prisma's default); if the ON DELETE action is still refused, drop it too.
        var deleteOnly = statement.Replace(" ON UPDATE CASCADE", "");
        try
        {
            await ExecAsync(sql, deleteOnly);
        }
        catch (SqlException inner) when (inner.Number == 1785)
        {
            await ExecAsync(sql, fallback);
            fkFallbacks++;
            Console.WriteLine("  ON DELETE action not allowed, created without it: " + fallback);
        }
    }
}
Console.WriteLine($"Foreign keys created ({fkFallbacks} without cascade)");

if (!schemaOnly)
{
    var mismatches = 0;
    foreach (var table in schema.Tables)
    {
        var source = await ScalarAsync<long>(pg, $"SELECT COUNT(*) FROM \"{table.Name}\"");
        var target = await ScalarAsync<int>(sql, $"SELECT COUNT(*) FROM [{table.Name}]");
        if (source != target)
        {
            mismatches++;
            Console.WriteLine($"  row count differs for {table.Name}: {source} vs {target}");
        }
    }
    Console.WriteLine(mismatches == 0 ? "Row counts match for every table" : $"{mismatches} tables differ");
}
return 0;

// ---------------------------------------------------------------------------------------------------------------

static Dictionary<string, string?> ParseArgs(string[] args)
{
    var result = new Dictionary<string, string?>();
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
            continue;
        var key = args[i][2..];
        var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
        result[key] = value;
    }
    return result;
}

static async Task<T> ScalarAsync<T>(System.Data.Common.DbConnection connection, string text)
{
    await using var command = connection.CreateCommand();
    command.CommandText = text;
    var value = await command.ExecuteScalarAsync();
    return (T)Convert.ChangeType(value!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
}

static async Task ExecAsync(SqlConnection connection, string text)
{
    await using var command = connection.CreateCommand();
    command.CommandText = text;
    command.CommandTimeout = 600;
    await command.ExecuteNonQueryAsync();
}

static async Task<Schema> ReadSchemaAsync(NpgsqlConnection pg)
{
    var schema = new Schema();
    await using (var command = pg.CreateCommand())
    {
        command.CommandText = """
            SELECT c.table_name, c.column_name, c.data_type, c.udt_name, c.numeric_precision, c.numeric_scale,
                   c.is_nullable = 'YES' AS nullable, c.column_default
            FROM information_schema.columns c
            JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
            WHERE c.table_schema = 'public' AND c.table_name <> '_prisma_migrations'
            ORDER BY c.table_name, c.ordinal_position
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var tableName = reader.GetString(0);
            var table = schema.Tables.FirstOrDefault(t => t.Name == tableName);
            if (table is null)
                schema.Tables.Add(table = new Table(tableName));
            table.Columns.Add(new Column(
                reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetString(7)));
        }
    }
    await using (var command = pg.CreateCommand())
    {
        // primary keys, unique and plain indexes (single table, plain columns only)
        command.CommandText = """
            SELECT t.relname AS table_name, i.relname AS index_name, ix.indisprimary, ix.indisunique,
                   array_agg(a.attname ORDER BY k.ordinality) AS columns
            FROM pg_index ix
            JOIN pg_class i ON i.oid = ix.indexrelid
            JOIN pg_class t ON t.oid = ix.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace AND n.nspname = 'public'
            CROSS JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ordinality)
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE t.relname <> '_prisma_migrations'
            GROUP BY t.relname, i.relname, ix.indisprimary, ix.indisunique
            ORDER BY t.relname, i.relname
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            schema.Indexes.Add(new Index(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3),
                (string[])reader.GetValue(4)));
    }
    await using (var command = pg.CreateCommand())
    {
        command.CommandText = """
            SELECT con.conname, src.relname, dst.relname,
                   array_agg(sa.attname ORDER BY k.ordinality) AS columns,
                   array_agg(da.attname ORDER BY k.ordinality) AS referenced,
                   con.confdeltype::text, con.confupdtype::text
            FROM pg_constraint con
            JOIN pg_class src ON src.oid = con.conrelid
            JOIN pg_class dst ON dst.oid = con.confrelid
            JOIN pg_namespace n ON n.oid = src.relnamespace AND n.nspname = 'public'
            CROSS JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(src_att, dst_att, ordinality)
            JOIN pg_attribute sa ON sa.attrelid = src.oid AND sa.attnum = k.src_att
            JOIN pg_attribute da ON da.attrelid = dst.oid AND da.attnum = k.dst_att
            WHERE con.contype = 'f'
            GROUP BY con.conname, src.relname, dst.relname, con.confdeltype, con.confupdtype
            ORDER BY src.relname, con.conname
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            schema.ForeignKeys.Add(new ForeignKey(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                (string[])reader.GetValue(3), (string[])reader.GetValue(4), reader.GetString(5), reader.GetString(6)));
    }
    return schema;
}

static Ddl BuildDdl(Schema schema)
{
    var keyColumns = new HashSet<(string, string)>();
    foreach (var index in schema.Indexes)
        foreach (var column in index.Columns)
            keyColumns.Add((index.Table, column));
    foreach (var fk in schema.ForeignKeys)
    {
        foreach (var column in fk.Columns)
            keyColumns.Add((fk.Table, column));
        foreach (var column in fk.Referenced)
            keyColumns.Add((fk.ReferencedTable, column));
    }

    var ddl = new Ddl();
    foreach (var table in schema.Tables)
    {
        var lines = new List<string>();
        foreach (var column in table.Columns)
        {
            var type = SqlType(column, keyColumns.Contains((table.Name, column.Name)));
            var line = $"    [{column.Name}] {type} {(column.Nullable ? "NULL" : "NOT NULL")}";
            if (DefaultValue(column) is { } defaultValue)
                line += $" CONSTRAINT [DF_{table.Name}_{column.Name}] DEFAULT {defaultValue}";
            lines.Add(line);
        }
        var primaryKey = schema.Indexes.FirstOrDefault(i => i.Table == table.Name && i.Primary);
        if (primaryKey is not null)
            lines.Add($"    CONSTRAINT [{Truncate(primaryKey.Name)}] PRIMARY KEY ({string.Join(", ", primaryKey.Columns.Select(c => $"[{c}]"))})");
        ddl.CreateTables.Add($"CREATE TABLE [{table.Name}] (\n{string.Join(",\n", lines)}\n)");
    }
    foreach (var index in schema.Indexes.Where(i => !i.Primary))
    {
        var table = schema.Tables.First(t => t.Name == index.Table);
        var columns = string.Join(", ", index.Columns.Select(c => $"[{c}]"));
        // PostgreSQL unique indexes allow several NULLs; SQL Server needs a filtered index for that.
        var nullable = index.Columns.Where(c => table.Columns.First(x => x.Name == c).Nullable).ToList();
        var filter = index.Unique && nullable.Count > 0 ? " WHERE " + string.Join(" AND ", nullable.Select(c => $"[{c}] IS NOT NULL")) : "";
        ddl.CreateIndexes.Add($"CREATE {(index.Unique ? "UNIQUE " : "")}INDEX [{Truncate(index.Name)}] ON [{index.Table}] ({columns}){filter}");
    }
    foreach (var fk in schema.ForeignKeys)
    {
        var head = $"ALTER TABLE [{fk.Table}] ADD CONSTRAINT [{Truncate(fk.Name)}] FOREIGN KEY ({string.Join(", ", fk.Columns.Select(c => $"[{c}]"))}) " +
                   $"REFERENCES [{fk.ReferencedTable}] ({string.Join(", ", fk.Referenced.Select(c => $"[{c}]"))})";
        ddl.CreateForeignKeys.Add(head + Action("DELETE", fk.OnDelete) + Action("UPDATE", fk.OnUpdate));
        ddl.ForeignKeyFallbacks.Add(head);
    }
    return ddl;
}

static string Action(string verb, string code) => code switch
{
    "c" => $" ON {verb} CASCADE",
    "n" => $" ON {verb} SET NULL",
    "d" => $" ON {verb} SET DEFAULT",
    _ => "" // a (no action), r (restrict)
};

static string Truncate(string name) => name.Length <= 128 ? name : name[..128];

static string SqlType(Column column, bool isKey) => column.DataType switch
{
    "text" or "character varying" => isKey ? "nvarchar(450)" : "nvarchar(max)",
    "USER-DEFINED" => "nvarchar(64)",
    "timestamp without time zone" or "timestamp with time zone" => "datetime2(3)",
    "date" => "date",
    "boolean" => "bit",
    "integer" => "int",
    "bigint" => "bigint",
    "smallint" => "smallint",
    "double precision" => "float",
    "real" => "real",
    "numeric" => column.Precision is { } p ? $"decimal({p}, {column.Scale ?? 0})" : "decimal(38, 18)",
    "jsonb" or "json" => "nvarchar(max)",
    "ARRAY" => "nvarchar(max)",
    _ => throw new NotSupportedException($"Unsupported type {column.DataType} ({column.UdtName}) for {column.Name}")
};

static string? DefaultValue(Column column)
{
    if (column.Default is null)
        return null;
    var value = column.Default;
    if (value.StartsWith("nextval(", StringComparison.Ordinal))
        throw new NotSupportedException("Sequences are not supported: " + column.Name);
    if (value is "CURRENT_TIMESTAMP" or "now()")
        return "SYSUTCDATETIME()";
    if (value == "true")
        return "1";
    if (value == "false")
        return "0";
    var literal = System.Text.RegularExpressions.Regex.Match(value, @"^'((?:[^']|'')*)'(::.*)?$");
    if (literal.Success)
        return "N'" + literal.Groups[1].Value + "'";
    if (decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
        return value;
    throw new NotSupportedException($"Unsupported default {value} for {column.Name}");
}

static async Task CopyTableAsync(NpgsqlConnection pg, SqlConnection sql, Table table)
{
    var data = new DataTable(table.Name);
    foreach (var column in table.Columns)
        data.Columns.Add(column.Name, ClrType(column));
    await using (var command = pg.CreateCommand())
    {
        command.CommandText = $"SELECT {string.Join(", ", table.Columns.Select(c => $"\"{c.Name}\"" + (c.DataType is "USER-DEFINED" or "jsonb" or "json" ? "::text" : "")))} FROM \"{table.Name}\"";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = data.NewRow();
            for (var i = 0; i < table.Columns.Count; i++)
            {
                if (reader.IsDBNull(i))
                {
                    row[i] = DBNull.Value;
                    continue;
                }
                var column = table.Columns[i];
                row[i] = column.DataType switch
                {
                    "ARRAY" => JsonSerializer.Serialize((string[])reader.GetValue(i)),
                    "timestamp without time zone" => reader.GetDateTime(i),
                    _ => reader.GetValue(i)
                };
            }
            data.Rows.Add(row);
        }
    }
    using var bulk = new SqlBulkCopy(sql, SqlBulkCopyOptions.KeepNulls, null)
    {
        DestinationTableName = $"[{table.Name}]",
        BulkCopyTimeout = 0,
        BatchSize = 5000
    };
    foreach (DataColumn column in data.Columns)
        bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
    await bulk.WriteToServerAsync(data);
    Console.WriteLine($"  {table.Name}: {data.Rows.Count} rows");
}

static Type ClrType(Column column) => column.DataType switch
{
    "boolean" => typeof(bool),
    "integer" => typeof(int),
    "bigint" => typeof(long),
    "smallint" => typeof(short),
    "double precision" => typeof(double),
    "real" => typeof(float),
    "numeric" => typeof(decimal),
    "timestamp without time zone" or "timestamp with time zone" or "date" => typeof(DateTime),
    _ => typeof(string)
};

sealed class Schema
{
    public List<Table> Tables { get; } = new();
    public List<Index> Indexes { get; } = new();
    public List<ForeignKey> ForeignKeys { get; } = new();
}

sealed class Ddl
{
    public List<string> CreateTables { get; } = new();
    public List<string> CreateIndexes { get; } = new();
    public List<string> CreateForeignKeys { get; } = new();
    public List<string> ForeignKeyFallbacks { get; } = new();
}

sealed record Table(string Name)
{
    public List<Column> Columns { get; } = new();
}

sealed record Column(string Name, string DataType, string UdtName, int? Precision, int? Scale, bool Nullable, string? Default);
sealed record Index(string Table, string Name, bool Primary, bool Unique, string[] Columns);
sealed record ForeignKey(string Name, string Table, string ReferencedTable, string[] Columns, string[] Referenced, string OnDelete, string OnUpdate);
