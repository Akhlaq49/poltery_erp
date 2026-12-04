using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>Port of lib/auth.ts.</summary>
public static class AuthService
{
    public const string CookieName = "auth-token";

    public static string JwtSecret =>
        Environment.GetEnvironmentVariable("JWT_SECRET") is { Length: > 0 } s ? s : "your-secret-key-change-in-production";

    public static string HashPassword(string password) => BCrypt.Net.BCrypt.HashPassword(password, 10);

    public static bool VerifyPassword(string password, string hash)
    {
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch { return false; }
    }

    private static async Task<string> CreateSessionAsync(Db db, string userId)
    {
        var token = Jwt.Sign(new Dictionary<string, object> { ["userId"] = userId }, JwtSecret, TimeSpan.FromDays(7));
        var expiresAt = Dates.UtcNow.AddMilliseconds(604_800_000);
        await db.InsertAsync("Session", new Dictionary<string, object?>
        {
            ["userId"] = userId,
            ["token"] = token,
            ["expiresAt"] = expiresAt
        });
        return token;
    }

    /// <summary>startImpersonation(adminId, targetUserId, mode)</summary>
    public static async Task<string> StartImpersonationAsync(Db db, string adminId, string targetUserId, string? mode)
    {
        var admin = await db.FirstAsync("""SELECT * FROM "User" WHERE id = @id""", new { id = adminId });
        if (admin is null || !admin.Bool("isActive"))
            throw new InvalidOperationException("Impersonating user is not active");
        var target = await db.FirstAsync("""SELECT * FROM "User" WHERE id = @id""", new { id = targetUserId });
        if (target is null)
            throw new InvalidOperationException("Target user not found");
        if (target.Bool("isFirstAdmin"))
            throw new InvalidOperationException("Cannot impersonate first admin");
        if (!target.Bool("isActive"))
            throw new InvalidOperationException("Cannot impersonate inactive user");

        var token = Jwt.Sign(new Dictionary<string, object> { ["userId"] = targetUserId }, JwtSecret, TimeSpan.FromHours(2));
        await db.InsertAsync("Session", new Dictionary<string, object?>
        {
            ["userId"] = targetUserId,
            ["token"] = token,
            ["expiresAt"] = Dates.UtcNow.AddMilliseconds(7_200_000),
            ["isImpersonating"] = true,
            ["impersonatedBy"] = adminId
        });
        await Audit.LogAsync(db, adminId, "CREATE", "Impersonation", targetUserId,
            null, new Dictionary<string, object?> { ["impersonatedUser"] = target.Str("email") }, BusinessModes.Resolve(mode));
        return token;
    }

    /// <summary>exitImpersonation(token, mode) — returns a fresh admin session token.</summary>
    public static async Task<string> ExitImpersonationAsync(Db db, string token, string? mode)
    {
        var session = await db.FirstAsync("""SELECT * FROM "Session" WHERE token = @token""", new { token });
        if (session is null || !session.Bool("isImpersonating") || session.StrN("impersonatedBy") is null)
            throw new InvalidOperationException("Not in impersonation mode");
        var adminId = session.Str("impersonatedBy");
        await db.ExecAsync("""DELETE FROM "Session" WHERE id = @id""", new { id = session.Str("id") });
        await Audit.LogAsync(db, adminId, "UPDATE", "Impersonation", session.Str("userId"),
            null, new Dictionary<string, object?> { ["action"] = "exited" }, BusinessModes.Resolve(mode));
        return await CreateSessionAsync(db, adminId);
    }

