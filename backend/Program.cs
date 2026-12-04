using Poultry.Api.Http;
using Poultry.Infrastructure.SqlServer;

// Like server-start.mjs: load .env (nearest ancestor) without overriding real environment variables.
DotEnv.Load();

// Diagnostics: POULTRY_TRACE_EXCEPTIONS=1 writes every exception (also the ones routes turn into error responses) to stderr.
if (Environment.GetEnvironmentVariable("POULTRY_TRACE_EXCEPTIONS") == "1")
    AppDomain.CurrentDomain.FirstChanceException += (_, e) => Console.Error.WriteLine($"[exception] {e.Exception.GetType().Name}: {e.Exception.Message}");

var builder = WebApplication.CreateBuilder(args);
var connectionString = DatabaseConfiguration.GetConnectionString(builder.Configuration);

builder.Services.AddSingleton<IDatabaseConnectionFactory>(new SqlServerDatabaseConnectionFactory(connectionString));
builder.Services.AddSingleton(new ConnectionInfo(connectionString));
// Backup uploads (.dump) can be larger than the 30 MB server default (IIS in-process and Kestrel).
const long maxUpload = 1L << 30;
builder.Services.Configure<Microsoft.AspNetCore.Builder.IISServerOptions>(o => o.MaxRequestBodySize = maxUpload);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = maxUpload);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = maxUpload);
builder.Services.ConfigureHttpJsonOptions(options => JsonConventions.Apply(options.SerializerOptions));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()));
Poultry.Infrastructure.Database.Json.Options = JsonConventions.Options;

var app = builder.Build();
app.UseCors();

app.MapGet("/health", async (IDatabaseConnectionFactory dataSource, CancellationToken cancellationToken) =>
{
    await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT 1";
    await command.ExecuteScalarAsync(cancellationToken);
    return Results.Ok(new { status = "ok", database = "connected" });
});

var api = app.MapGroup("/api");
AuthController.Map(api);
MasterDataController.Map(api);
PurchaseController.Map(api);
SaleController.Map(api);
ExpenseController.Map(api);
PaymentsController.Map(api);
LedgerController.Map(api);
TransfersController.Map(api);
PartyAdjustmentController.Map(api);
AdminController.Map(api);
ReportsController.Map(api);
ArchiveController.Map(api);
BackupController.Map(api);
PagesController.Map(api);

// instrumentation.ts: start the Google Drive backup scheduler with the server.
var databaseFactory = app.Services.GetRequiredService<IDatabaseConnectionFactory>();
Poultry.Infrastructure.Erp.Backups.ConnectionString = connectionString;
Poultry.Infrastructure.Erp.BackupScheduler.OpenDb = () => Poultry.Infrastructure.Database.Db.OpenAsync(databaseFactory);
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    try
    {
        await Poultry.Infrastructure.Erp.BackupScheduler.InitializeAsync();
        Console.WriteLine("Backup scheduler initialized successfully during server startup");
    }
    catch (Exception e)
    {
        Console.Error.WriteLine("Failed to initialize backup scheduler: " + e.Message);
    }
}));

// Hosting the built UI (frontend/dist copied to wwwroot): static files, unknown non-API paths → index.html (SPA routes).
var webRoot = app.Environment.WebRootPath;
if (!string.IsNullOrEmpty(webRoot) && File.Exists(Path.Combine(webRoot, "index.html")))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api") || !HttpMethods.IsGet(context.Request.Method) ||
            Path.HasExtension(context.Request.Path.Value))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.SendFileAsync(Path.Combine(webRoot, "index.html"));
    });
}

app.Run();

/// <summary>Connection string holder for services that need the raw connection string.</summary>
public sealed record ConnectionInfo(string ConnectionString);

internal static class DotEnv
{
    public static void Load()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, ".env");
            if (!File.Exists(path))
                continue;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                var eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                    value = value[1..^1];
                if (Environment.GetEnvironmentVariable(key) is null)
                    Environment.SetEnvironmentVariable(key, value);
            }
            return;
        }
    }
}

