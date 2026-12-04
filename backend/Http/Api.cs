using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

namespace Poultry.Api.Http;

/// <summary>Per-request helpers mirroring what the Next.js route handlers had available.</summary>
public sealed class Req(HttpContext http, Db db)
{
    public HttpContext Http { get; } = http;
    public Db Db { get; } = db;
    private SessionUser? _session;
    private bool _sessionLoaded;

    public string? Cookie(string name) => Http.Request.Cookies.TryGetValue(name, out var v) ? v : null;

    /// <summary>getSession()</summary>
    public async Task<SessionUser?> SessionAsync()
    {
        if (_sessionLoaded)
            return _session;
        _sessionLoaded = true;
        var token = Cookie(AuthService.CookieName);
        _session = token is null ? null : await AuthService.ValidateSessionAsync(Db, token);
        return _session;
    }

    /// <summary>requireAuth(): throws Error("Unauthorized").</summary>
    public async Task<SessionUser> RequireAuthAsync() => await SessionAsync() ?? throw new ErpError("Unauthorized");

    /// <summary>requireRole(roles): throws Error("Forbidden").</summary>
    public async Task<SessionUser> RequireRoleAsync(params string[] roles)
    {
        var user = await RequireAuthAsync();
        return roles.Contains(user.Role) ? user : throw new ErpError("Forbidden");
    }

    /// <summary>requirePermission(resource, action): throws Error("Forbidden").</summary>
    public async Task<SessionUser> RequirePermissionAsync(string resource, string action)
    {
        var user = await RequireAuthAsync();
        return Access.Has(user, resource, action) ? user : throw new ErpError("Forbidden");
    }

    /// <summary>new URL(request.url).searchParams.get(name)</summary>
    public string? Query(string name) => Http.Request.Query.TryGetValue(name, out var v) ? v.FirstOrDefault() ?? "" : null;

    public List<string> QueryAll(string name) => Http.Request.Query.TryGetValue(name, out var v) ? v.Select(x => x ?? "").ToList() : [];

    public Task<JsObject> BodyAsync() => JsValue.ReadObjectAsync(Http.Request);

    public Task<object?> BodyValueAsync() => JsValue.ReadJsonAsync(Http.Request);

    public string? Header(string name) => Http.Request.Headers.TryGetValue(name, out var v) ? v.ToString() : null;

    public static IResult Json(object? value, int status = 200) => Results.Json(value, JsonConventions.Options, statusCode: status);

    public static IResult Error(string message, int status) => Json(new Dictionary<string, object?> { ["error"] = message }, status);
}

/// <summary>A plain JavaScript Error(message).</summary>
public class ErpError(string message) : Exception(message);

public static partial class Api
{
    public delegate Task<IResult> Handler(Req req);
    public delegate Task<IResult> IdHandler(Req req, string id);

    /// <summary>Handler for routes with an {id} segment.</summary>
    public static Delegate Handle(IdHandler handler) =>
        Handle(req => handler(req, req.Http.Request.RouteValues.TryGetValue("id", out var v) ? Convert.ToString(v) ?? "" : ""));

    /// <summary>Opens a connection for the request and runs the handler. Uncaught errors become a bare 500, like Next.js.</summary>
    public static Delegate Handle(Handler handler) => async (HttpContext http, Poultry.Application.Database.IDatabaseConnectionFactory factory) =>
    {
        await using var db = await Db.OpenAsync(factory, http.RequestAborted);
        var req = new Req(http, db);
        try
        {
            return await handler(req);
        }
        catch (Exception exception)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Api").LogError(exception, "Unhandled route error");
            return Results.Text("Internal Server Error", "text/plain", statusCode: 500);
        }
    };

    /// <summary>getPrismaErrorMessage(error, fallback) from lib/prisma-errors.ts.</summary>
    public static string PrismaMessage(Exception exception, string fallback)
    {
        if (exception is SqlException sql)
        {
            if (sql.Number is 2601 or 2627)
            {
                var fields = UniqueFields(sql);
                if (fields.Contains("mode") && fields.Contains("vehicleNumber") && fields.Count == 2)
                    return "Vehicle number already exists in this mode";
                return fields.Count > 0 ? string.Join(", ", fields.Select(FieldLabel)) + " already exists" : "A duplicate record already exists";
            }
            if (sql.Number == 547)
                return "This record is linked to existing data and cannot be changed in that way";
        }
        if (exception is RecordNotFoundException or Poultry.Infrastructure.Erp.RecordMissingException)
            return "Record not found";
        return ErrorMessage(exception, fallback);
    }

    /// <summary>error instanceof Error && error.message.trim() ? error.message : fallback</summary>
    public static string ErrorMessage(Exception exception, string fallback) =>
        string.IsNullOrWhiteSpace(exception.Message) ? fallback : exception.Message;

    public static bool IsUniqueViolation(Exception e) => e is SqlException { Number: 2601 or 2627 };

    /// <summary>Columns of the violated unique index, from Prisma's index naming (Table_col1_col2_key).</summary>
    public static List<string> UniqueFields(SqlException sql)
    {
        // 2601: "... with unique index 'Name'. ..."; 2627: "Violation of UNIQUE KEY constraint 'Name'. ..."
        var m = IndexName().Match(sql.Message);
        var constraint = m.Success ? m.Groups[1].Value : "";
        var parts = constraint.Split('_').ToList();
        if (parts.Count > 2 && parts[^1] == "key")
            return parts.Skip(1).Take(parts.Count - 2).ToList();
        return [];
    }

    private static readonly Dictionary<string, string> FieldLabels = new()
    {
        ["code"] = "Code", ["name"] = "Name", ["email"] = "Email", ["phone"] = "Phone", ["personName"] = "Vendor name",
        ["companyName"] = "Company name", ["vehicleNumber"] = "Vehicle number", ["accountNumber"] = "Account number",
        ["bankAccountNumber"] = "Bank account number", ["bankIban"] = "IBAN", ["bankSwiftCode"] = "SWIFT code",
        ["journalNumber"] = "Journal number", ["purchaseNumber"] = "Purchase number", ["saleNumber"] = "Sale number",
        ["paymentNumber"] = "Payment number", ["expenseNumber"] = "Expense number", ["invoiceNumber"] = "Invoice number",
        ["fbrInvoiceNumber"] = "FBR invoice number", ["billNumber"] = "Bill number", ["assetNumber"] = "Asset number"
    };

    private static string FieldLabel(string field) =>
        FieldLabels.TryGetValue(field, out var label) ? label : UpperBoundary().Replace(field, " $1").Trim();

    [GeneratedRegex("(?:unique index|constraint) '([^']+)'")] private static partial Regex IndexName();
    [GeneratedRegex("([A-Z])")] private static partial Regex UpperBoundary();
}

/// <summary>Prisma P2025 (findUniqueOrThrow / update of a missing row).</summary>
public sealed class RecordNotFoundException(string message = "Record not found") : Exception(message);