    /// <summary>validateSession(token)</summary>
    public static async Task<SessionUser?> ValidateSessionAsync(Db db, string token, Func<Func<Task>, Task>? background = null)
    {
        if (!Jwt.Verify(token, JwtSecret))
            return null;
        var session = await db.FirstAsync(
            """
            SELECT s.id, s."expiresAt", s."isImpersonating", s."impersonatedBy",
                   u.id AS "userId", u.email, u.name, u.role::text AS role, u."isFirstAdmin", u."lastLoginAt", u."isActive"
            FROM "Session" s JOIN "User" u ON u.id = s."userId"
            WHERE s.token = @token
            """, new { token });
        if (session is null || session.Date("expiresAt") < DateTime.UtcNow || !session.Bool("isActive"))
        {
            if (session is not null)
                await db.ExecAsync("""DELETE FROM "Session" WHERE id = @id""", new { id = session.Str("id") });
            return null;
        }

        await db.ExecAsync("""UPDATE "Session" SET "lastActivityAt" = @now, "updatedAt" = @now WHERE id = @id""",
            new { now = Dates.UtcNow, id = session.Str("id") });

        var permissions = new Dictionary<string, PermissionSet>();
        foreach (var p in await db.QueryAsync(
                     """SELECT * FROM "UserPermission" WHERE "userId" = @userId ORDER BY id""",
                     new { userId = session.Str("userId") }))
        {
            permissions[p.Str("resource")] = new PermissionSet
            {
                CanView = p.Bool("canView"),
                CanCreate = p.Bool("canCreate"),
                CanEdit = p.Bool("canEdit"),
                CanDelete = p.Bool("canDelete"),
                CanExport = p.Bool("canExport")
            };
        }

        string? originalAdminName = null;
        if (session.Bool("isImpersonating") && session.StrN("impersonatedBy") is { } adminId)
            originalAdminName = await db.ScalarAsync<string>("""SELECT name FROM "User" WHERE id = @id""", new { id = adminId });

        return new SessionUser
        {
            Id = session.Str("userId"),
            Email = session.Str("email"),
            Name = session.Str("name"),
            Role = session.Str("role"),
            IsFirstAdmin = session.Bool("isFirstAdmin"),
            LastLoginAt = session.DateN("lastLoginAt"),
            IsImpersonating = session.Bool("isImpersonating"),
            ImpersonatedBy = session.StrN("impersonatedBy"),
            OriginalAdminName = originalAdminName,
            Permissions = permissions
        };
    }

    public static Task DeleteSessionAsync(Db db, string token) =>
        db.ExecAsync("""DELETE FROM "Session" WHERE token = @token""", new { token });

    /// <summary>login(email, password) — returns the new session token or null.</summary>
    public static async Task<string?> LoginAsync(Db db, string email, string password)
    {
        var user = await db.FirstAsync("""SELECT * FROM "User" WHERE email = @email""", new { email });
        if (user is null || !user.Bool("isActive"))
            return null;
        if (!VerifyPassword(password, user.Str("password")))
            return null;
        await db.UpdateByIdAsync("User", user.Str("id"), new Dictionary<string, object?> { ["lastLoginAt"] = Dates.UtcNow });
        return await CreateSessionAsync(db, user.Str("id"));
    }
}

/// <summary>jsonwebtoken-compatible HS256 sign/verify.</summary>
public static class Jwt
{
    public static string Sign(Dictionary<string, object> payload, string secret, TimeSpan lifetime)
    {
        var iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var body = new Dictionary<string, object>(payload) { ["iat"] = iat, ["exp"] = iat + (long)lifetime.TotalSeconds };
        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"HS256","typ":"JWT"}"""));
        var content = Base64Url(JsonSerializer.SerializeToUtf8Bytes(body));
        var signature = Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(header + "." + content)));
        return header + "." + content + "." + signature;
    }

    public static bool Verify(string token, string secret)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3)
                return false;
            using var headerDoc = JsonDocument.Parse(FromBase64Url(parts[0]));
            if (!headerDoc.RootElement.TryGetProperty("alg", out var alg) || alg.GetString() != "HS256")
                return false;
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
            if (!CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(parts[2])))
                return false;
            using var payloadDoc = JsonDocument.Parse(FromBase64Url(parts[1]));
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (payloadDoc.RootElement.TryGetProperty("exp", out var exp) && exp.ValueKind == JsonValueKind.Number && now >= exp.GetInt64())
                return false;
            if (payloadDoc.RootElement.TryGetProperty("nbf", out var nbf) && nbf.ValueKind == JsonValueKind.Number && now < nbf.GetInt64())
                return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>auditLog.create helper (JSON values serialized like Prisma Json columns).</summary>
public static class Audit
{
    public static Task<Row> LogAsync(Db db, string userId, string action, string entity, string entityId,
        object? oldValue, object? newValue, string mode, string? ipAddress = null)
    {
        var data = new Dictionary<string, object?>
        {
            ["userId"] = userId,
            ["action"] = action,
            ["entity"] = entity,
            ["entityId"] = entityId,
            ["mode"] = mode
        };
        if (oldValue is not null)
            data["oldValue"] = new JsonbValue(oldValue);
        if (newValue is not null)
            data["newValue"] = new JsonbValue(newValue);
        if (ipAddress is not null)
            data["ipAddress"] = ipAddress;
        return db.InsertAsync("AuditLog", data);
    }
}
