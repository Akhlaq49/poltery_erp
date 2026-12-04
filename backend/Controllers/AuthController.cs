using System.Net.Mail;
using System.Security.Cryptography;
using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/auth/*, app/api/signup, app/api/settings/public</summary>
internal static class AuthController
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/auth/check-first-admin", Api.Handle(async r =>
        {
            try
            {
                var count = await r.Db.ScalarAsync<long>("""SELECT count(*) FROM "User" WHERE "isFirstAdmin" = TRUE""");
                return Req.Json(new { hasAdmin = count > 0 });
            }
            catch
            {
                return Req.Json(new { hasAdmin = false }, 500);
            }
        }));

        api.MapPost("/auth/login", Api.Handle(async r =>
        {
            try
            {
                var body = await r.BodyAsync();
                var email = Text.SanitizeEmail(body.Str("email"));
                var password = Text.SanitizeString(body.Str("password"));
                if (email.Length == 0 || password.Length == 0)
                    return Req.Error("Email and password are required", 400);

                var ip = r.Header("x-forwarded-for") ?? r.Header("x-real-ip") ?? "unknown";
                if (!RateLimit.Check($"login:{ip}", TimeSpan.FromMilliseconds(900_000), 5))
                    return Req.Error("Too many login attempts. Please try again later.", 429);

                var token = await AuthService.LoginAsync(r.Db, email, password);
                if (token is null)
                    return Req.Error("Invalid credentials", 401);
                var user = await AuthService.ValidateSessionAsync(r.Db, token);
                if (user is null)
                    return Req.Error("Session creation failed", 500);

                SetAuthCookie(r.Http, token);
                return Req.Json(new { user, redirectTo = Access.DefaultRoute(user) });
            }
            catch
            {
                return Req.Error("Login failed", 500);
            }
        }));

        api.MapPost("/auth/logout", Api.Handle(async r =>
        {
            var token = r.Cookie(AuthService.CookieName);
            if (token is not null)
                await AuthService.DeleteSessionAsync(r.Db, token);
            r.Http.Response.Cookies.Delete(AuthService.CookieName, new CookieOptions { Path = "/" });
            return Req.Json(new { success = true });
        }));

        api.MapGet("/auth/me", Api.Handle(async r =>
        {
            var user = await r.SessionAsync();
            return user is not null ? Req.Json(new { user }) : Req.Error("Unauthorized", 401);
        }));

        api.MapPost("/auth/request-password-reset", Api.Handle(async r =>
        {
            try
            {
                var body = await r.BodyAsync();
                var email = Text.SanitizeEmail(body.Str("email"));
                if (email.Length == 0)
                    return Req.Error("Valid email is required", 400);
                var user = await r.Db.FirstAsync("""SELECT * FROM "User" WHERE email = @email""", new { email });
                if (user is null)
                    return Req.Error("Email not found", 404);
                if (user.Bool("isFirstAdmin"))
                    return Req.Error("Password reset is not allowed for the first admin account", 403);

                var resetToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                await r.Db.UpdateByIdAsync("User", user.Str("id"), new Dictionary<string, object?>
                {
                    ["resetToken"] = resetToken,
                    ["resetTokenExpiry"] = Dates.UtcNow.AddMilliseconds(3_600_000)
                });
                var refreshed = await r.Db.FirstAsync("""SELECT * FROM "User" WHERE id = @id""", new { id = user.Str("id") });
                if (refreshed?.StrN("resetToken") is null)
                    return Req.Error("Failed to generate reset token", 500);

                var link = $"{AppUrl().TrimEnd('/')}/reset-password?token={resetToken}";
                await SendMailAsync(user.Str("email"), "Password Reset Instructions",
                    PasswordResetEmail(user.StrN("name") is { Length: > 0 } n ? n : user.Str("email"), link));
                return Req.Json(new { ok = true, message = "Password reset email sent" });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return Req.Error("Request failed", 500);
            }
        }));

        api.MapPost("/auth/reset-password", Api.Handle(async r =>
        {
            try
            {
                var body = await r.BodyAsync();
                var token = Text.SanitizeString(body.Str("token"));
                var password = Text.SanitizeString(body.Str("password"));
                var confirm = Text.SanitizeString(JsValue.Truthy(body.Get("confirmPassword")) ? body.Str("confirmPassword") : body.Str("confirm"));
                if (token.Length == 0)
                    return Req.Error("Token is required", 400);
                if (password.Length < 6)
                    return Req.Error("Password must be at least 6 characters", 400);
                if (password != confirm)
                    return Req.Error("Passwords do not match", 400);
                var user = await r.Db.FirstAsync("""SELECT * FROM "User" WHERE "resetToken" = @token LIMIT 1""", new { token });
                if (user is null)
                    return Req.Error("Invalid token", 400);
                if (user.Bool("isFirstAdmin"))
                    return Req.Error("Password reset is not allowed for the first admin account", 403);
                if (user.DateN("resetTokenExpiry") is not { } expiry || expiry < DateTime.UtcNow)
                    return Req.Error("Reset token has expired", 400);
                await r.Db.UpdateByIdAsync("User", user.Str("id"), new Dictionary<string, object?>
                {
                    ["password"] = AuthService.HashPassword(password),
                    ["resetToken"] = null,
                    ["resetTokenExpiry"] = null
                });
                return Req.Json(new { ok = true, message = "Password updated" });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return Req.Error("Reset failed", 500);
            }
        }));

        api.MapGet("/signup", Api.Handle(async r =>
        {
            try
            {
                var exists = await r.Db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "User" WHERE "isFirstAdmin" = TRUE)""");
                return Req.Json(new { hasFirstAdmin = exists });
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to check"), 500);
            }
        }));

        api.MapPost("/signup", Api.Handle(async r =>
        {
            try
            {
                if (await r.Db.ScalarAsync<bool>("""SELECT EXISTS (SELECT 1 FROM "User" WHERE "isFirstAdmin" = TRUE)"""))
                    return Req.Error("New registrations are blocked, please contact your CEO.", 400);
                var body = await r.BodyAsync();
                var companyName = Text.SanitizeString(body.Str("companyName"));
                var name = Text.SanitizeString(body.Str("name"));
                var email = Text.SanitizeEmail(body.Str("email"));
                var phone = Text.SanitizeString(body.Str("phone"));
                var password = Text.SanitizeString(body.Str("password"));
                if (name.Length == 0 || email.Length == 0 || password.Length == 0)
                    return Req.Error("Name, email, and password are required", 400);
                var hash = AuthService.HashPassword(password);
                if (companyName.Length > 0)
                {
                    var settings = await r.Db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                    if (settings is not null)
                        await r.Db.UpdateByIdAsync("SystemSettings", settings.Str("id"), new Dictionary<string, object?> { ["companyName"] = companyName });
                    else
                        await r.Db.InsertAsync("SystemSettings", new Dictionary<string, object?> { ["companyName"] = companyName });
                }
                var user = await r.Db.InsertAsync("User", new Dictionary<string, object?>
                {
                    ["name"] = name,
                    ["email"] = email,
                    ["phone"] = phone,
                    ["password"] = hash,
                    ["role"] = "ADMIN",
                    ["isFirstAdmin"] = true,
                    ["isActive"] = true
                });
                foreach (var resource in Resources.All)
                {
                    await r.Db.InsertAsync("UserPermission", new Dictionary<string, object?>
                    {
                        ["userId"] = user.Str("id"),
                        ["resource"] = resource,
                        ["canView"] = true,
                        ["canCreate"] = true,
                        ["canEdit"] = true,
                        ["canDelete"] = true,
                        ["canExport"] = true
                    });
                }
                return Req.Json(new { success = true });
            }
            catch (Exception e)
            {
                if (Api.IsUniqueViolation(e))
                    return Req.Error("This email is already registered", 400);
                return Req.Error(Api.PrismaMessage(e, "Failed to create account"), 500);
            }
        }));

        api.MapGet("/settings/public", Api.Handle(async r =>
        {
            try
            {
                return Req.Json(await SystemSettings.PublicAsync(r.Db));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Failed to fetch public settings: " + e.Message);
                return Req.Json(new { companyName = "Poultry ERP", companyAddress = (string?)null, companyPhone = (string?)null, companyEmail = (string?)null });
            }
        }));
    }

    public static void SetAuthCookie(HttpContext http, string token) =>
        http.Response.Cookies.Append(AuthService.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromSeconds(604_800),
            Path = "/"
        });

    // NEXT_PUBLIC_APP_URL was inlined as http://localhost:4534 in the original build.
    private static string AppUrl() => Environment.GetEnvironmentVariable("NEXT_PUBLIC_APP_URL") is { Length: > 0 } u ? u : "http://localhost:4534";

    private static async Task SendMailAsync(string to, string subject, string html)
    {
        var from = Environment.GetEnvironmentVariable("SMTP_FROM") is { Length: > 0 } f ? f
            : Environment.GetEnvironmentVariable("SMTP_USER") is { Length: > 0 } u ? u : "no-reply@example.com";
        using var client = new SmtpClient(Environment.GetEnvironmentVariable("SMTP_HOST"),
            int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var port) ? port : 587)
        {
            EnableSsl = true,
            Credentials = new System.Net.NetworkCredential(Environment.GetEnvironmentVariable("SMTP_USER"), Environment.GetEnvironmentVariable("SMTP_PASS"))
        };
        using var message = new MailMessage(from, to, subject, html) { IsBodyHtml = true };
        await client.SendMailAsync(message);
    }

    private static string PasswordResetEmail(string name, string link)
    {
        var year = Dates.CurrentYear;
        return "\n<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"UTF-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">\n<title>Password Reset</title>\n</head>\n<body style=\"margin:0;padding:0;width:100%;background-color:#f9fafb;color:#111827;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif;\">\n  <table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\">\n    <tr>\n      <td align=\"center\" style=\"padding:40px 16px;\">\n        <table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"max-width:600px;background-color:#ffffff;border:1px solid #e5e7eb;border-radius:8px;padding:24px;\">\n          <tr>\n            <td>\n              <h1 style=\"font-size:24px;font-weight:700;margin-bottom:24px;\">Password Reset Request</h1>\n              <p style=\"font-size:16px;line-height:1.5;margin:16px 0;\">Hello " + name + ",</p>\n              <p style=\"font-size:16px;line-height:1.5;margin:16px 0;\">You recently requested to reset your password. Click the button below to set a new password. This link will expire in <strong>1 hour</strong>.</p>\n              <p style=\"text-align:center;margin:32px 0;\">\n                <a href=\"" + link + "\" style=\"display:inline-block;padding:12px 24px;font-size:16px;font-weight:600;color:#ffffff;background-color:#2563eb;text-decoration:none;border-radius:6px;\">Reset Password</a>\n              </p>\n              <p style=\"font-size:16px;line-height:1.5;margin:16px 0;\">If you didn't request a password reset, you can safely ignore this email.</p>\n              <p style=\"font-size:16px;line-height:1.5;margin:16px 0;\">Regards,<br/>Poultry ERP Team</p>\n            </td>\n          </tr>\n        </table>\n        <div style=\"font-size:12px;color:#6b7280;margin-top:24px;\">\n          &copy; " + year + " Poultry ERP. All rights reserved.\n        </div>\n      </td>\n    </tr>\n  </table>\n</body>\n</html>\n";
    }
}

/// <summary>lib/rate-limit.ts (in-memory, per process).</summary>
internal static class RateLimit
{
    private static readonly Dictionary<string, (int Count, DateTime Reset)> Entries = new();
    private static readonly Lock Gate = new();

    public static bool Check(string key, TimeSpan window, int max)
    {
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            foreach (var expired in Entries.Where(e => e.Value.Reset < now).Select(e => e.Key).ToList())
                Entries.Remove(expired);
            if (Entries.TryGetValue(key, out var entry))
            {
                if (entry.Count >= max)
                    return false;
                Entries[key] = (entry.Count + 1, entry.Reset);
                return true;
            }
            Entries[key] = (1, now + window);
            return true;
        }
    }
}
