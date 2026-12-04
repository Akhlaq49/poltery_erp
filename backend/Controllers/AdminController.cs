using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/{users,permissions,settings,banks,notifications,activity-logs,impersonate}</summary>
internal static class AdminController
{
    private static readonly string[] CompanyKeys = ["companyName", "companyAddress", "companyPhone", "companyEmail"];
    private static readonly string[] SystemKeys =
    [
        "autoBackupEnabled", "backupTime", "backupTimezone", "backupRetentionDays", "googleDriveFolderId", "googleDriveClientId",
        "googleDriveClientSecret", "emailNotifications", "smsNotifications", "notificationEmail", "notificationPhone", "autoFBRInvoice",
        "fbrInvoiceThreshold"
    ];
    private static readonly string[] HiddenPermissionResources = [Resources.ActivityLog, Resources.Settings];
    private static readonly string[] SettingsResources = [Resources.SettingsUsers, Resources.SettingsCompany, Resources.SettingsSystem, Resources.SettingsBanks];

    private static IResult AuthError(Exception e, string fallback, bool prisma = true)
    {
        if (e.Message == "Unauthorized")
            return Req.Error("Unauthorized", 401);
        if (e.Message == "Forbidden")
            return Req.Error("Forbidden", 403);
        return Req.Error(prisma ? Api.PrismaMessage(e, fallback) : fallback, 500);
    }

    public static void Map(RouteGroupBuilder api)
    {
        MapUsers(api);
        MapSettings(api);
        MapBanks(api);
        MapMisc(api);
    }

