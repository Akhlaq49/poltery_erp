// Test helper for cmp.mjs: GET /snapshot returns every table of the SQL Server test database as
// { table: [rows] }, with values formatted the way node-postgres returns them from PostgreSQL
// (timestamps and numerics as strings, bigint as string, String[]/Json columns parsed).
// Usage: dotnet run -- "<connection string>"   (listens on http://127.0.0.1:5199)
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

var connectionString = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("MSSQL_CONNECTION")
    ?? @"Server=.\SQLEXPRESS;Database=poultry_mssql;Integrated Security=true;TrustServerCertificate=true";
string[] lists = ["phones", "attachments"];
string[] json = ["oldValue", "newValue", "fbrResponse", "request", "response"];
var app = WebApplication.CreateBuilder().Build();
app.MapGet("/snapshot", async () =>
{
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
    var tables = new List<string>();
    await using (var cmd = new SqlCommand("SELECT name FROM sys.tables WHERE is_ms_shipped = 0 ORDER BY name", connection))
    await using (var r = await cmd.ExecuteReaderAsync())
        while (await r.ReadAsync()) tables.Add(r.GetString(0));
    var result = new JsonObject();
    foreach (var table in tables)
    {
        var rows = new JsonArray();
        await using var cmd = new SqlCommand($"SELECT * FROM [{table}]", connection);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var row = new JsonObject();
            for (var i = 0; i < r.FieldCount; i++)
            {
                var name = r.GetName(i);
                if (r.IsDBNull(i)) { row[name] = null; continue; }
                var v = r.GetValue(i);
                row[name] = v switch
                {
                    string s when lists.Contains(name) => JsonNode.Parse(s),
                    string s when json.Contains(name) => JsonNode.Parse(s),
                    string s => s,
                    DateTime d => Pg(d),
                    decimal m => m.ToString(CultureInfo.InvariantCulture),
                    long l => l.ToString(CultureInfo.InvariantCulture),
                    bool b => b,
                    int n => n,
                    short n => n,
                    byte n => n,
                    double d => d,
                    _ => Convert.ToString(v, CultureInfo.InvariantCulture)
                };
            }
            rows.Add(row);
        }
        result[table] = rows;
    }
    return Results.Text(result.ToJsonString(), "application/json");
});
app.Run("http://127.0.0.1:5199");

static string Pg(DateTime d)
{
    var s = d.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture).TrimEnd('0');
    return s.EndsWith('.') ? s[..^1] : s;
}