    private static void MapUsers(RouteGroupBuilder api)
    {
        api.MapGet("/users", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canView");
                return Req.Json(await r.Db.QueryAsync(
                    $"""
                    SELECT id, name, email, phone, role::text AS role, "isActive", "isFirstAdmin", "lastLoginAt", "createdAt", "updatedAt"
                    FROM "User" {(user.IsFirstAdmin ? "" : "WHERE \"isFirstAdmin\" = FALSE")} ORDER BY "createdAt" DESC
                    """));
            }
            catch (Exception e)
            {
                return AuthError(e, "Failed to load users");
            }
        }));

        api.MapPost("/users", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canCreate");
                var b = await r.BodyAsync();
                if (user.Role != "ADMIN" && Equals(b.Get("role"), "ADMIN"))
                    return Req.Error("Only admins can create admin users", 403);
                if (!b.Truthy("password"))
                    return Req.Error("Password is required", 400);
                var hash = AuthService.HashPassword(JsValue.ToStr(b.Get("password")));
                var created = await r.Db.InsertAsync("User", new Dictionary<string, object?>
                {
                    ["name"] = Prisma.Val(b, "name"), ["email"] = Prisma.Val(b, "email"), ["phone"] = Prisma.Val(b, "phone"),
                    ["role"] = Prisma.Val(b, "role"), ["password"] = hash
                });
                await Audit.LogAsync(r.Db, user.Id, "CREATE", "User", created.Str("id"), null,
                    new Dictionary<string, object?> { ["name"] = b.Get("name"), ["email"] = b.Get("email"), ["role"] = b.Get("role") },
                    BusinessModes.Resolve(b.Str("mode")));
                return Req.Json(created);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("User creation error: " + e.Message);
                if (Api.IsUniqueViolation(e))
                    return Req.Error("This email is already registered. Please use a different email address.", 400);
                return AuthError(e, "Failed to create user");
            }
        }));

        api.MapPut("/users/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canEdit");
                var b = await r.BodyAsync();
                var target = await r.Db.FirstAsync("""SELECT *, role::text AS role FROM "User" WHERE id = @id""", new { id });
                if (target is null)
                    return Req.Error("User not found", 404);
                if (target.Bool("isFirstAdmin"))
                    return Req.Error("First admin account is protected and cannot be modified", 403);
                if (user.Role != "ADMIN" && target.Str("role") == "ADMIN")
                    return Req.Error("Only admins can modify admin users", 403);
                if (user.Role != "ADMIN" && Equals(b.Get("role"), "ADMIN"))
                    return Req.Error("Only admins can assign admin role", 403);
                if (user.Id == target.Str("id"))
                {
                    if (b.Has("name") && !Equals(b.Get("name"), target["name"]))
                        return Req.Error("You cannot change your own name", 403);
                    if (b.Has("email") && !Equals(b.Get("email"), target["email"]))
                        return Req.Error("You cannot change your own email", 403);
                    if (b.Has("role") && !Equals(b.Get("role"), target["role"]))
                        return Req.Error("You cannot change your own role", 403);
                }
                var email = b.Get("email");
                if (!Equals(email, target["email"]) && email is string emailText &&
                    await r.Db.FirstAsync("""SELECT id FROM "User" WHERE email = @emailText""", new { emailText }) is not null)
                    return Req.Error("This email is already registered. Please use a different email address.", 400);
                var data = new Dictionary<string, object?>
                {
                    ["name"] = Prisma.Val(b, "name"), ["email"] = Prisma.Val(b, "email"), ["phone"] = Prisma.Val(b, "phone"), ["role"] = Prisma.Val(b, "role")
                };
                if (b.Truthy("password"))
                    data["password"] = AuthService.HashPassword(JsValue.ToStr(b.Get("password")));
                var updated = await r.Db.UpdateByIdAsync("User", id, data) ?? throw new RecordMissingException();
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "User", updated.Str("id"), null,
                    new Dictionary<string, object?> { ["name"] = b.Get("name"), ["email"] = b.Get("email"), ["role"] = b.Get("role") },
                    BusinessModes.Resolve(b.Str("mode")));
                return Req.Json(updated);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("User update error: " + e.Message);
                if (Api.IsUniqueViolation(e))
                    return Req.Error("This email is already registered. Please use a different email address.", 400);
                return AuthError(e, "Failed to update user");
            }
        }));

        api.MapPatch("/users/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canDelete");
                var b = await r.BodyAsync();
                var target = await r.Db.FirstAsync("""SELECT *, role::text AS role FROM "User" WHERE id = @id""", new { id });
                if (target is null)
                    return Req.Error("User not found", 404);
                if (target.Bool("isFirstAdmin"))
                    return Req.Error("Cannot deactivate first admin", 403);
                if (user.Id == target.Str("id"))
                    return Req.Error("You cannot deactivate your own account", 403);
                if (user.Role != "ADMIN" && target.Str("role") == "ADMIN")
                    return Req.Error("Only admins can update admin users", 403);
                var updated = await r.Db.UpdateByIdAsync("User", id, new Dictionary<string, object?> { ["isActive"] = Prisma.Val(b, "isActive") })
                              ?? throw new RecordMissingException();
                if (Equals(b.Get("isActive"), false))
                    await r.Db.ExecAsync("""DELETE FROM "Session" WHERE "userId" = @id""", new { id });
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "User", updated.Str("id"), null,
                    new Dictionary<string, object?> { ["isActive"] = b.Get("isActive") }, BusinessModes.Resolve(b.Str("mode")));
                return Req.Json(updated);
            }
            catch (Exception e)
            {
                return AuthError(e, "Failed to update user status");
            }
        }));

        api.MapGet("/users/online", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsUsers, "canView");
                var since = Dates.UtcNow.AddMinutes(-5);
                var rows = await r.Db.QueryAsync("""SELECT DISTINCT "userId" FROM "Session" WHERE "lastActivityAt" >= @since""", new { since });
                var result = new Dictionary<string, object?>();
                foreach (var row in rows)
                    result[row.Str("userId")] = true;
                return Req.Json(result);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Failed to fetch online users: " + e.Message);
                return AuthError(e, "Internal Server Error", prisma: false);
            }
        }));

        api.MapGet("/permissions", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canEdit");
                if (user.Role != "ADMIN")
                    return Req.Error("Only admins can manage user permissions", 403);
                var userId = r.Query("userId");
                if (string.IsNullOrEmpty(userId))
                    return Req.Error("User ID required", 400);
                var rows = await r.Db.QueryAsync("""SELECT * FROM "UserPermission" WHERE "userId" = @userId""", new { userId });
                var settings = rows.FirstOrDefault(p => p.Str("resource") == Resources.Settings);
                return Req.Json(Resources.All.Where(res => !HiddenPermissionResources.Contains(res)).Select(res =>
                {
                    var p = rows.FirstOrDefault(x => x.Str("resource") == res) ?? (SettingsResources.Contains(res) ? settings : null);
                    return new Dictionary<string, object?>
                    {
                        ["resource"] = res, ["canView"] = p?.Bool("canView") ?? false, ["canCreate"] = p?.Bool("canCreate") ?? false,
                        ["canEdit"] = p?.Bool("canEdit") ?? false, ["canDelete"] = p?.Bool("canDelete") ?? false, ["canExport"] = p?.Bool("canExport") ?? false
                    };
                }).ToList());
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Permissions GET error: " + e.Message);
                return AuthError(e, "Failed to load permissions");
            }
        }));

        api.MapPut("/permissions", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canEdit");
                if (user.Role != "ADMIN")
                    return Req.Error("Only admins can manage user permissions", 403);
                var b = await r.BodyAsync();
                var userId = b.Get("userId") as string;
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var target = userId is null ? null : await r.Db.FirstAsync("""SELECT "isFirstAdmin" FROM "User" WHERE id = @userId""", new { userId });
                if (target is not null && target.Bool("isFirstAdmin"))
                    return Req.Error("Cannot edit first admin's permissions", 403);
                var permissions = b.Arr("permissions") ?? throw new JsTypeError("Cannot read properties of undefined (reading 'filter')");
                await r.Db.ExecAsync("""DELETE FROM "UserPermission" WHERE "userId" = @userId""", new { userId });
                foreach (var p in permissions.OfType<JsObject>().Where(p => !HiddenPermissionResources.Contains(p.Get("resource") as string)))
                {
                    await r.Db.InsertAsync("UserPermission", new Dictionary<string, object?>
                    {
                        ["userId"] = userId, ["resource"] = p.Get("resource"), ["canView"] = Prisma.Val(p, "canView"),
                        ["canCreate"] = Prisma.Val(p, "canCreate"), ["canEdit"] = Prisma.Val(p, "canEdit"),
                        ["canDelete"] = Prisma.Val(p, "canDelete"), ["canExport"] = Prisma.Val(p, "canExport")
                    });
                }
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "UserPermission", userId ?? "", null,
                    new Dictionary<string, object?> { ["permissions"] = permissions }, mode);
                return Req.Json(new { success = true });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Permissions update error: " + e.Message);
                return AuthError(e, "Failed to update permissions");
            }
        }));
    }

    private static Dictionary<string, object?> CompanySettings(Row s) => new()
    {
        ["companyName"] = s.StrN("companyName") ?? "", ["companyAddress"] = s.StrN("companyAddress") ?? "",
        ["companyPhone"] = s.StrN("companyPhone") ?? "", ["companyEmail"] = s.StrN("companyEmail") ?? ""
    };

    private static Dictionary<string, object?> SystemSettingsView(Row s) => new()
    {
        ["autoBackupEnabled"] = s["autoBackupEnabled"], ["backupTime"] = s["backupTime"], ["backupTimezone"] = s["backupTimezone"],
        ["backupRetentionDays"] = s["backupRetentionDays"], ["emailNotifications"] = s["emailNotifications"],
        ["smsNotifications"] = s["smsNotifications"], ["notificationEmail"] = s.StrN("notificationEmail") is { Length: > 0 } ne ? ne : "",
        ["notificationPhone"] = s.StrN("notificationPhone") is { Length: > 0 } np ? np : "", ["autoFBRInvoice"] = s.Bool("autoFBRInvoice"),
        ["fbrInvoiceThreshold"] = s["fbrInvoiceThreshold"] ?? 50000, ["googleDriveFolderId"] = s.StrN("googleDriveFolderId") is { Length: > 0 } f ? f : "",
        ["googleDriveClientId"] = s.StrN("googleDriveClientId") is { Length: > 0 } ci ? ci : "",
        ["googleDriveClientSecret"] = s.StrN("googleDriveClientSecret") is { Length: > 0 } cs ? cs : "",
        ["isDriveConnected"] = !string.IsNullOrEmpty(s.StrN("googleDriveRefreshToken"))
    };

    private static void MapSettings(RouteGroupBuilder api)
    {
        api.MapGet("/settings", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                var section = r.Query("section") is "company" or "system" ? r.Query("section") : null;
                var company = Access.Has(user, Resources.SettingsCompany, "canView");
                var system = Access.Has(user, Resources.SettingsSystem, "canView");
                if ((section == "company" && !company) || (section == "system" && !system) || (section is null && !company && !system))
                    return Req.Error("Forbidden", 403);
                var settings = await r.Db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1""")
                               ?? await r.Db.InsertAsync("SystemSettings", new Dictionary<string, object?>());
                if (section == "company")
                    return Req.Json(CompanySettings(settings));
                if (section == "system")
                    return Req.Json(SystemSettingsView(settings));
                var result = new Dictionary<string, object?>();
                if (company)
                    foreach (var (k, v) in CompanySettings(settings)) result[k] = v;
                if (system)
                    foreach (var (k, v) in SystemSettingsView(settings)) result[k] = v;
                return Req.Json(result);
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to load settings"), 500);
            }
        }));

        api.MapPut("/settings", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var explicitSection = b.Get("section") is "company" or "system" ? (string)b.Get("section")! : null;
                var hasCompany = CompanyKeys.Any(b.Has);
                var hasSystem = SystemKeys.Any(b.Has);
                var inferred = hasCompany && !hasSystem ? "company" : hasSystem && !hasCompany ? "system" : null;
                var section = explicitSection ?? inferred;
                if (section is null)
                    return Req.Error("A valid settings section is required", 400);
                if (!Access.Has(user, section == "company" ? Resources.SettingsCompany : Resources.SettingsSystem, "canEdit"))
                    return Req.Error("Forbidden", 403);
                object? timezone = Undefined.Value;
                if (section == "system" && b.Has("backupTimezone"))
                {
                    var raw = b.Get("backupTimezone");
                    if (raw is null)
                        timezone = null;
                    else if (raw is not string tz)
                        throw new ErpError("Backup timezone must be a string");
                    else
                    {
                        var trimmed = tz.Trim();
                        if (trimmed.Length == 0)
                            timezone = null;
                        else
                        {
                            try { TimeZoneInfo.FindSystemTimeZoneById(trimmed); }
                            catch { throw new ErpError("Invalid backup timezone"); }
                            timezone = trimmed;
                        }
                    }
                }
                var data = new Dictionary<string, object?>();
                foreach (var key in section == "company" ? CompanyKeys : SystemKeys)
                    if (b.Has(key))
                        data[key] = key == "fbrInvoiceThreshold" && b.Get(key) is not null ? Prisma.ToDecimal(b.Get(key)) : Prisma.Value(b.Get(key));
                if (section == "system" && timezone is not Undefined)
                    data["backupTimezone"] = timezone;
                var existing = await r.Db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                var saved = existing is not null
                    ? await r.Db.UpdateByIdAsync("SystemSettings", existing.Str("id"), data) ?? throw new RecordMissingException()
                    : await r.Db.InsertAsync("SystemSettings", data);
                await Audit.LogAsync(r.Db, user.Id, "UPDATE", "SystemSettings", saved.Str("id"), null, data, mode);
                if (section == "system" && (data.ContainsKey("autoBackupEnabled") || data.ContainsKey("backupTime")
                                            || data.ContainsKey("backupRetentionDays") || data.ContainsKey("backupTimezone")))
                    await BackupScheduler.RescheduleAsync();
                return Req.Json(saved);
            }
            catch (Exception e)
            {
                if (e.Message is "Invalid backup timezone" or "Backup timezone must be a string")
                    return Req.Error("Invalid backup timezone", 400);
                if (e.Message == "Forbidden")
                    return Req.Error("Forbidden", 403);
                Console.Error.WriteLine("Settings update error: " + e.Message);
                return Req.Error(Api.PrismaMessage(e, "Failed to update settings"), 500);
            }
        }));
    }

    private static readonly string[] BankFields =
        ["code", "name", "description", "bankAccountTitle", "bankAccountNumber", "bankIban", "bankSwiftCode", "bankPhoneNumber", "bankBranchCode", "bankBranchAddress", "isActive"];

    private static IResult BankError(Exception e, string log, string fallback)
    {
        if (e is TransferValidationError)
            return Req.Error(e.Message, 400);
        if (e.Message == "Unauthorized")
            return Req.Error("Unauthorized", 401);
        if (e.Message == "Forbidden")
            return Req.Error(e.Message, 403);
        Console.Error.WriteLine(log + e.Message);
        return Req.Error(Api.PrismaMessage(e, fallback), 500);
    }

    private static void MapBanks(RouteGroupBuilder api)
    {
        api.MapGet("/banks", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsBanks, "canView");
                var banks = await r.Db.QueryAsync("""SELECT * FROM "ChartOfAccounts" WHERE "accountSubType" = 'BANK' ORDER BY "isActive" DESC, code ASC""");
                var items = new List<Dictionary<string, object?>>();
                foreach (var a in banks)
                {
                    var usage = await TransferService.BankUsageAsync(r.Db, a.Str("id"));
                    var item = new Dictionary<string, object?>();
                    foreach (var k in new[] { "id", "code", "name", "description", "bankAccountTitle", "bankAccountNumber", "bankIban", "bankSwiftCode",
                                 "bankPhoneNumber", "bankBranchCode", "bankBranchAddress", "isActive", "createdAt", "updatedAt" })
                        item[k] = a[k];
                    item["hasHistory"] = usage.HasHistory;
                    item["referenceCount"] = usage.ReferenceCount;
                    items.Add(item);
                }
                return Req.Json(new { items });
            }
            catch (Exception e)
            {
                return BankError(e, "GET /api/banks error: ", "Failed to load banks");
            }
        }));

        api.MapPost("/banks", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsBanks, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var input = TransferService.NormalizeBankInput(b);
                var bank = await r.Db.TransactionAsync(async db =>
                {
                    var created = await TransferService.CreateBankAsync(db, input);
                    await Audit.LogAsync(db, user.Id, "CREATE", "BankAccount", created.Str("id"), null, created.Pick(BankFields), mode);
                    return created;
                });
                return Req.Json(bank, 201);
            }
            catch (Exception e)
            {
                return BankError(e, "POST /api/banks error: ", "Failed to create bank account");
            }
        }));

        api.MapPut("/banks/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsBanks, "canEdit");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Resolve(r.Query("mode"), b.Str("mode"));
                var input = TransferService.NormalizeBankInput(b);
                var bank = await r.Db.TransactionAsync(async db =>
                {
                    var before = await db.FirstAsync("""SELECT * FROM "ChartOfAccounts" WHERE id = @id""", new { id });
                    var updated = await TransferService.UpdateBankAsync(db, id, input);
                    await Audit.LogAsync(db, user.Id, "UPDATE", "BankAccount", updated.Str("id"), before, updated.Pick(BankFields), mode);
                    return updated;
                });
                return Req.Json(bank);
            }
            catch (Exception e)
            {
                return BankError(e, "PUT /api/banks/[id] error: ", "Failed to update bank account");
            }
        }));

        api.MapDelete("/banks/{id}", Api.Handle(async (r, id) =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsBanks, "canDelete");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var bank = await r.Db.TransactionAsync(async db =>
                {
                    var removed = await TransferService.DeleteBankAsync(db, id);
                    await Audit.LogAsync(db, user.Id, "ARCHIVE", "BankAccount", removed.Str("id"), removed, null, mode);
                    return removed;
                });
                return Req.Json(new { success = true, bank });
            }
            catch (Exception e)
            {
                return BankError(e, "DELETE /api/banks/[id] error: ", "Failed to remove bank account");
            }
        }));
    }

    private static readonly Dictionary<string, string> ActivityEntities = new()
    {
        ["vendor"] = "Vendor", ["customer"] = "Customer", ["b2cpurchase"] = "B2CPurchase", ["b2csale"] = "B2CSale", ["expense"] = "Expense",
        ["payment"] = "Payment", ["user"] = "User", ["chartofaccounts"] = "ChartOfAccounts", ["modetransfer"] = "ModeTransfer"
    };

    private static void MapMisc(RouteGroupBuilder api)
    {
        api.MapGet("/notifications", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                return Req.Json(await r.Db.QueryAsync("""SELECT * FROM "Notification" ORDER BY "createdAt" DESC LIMIT 50"""));
            }
            catch
            {
                return Req.Error("Failed to fetch notifications", 500);
            }
        }));

        api.MapPut("/notifications", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                var b = await r.BodyAsync();
                if (b.Truthy("readAll"))
                    await r.Db.ExecAsync("""UPDATE "Notification" SET read = TRUE WHERE read = FALSE""");
                else if (b.Truthy("id"))
                {
                    if (await r.Db.ExecAsync("""UPDATE "Notification" SET read = TRUE WHERE id = @id""", new { id = JsValue.ToStr(b.Get("id")) }) == 0)
                        throw new RecordMissingException();
                }
                return Req.Json(new { success = true });
            }
            catch
            {
                return Req.Error("Failed to update notifications", 500);
            }
        }));

        api.MapDelete("/notifications", Api.Handle(async r =>
        {
            try
            {
                if (await r.SessionAsync() is null)
                    return Req.Error("Unauthorized", 401);
                var b = await r.BodyAsync();
                if (b.Truthy("clearAll"))
                    await r.Db.ExecAsync("""DELETE FROM "Notification" """);
                else if (b.Truthy("id"))
                {
                    if (await r.Db.ExecAsync("""DELETE FROM "Notification" WHERE id = @id""", new { id = JsValue.ToStr(b.Get("id")) }) == 0)
                        throw new RecordMissingException();
                }
                return Req.Json(new { success = true });
            }
            catch
            {
                return Req.Error("Failed to delete notifications", 500);
            }
        }));

        api.MapGet("/activity-logs", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.ActivityLog, "canView");
                var page = Js.ParseInt(r.Query("page") is { Length: > 0 } p ? p : "1");
                var limit = Js.ParseInt(r.Query("limit") is { Length: > 0 } l ? l : "50");
                if (double.IsNaN(page) || double.IsNaN(limit))
                    throw new Exception("Invalid pagination");
                var mode = BusinessModes.Resolve(r.Query("mode"));
                var where = new List<string> { "a.mode = @mode" };
                var args = new Dictionary<string, object?> { ["mode"] = mode };
                if (r.Query("entity") is { Length: > 0 } entity && entity != "all")
                {
                    where.Add("a.entity = @entity");
                    args["entity"] = ActivityEntities.TryGetValue(entity.ToLowerInvariant(), out var mapped) ? mapped : entity;
                }
                if (r.Query("action") is { Length: > 0 } action && action != "all")
                {
                    where.Add("a.action::text = @action");
                    args["action"] = action.ToUpperInvariant();
                }
                if (r.Query("userId") is { Length: > 0 } userId && userId != "all")
                {
                    where.Add("a.\"userId\" = @userId");
                    args["userId"] = userId;
                }
                var range = Dates.RangeFilter(null, r.Query("fromDate") is { Length: > 0 } f ? f : null, r.Query("toDate") is { Length: > 0 } t ? t : null);
                if (range?.Gte is { } gte)
                {
                    where.Add("a.timestamp >= @gte");
                    args["gte"] = gte;
                }
                if (range?.Lte is { } lte)
                {
                    where.Add("a.timestamp <= @lte");
                    args["lte"] = lte;
                }
                args["skip"] = (long)((page - 1) * limit);
                args["take"] = (long)limit;
                var clause = string.Join(" AND ", where);
                var logs = await r.Db.QueryAsync(
                    $"""
                    SELECT a.*, u.name AS "__name", u.email AS "__email", u.role::text AS "__role"
                    FROM "AuditLog" a JOIN "User" u ON u.id = a."userId"
                    WHERE {clause} ORDER BY a.timestamp DESC OFFSET @skip LIMIT @take
                    """, args);
                var total = await r.Db.ScalarAsync<long>($"""SELECT count(*) FROM "AuditLog" a WHERE {clause}""", args);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["logs"] = logs.Select(row =>
                    {
                        var log = row.Without("__name", "__email", "__role");
                        log["user"] = new Row { ["name"] = row["__name"], ["email"] = row["__email"], ["role"] = row["__role"] };
                        return log;
                    }).ToList(),
                    ["pagination"] = new Dictionary<string, object?>
                    {
                        ["total"] = total, ["page"] = page, ["limit"] = limit, ["pages"] = Math.Ceiling(total / limit)
                    }
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("GET /api/activity-logs error: " + e.Message);
                return Req.Error("Internal server error", 500);
            }
        }));

        api.MapPost("/impersonate", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.SettingsUsers, "canEdit");
                if (user.Role != "ADMIN")
                    return Req.Error("Only admins can impersonate users", 403);
                var b = await r.BodyAsync();
                var targetUserId = b.Get("targetUserId");
                if (!JsValue.Truthy(targetUserId))
                    return Req.Error("Target user ID is required", 400);
                var mode = JsValue.Truthy(b.Get("mode")) ? b.Get("mode") as string : r.Query("mode") is { Length: > 0 } q ? q : null;
                var token = await AuthService.StartImpersonationAsync(r.Db, user.Id, JsValue.ToStr(targetUserId), mode);
                r.Http.Response.Cookies.Append(AuthService.CookieName, token, new CookieOptions
                {
                    HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromSeconds(7200), Path = "/"
                });
                return Req.Json(new { success = true });
            }
            catch (Exception e)
            {
                return AuthError(e, "Impersonation failed");
            }
        }));

        api.MapDelete("/impersonate", Api.Handle(async r =>
        {
            try
            {
                var token = r.Cookie(AuthService.CookieName);
                if (string.IsNullOrEmpty(token))
                    return Req.Error("No session found", 401);
                var fresh = await AuthService.ExitImpersonationAsync(r.Db, token, r.Query("mode") is { Length: > 0 } m ? m : null);
                AuthController.SetAuthCookie(r.Http, fresh);
                return Req.Json(new { success = true });
            }
            catch (Exception e)
            {
                return Req.Error(Api.PrismaMessage(e, "Failed to exit impersonation"), 500);
            }
        }));
    }
}
