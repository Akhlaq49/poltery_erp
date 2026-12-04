using System.Text.Json;
using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Database;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/backup/* and app/api/drive/*</summary>
internal static class BackupController
{
    private static string RedirectUri =>
        Environment.GetEnvironmentVariable("GOOGLE_DRIVE_OAUTH_REDIRECT") is { Length: > 0 } r ? r : "http://localhost:4534/api/drive/callback";

    private static IResult Fail(Exception e, bool successFlag = false)
    {
        object Body(string message) => successFlag
            ? new Dictionary<string, object?> { ["success"] = false, ["error"] = message }
            : new Dictionary<string, object?> { ["error"] = message };
        if (e.Message == "Unauthorized")
            return Req.Json(Body("Unauthorized"), 401);
        if (e.Message == "Forbidden")
            return Req.Json(Body("Forbidden"), 403);
        return Req.Json(Body(e.Message), 500);
    }

    private static object? JsonValue(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/backup/list", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canView");
                var records = await r.Db.QueryAsync("""SELECT * FROM "Backup" ORDER BY "createdAt" DESC""");
                DriveClient? drive;
                try { drive = await Backups.DriveOrNullAsync(r.Db) ?? throw new Exception(); }
                catch { drive = null; }
                var items = new List<Dictionary<string, object?>>();
                var known = new HashSet<string>();
                var missing = new List<string>();
                foreach (var e in records)
                {
                    var item = new Dictionary<string, object?>
                    {
                        ["id"] = e.Str("id"), ["filename"] = e.Str("filename"), ["fileSize"] = e.Long("fileSize").ToString(),
                        ["driveFileId"] = e.StrN("driveFileId") is { Length: > 0 } d ? d : null, ["status"] = e.Str("status"), ["createdAt"] = e["createdAt"]
                    };
                    if (e.StrN("driveFileId") is { Length: > 0 } fileId)
                        known.Add(fileId);
                    if (drive is not null && e.StrN("driveFileId") is { Length: > 0 } id)
                    {
                        try
                        {
                            var meta = await drive.GetAsync(id, "id,name,webViewLink,createdTime,size");
                            item["webViewLink"] = JsonValue(meta, "webViewLink");
                            if (JsonValue(meta, "createdTime") is string created)
                                item["createdAt"] = Dates.ParseJsDate(created);
                            if (JsonValue(meta, "size") is string size)
                                item["fileSize"] = size;
                            known.Add(id);
                        }
                        catch (Exception ex)
                        {
                            if (Backups.IsNotFound(ex))
                            {
                                missing.Add(e.Str("id"));
                                continue;
                            }
                            item["webViewLink"] = null;
                            item["status"] = e.StrN("status") is { Length: > 0 } st ? st : "missing";
                        }
                    }
                    items.Add(item);
                }
                if (missing.Count > 0)
                    await r.Db.ExecAsync("""DELETE FROM "Backup" WHERE id = ANY(@ids)""", new { ids = missing.ToArray() });
                if (drive is not null)
                {
                    try
                    {
                        var folder = await Backups.FolderIdAsync(r.Db);
                        if (folder is not null)
                        {
                            var added = 0;
                            foreach (var f in await drive.ListAsync($"'{folder}' in parents and trashed = false", "files(id,name,webViewLink,createdTime,size)", 50, "createdTime desc"))
                            {
                                if (JsonValue(f, "id") is not string id || known.Contains(id))
                                    continue;
                                if (added >= 10)
                                    break;
                                items.Add(new Dictionary<string, object?>
                                {
                                    ["id"] = $"drive_{id}", ["filename"] = JsonValue(f, "name"), ["fileSize"] = JsonValue(f, "size"), ["driveFileId"] = id,
                                    ["webViewLink"] = JsonValue(f, "webViewLink"), ["status"] = "uploaded",
                                    ["createdAt"] = JsonValue(f, "createdTime") is string c ? Dates.ParseJsDate(c) : Dates.UtcNow
                                });
                                added++;
                            }
                        }
                    }
                    catch { }
                }
                return Req.Json(items.OrderByDescending(i => i["createdAt"] is DateTime d ? d : DateTime.MinValue).ToList());
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        }));

        api.MapGet("/backup/status", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canView");
                return Req.Json(await BackupScheduler.StatusAsync(r.Db));
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        }));

        api.MapDelete("/backup/delete", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canDelete");
                var id = r.Query("id");
                var ids = r.Query("ids");
                if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(ids))
                    return Req.Error("ID or IDs required", 400);
                var all = !string.IsNullOrEmpty(id) ? [id] : ids!.Split(',');
                var dbIds = all.Where(x => !x.StartsWith("drive_", StringComparison.Ordinal)).ToArray();
                var driveIds = all.Where(x => x.StartsWith("drive_", StringComparison.Ordinal)).Select(x => x["drive_".Length..]).ToList();
                var records = await r.Db.QueryAsync("""SELECT * FROM "Backup" WHERE id = ANY(@dbIds)""", new { dbIds });
                if (records.Count == 0 && driveIds.Count == 0)
                    return Req.Error("Backups not found", 404);
                var drive = await Backups.DriveAsync(r.Db);
                var files = new HashSet<string>(driveIds);
                foreach (var rec in records)
                    if (rec.StrN("driveFileId") is { Length: > 0 } f)
                        files.Add(f);
                foreach (var f in files)
                {
                    try { await drive.DeleteAsync(f); }
                    catch (Exception ex) { Console.Error.WriteLine($"Failed to delete backup {f} from Drive: {ex.Message}"); }
                }
                if (dbIds.Length > 0)
                    await r.Db.ExecAsync("""DELETE FROM "Backup" WHERE id = ANY(@dbIds)""", new { dbIds });
                await Notifications.CreateAsync(r.Db, "Backups Deleted", $"Successfully deleted {records.Count + driveIds.Count} backup(s).", "info", "/settings");
                return Req.Json(new { success = true, count = records.Count + driveIds.Count });
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        }));

        api.MapGet("/backup/download", async (HttpContext http, IDatabaseConnectionFactory factory) =>
        {
            await using var db = await Db.OpenAsync(factory);
            var r = new Req(http, db);
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canExport");
                var id = r.Query("id");
                var driveId = r.Query("driveId");
                if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(driveId))
                    return Req.Error("Backup ID or Drive ID required", 400);
                var fileId = driveId;
                var name = "backup.dump";
                if (!string.IsNullOrEmpty(id) && !id.StartsWith("drive_", StringComparison.Ordinal))
                {
                    var rec = await db.FirstAsync("""SELECT * FROM "Backup" WHERE id = @id""", new { id });
                    if (rec?.StrN("driveFileId") is not { Length: > 0 } f)
                        return Req.Error("Backup not found or no Drive file associated", 404);
                    fileId = f;
                    name = rec.Str("filename");
                }
                else if (id?.StartsWith("drive_", StringComparison.Ordinal) == true)
                    fileId = id["drive_".Length..];
                if (string.IsNullOrEmpty(fileId))
                    return Req.Error("Invalid Drive ID", 400);
                var drive = await Backups.DriveAsync(db);
                var stream = await drive.DownloadAsync(fileId);
                string? size = null;
                try
                {
                    var meta = await drive.GetAsync(fileId, "name,size");
                    if (JsonValue(meta, "name") is string n && n.Length > 0) name = n;
                    if (JsonValue(meta, "size") is string s && s.Length > 0) size = s;
                }
                catch { }
                http.Response.Headers.ContentDisposition = $"attachment; filename=\"{name}\"";
                if (size is not null)
                    http.Response.ContentLength = long.Parse(size);
                return Results.Stream(stream, "application/octet-stream");
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        });

        api.MapPost("/backup/trigger", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canCreate");
                var result = await Backups.RunAsync(r.Db);
                return Req.Json(new Dictionary<string, object?>
                {
                    ["success"] = result.Success, ["info"] = result.Info is { } i ? new RawJson(i.GetRawText()) : null, ["error"] = result.Error
                }.Where(kv => kv.Key != "info" || result.Info is not null).Where(kv => kv.Key != "error" || result.Error is not null).ToDictionary());
            }
            catch (Exception e)
            {
                return Fail(e, successFlag: true);
            }
        }));

        api.MapGet("/backup/trigger/stream", async (HttpContext http, IDatabaseConnectionFactory factory) =>
        {
            await using var db = await Db.OpenAsync(factory);
            var r = new Req(http, db);
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canCreate");
            }
            catch (Exception e)
            {
                await Req.Json(new { error = e.Message == "Unauthorized" ? "Unauthorized" : "Forbidden" }, e.Message == "Unauthorized" ? 401 : 403).ExecuteAsync(http);
                return;
            }
            await StartSseAsync(http);
            string? path = null;
            try
            {
                await SendAsync(http, new { type = "log", message = "Starting backup" });
                var name = await Backups.FileNameAsync(db);
                path = Path.Combine(Path.GetTempPath(), name);
                await Backups.DumpToFileAsync(path, (type, text) => SendAsync(http, new { type, message = text }));
                await SendAsync(http, new { type = "log", message = $"Dump created at {path}" });
                await SendAsync(http, new { type = "log", message = "Uploading to Google Drive" });
                var info = await Backups.UploadAsync(db, path, name);
                await SendAsync(http, new { type = "log", message = $"Uploaded: {JsonValue(info, "id") ?? JsonValue(info, "name")}" });
                try
                {
                    await db.InsertAsync("Backup", new Dictionary<string, object?>
                    {
                        ["filename"] = name, ["fileSize"] = new FileInfo(path).Length, ["driveFileId"] = JsonValue(info, "id"), ["status"] = "uploaded"
                    });
                }
                catch
                {
                    await SendAsync(http, new { type = "log", message = "Warning: failed to record backup in DB" });
                }
                await Notifications.CreateAsync(db, "Manual Backup Success", $"Manual database backup {name} uploaded successfully to Google Drive.", "success", "/settings");
                await SendAsync(http, new { type = "done", success = true, message = "Backup completed" });
            }
            catch (Exception e)
            {
                await Notifications.CreateAsync(db, "Manual Backup Failed", $"Manual backup failed: {e.Message}", "error", "/settings");
                await SendAsync(http, new { type = "error", message = e.Message });
            }
            finally
            {
                if (path is not null)
                    try { File.Delete(path); } catch { }
            }
        });

        api.MapPost("/backup/upload", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canEdit");
                var form = await r.Http.Request.ReadFormAsync();
                var file = form.Files.GetFile("file");
                if (file is null)
                    return Req.Error("No file uploaded", 400);
                if (!file.FileName.EndsWith(".dump", StringComparison.Ordinal))
                    return Req.Error("Invalid file format. Only .dump files are allowed.", 400);
                var uploadId = Guid.NewGuid().ToString();
                await using (var target = File.Create(Path.Combine(Path.GetTempPath(), $"{uploadId}.dump")))
                    await file.CopyToAsync(target);
                return Req.Json(new { success = true, uploadId, filename = file.FileName, size = file.Length });
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        }));

        api.MapGet("/backup/restore", RestoreAsync);

        api.MapGet("/drive/oauth-url", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canEdit");
                var clientId = Environment.GetEnvironmentVariable("GOOGLE_DRIVE_CLIENT_ID") is { Length: > 0 } c ? c : null;
                try
                {
                    if (await r.Db.FirstAsync("""SELECT "googleDriveClientId" FROM "SystemSettings" LIMIT 1""") is { } s)
                        clientId ??= s.StrN("googleDriveClientId") is { Length: > 0 } sc ? sc : null;
                }
                catch { }
                if (clientId is null)
                    throw new Exception("Missing Google Drive Client ID in settings or env");
                var query = new Dictionary<string, string>
                {
                    ["access_type"] = "offline", ["prompt"] = "consent", ["scope"] = "https://www.googleapis.com/auth/drive.file",
                    ["state"] = Guid.NewGuid().ToString(), ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = RedirectUri
                };
                var url = "https://accounts.google.com/o/oauth2/v2/auth?" + string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
                return Req.Json(new { url });
            }
            catch (Exception e)
            {
                return Fail(e);
            }
        }));

        api.MapGet("/drive/callback", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync() ?? throw new ErpError("Unauthorized");
                if (!Access.Has(user, Resources.SettingsSystem, "canEdit"))
                    throw new ErpError("Forbidden");
                var code = r.Query("code");
                if (string.IsNullOrEmpty(code))
                    return Req.Error("Missing code", 400);
                var clientId = Environment.GetEnvironmentVariable("GOOGLE_DRIVE_CLIENT_KEY") is { Length: > 0 } c ? c : null;
                var secret = Environment.GetEnvironmentVariable("GOOGLE_DRIVE_CLIENT_SECRET") ?? "";
                try
                {
                    if (await r.Db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1""") is { } s)
                    {
                        clientId ??= s.StrN("googleDriveClientId") is { Length: > 0 } sc ? sc : null;
                        if (secret.Length == 0)
                            secret = s.StrN("googleDriveClientSecret") ?? "";
                    }
                }
                catch { }
                if (clientId is null)
                    throw new Exception("Missing Google Drive Client ID in settings or env");
                using var http = new HttpClient();
                var response = await http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = code, ["client_id"] = clientId, ["client_secret"] = secret, ["redirect_uri"] = RedirectUri, ["grant_type"] = "authorization_code"
                }));
                var body = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!response.IsSuccessStatusCode)
                    throw new Exception(doc.RootElement.TryGetProperty("error", out var err) ? err.GetString() : body);
                var refresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
                var encrypted = refresh is not null ? TokenCrypto.Encrypt(Environment.GetEnvironmentVariable("DRIVE_TOKEN_ENCRYPTION_KEY"), refresh) : null;
                var settings = await r.Db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                if (settings is not null)
                    await r.Db.UpdateByIdAsync("SystemSettings", settings.Str("id"), new Dictionary<string, object?> { ["googleDriveRefreshToken"] = encrypted });
                else
                    await r.Db.InsertAsync("SystemSettings", new Dictionary<string, object?> { ["googleDriveRefreshToken"] = encrypted });
                return Results.Redirect(AppUrl + "/settings?tab=system&drive_connected=1");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Drive callback error: " + e.Message);
                var message = e.Message == "Forbidden" ? "You do not have permission to connect Google Drive" : e.Message;
                return Results.Redirect($"{AppUrl}/settings?tab=system&drive_error={Uri.EscapeDataString(message)}");
            }
        }));

        api.MapPost("/drive/disconnect", Api.Handle(async r =>
        {
            try
            {
                await r.RequirePermissionAsync(Resources.SettingsSystem, "canEdit");
                var settings = await r.Db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""")
                               ?? await r.Db.InsertAsync("SystemSettings", new Dictionary<string, object?>());
                await r.Db.UpdateByIdAsync("SystemSettings", settings.Str("id"), new Dictionary<string, object?> { ["googleDriveRefreshToken"] = null });
                return Req.Json(new { success = true });
            }
            catch (Exception e)
            {
                return Fail(e, successFlag: true);
            }
        }));
    }

    // NEXT_PUBLIC_APP_URL inlined as http://localhost:4534 in the original build.
    private static string AppUrl => Environment.GetEnvironmentVariable("NEXT_PUBLIC_APP_URL") is { Length: > 0 } u ? u.TrimEnd('/') : "http://localhost:4534";

    private static async Task StartSseAsync(HttpContext http)
    {
        http.Response.StatusCode = 200;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers.Connection = "keep-alive";
        await http.Response.Body.FlushAsync();
    }

    private static async Task SendAsync(HttpContext http, object payload)
    {
        await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(payload, JsonConventions.Options)}\n\n");
        await http.Response.Body.FlushAsync();
    }

    private static async Task RestoreAsync(HttpContext http, IDatabaseConnectionFactory factory)
    {
        await using var db = await Db.OpenAsync(factory);
        var r = new Req(http, db);
        try
        {
            await r.RequirePermissionAsync(Resources.SettingsSystem, "canEdit");
        }
        catch (Exception e)
        {
            await Req.Json(new { error = e.Message == "Unauthorized" ? "Unauthorized" : "Forbidden" }, e.Message == "Unauthorized" ? 401 : 403).ExecuteAsync(http);
            return;
        }
        var backupId = r.Query("backupId");
        var uploadId = r.Query("uploadId");
        var uploadName = r.Query("filename") is { Length: > 0 } fn ? fn : "uploaded-backup.dump";
        if (string.IsNullOrEmpty(backupId) && string.IsNullOrEmpty(uploadId))
        {
            await Req.Error("backupId or uploadId required", 400).ExecuteAsync(http);
            return;
        }
        await StartSseAsync(http);
        string? path = null;
        Dictionary<string, object?>? record = null;
        try
        {
            await SendAsync(http, new { type = "log", message = "Starting restore" });
            if (!string.IsNullOrEmpty(uploadId))
            {
                path = Path.Combine(Path.GetTempPath(), $"{uploadId}.dump");
                if (!File.Exists(path))
                    throw new Exception("Uploaded backup file not found or expired.");
                var size = new FileInfo(path).Length;
                await SendAsync(http, new { type = "log", message = $"Using uploaded file: {uploadName} ({size} bytes)" });
                record = new() { ["filename"] = uploadName, ["fileSize"] = size, ["status"] = "restored", ["createdAt"] = Dates.UtcNow };
            }
            else if (backupId!.StartsWith("drive_", StringComparison.Ordinal))
            {
                var fileId = backupId["drive_".Length..];
                await SendAsync(http, new { type = "log", message = $"Downloading from Drive ({fileId})" });
                var drive = await Backups.DriveAsync(db);
                try
                {
                    var meta = await drive.GetAsync(fileId, "id,name,size,createdTime");
                    record = new()
                    {
                        ["filename"] = JsonValue(meta, "name"), ["fileSize"] = JsonValue(meta, "size") is string s ? long.Parse(s) : null,
                        ["driveFileId"] = JsonValue(meta, "id"), ["status"] = "restored",
                        ["createdAt"] = JsonValue(meta, "createdTime") is string c ? Dates.ParseJsDate(c) : Dates.UtcNow
                    };
                }
                catch { }
                path = await DownloadToTempAsync(drive, fileId);
                await SendAsync(http, new { type = "log", message = $"Downloaded to {path}" });
            }
            else
            {
                var backup = await db.FirstAsync("""SELECT * FROM "Backup" WHERE id = @backupId""", new { backupId }) ?? throw new Exception("Backup record not found");
                record = new()
                {
                    ["id"] = backup.Str("id"), ["filename"] = backup.Str("filename"), ["fileSize"] = backup.Long("fileSize"),
                    ["driveFileId"] = backup.StrN("driveFileId"), ["status"] = "restored", ["createdAt"] = backup.Date("createdAt")
                };
                if (backup.StrN("driveFileId") is not { Length: > 0 } fileId)
                    throw new Exception("Backup file not available on server. Please download and restore via import.");
                await SendAsync(http, new { type = "log", message = $"Downloading from Drive ({fileId})" });
                path = await DownloadToTempAsync(await Backups.DriveAsync(db), fileId);
                await SendAsync(http, new { type = "log", message = $"Downloaded to {path}" });
            }
            if (path is null)
                throw new Exception("No backup file to restore");
            await SendAsync(http, new { type = "log", message = "Starting restore" });
            var code = await Backups.RestoreFromFileAsync(path, (type, text) => SendAsync(http, new { type, message = text }));
            await using var fresh = await Db.OpenAsync(factory); // the restore replaced every table; use a new connection
            if (code == 0)
            {
                await Notifications.CreateAsync(fresh, "Restore Success",
                    $"Database restore from backup {(record?["filename"] as string is { Length: > 0 } f ? f : "unknown")} completed successfully.", "success", "/settings");
                await SendAsync(http, new { type = "done", success = true, message = "Restore completed" });
                try
                {
                    if (record is not null)
                        await PersistRestoredAsync(fresh, record, uploadId, path, uploadName);
                }
                catch
                {
                    await SendAsync(http, new { type = "log", message = "Warning: failed to persist backup record after restore" });
                }
            }
            else
            {
                await Notifications.CreateAsync(fresh, "Restore Failed", $"Database restore failed with exit code {code}.", "error", "/settings");
                await SendAsync(http, new { type = "done", success = false, message = $"Restore exited with code {code}" });
                try
                {
                    if (record?["id"] is string id)
                        await UpsertBackupAsync(fresh, id, record, "failed");
                }
                catch { }
            }
        }
        catch (Exception e)
        {
            await SendAsync(http, new { type = "error", message = e.Message });
        }
        finally
        {
            if (path is not null)
                try { File.Delete(path); } catch { }
        }
    }

    private static async Task<string> DownloadToTempAsync(DriveClient drive, string fileId)
    {
        var path = Path.Combine(Path.GetTempPath(), $"restore-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.dump");
        await using var source = await drive.DownloadAsync(fileId);
        await using var target = File.Create(path);
        await source.CopyToAsync(target);
        return path;
    }

    private static async Task UpsertBackupAsync(Db db, string id, Dictionary<string, object?> record, string status)
    {
        if (await db.FirstAsync("""SELECT id FROM "Backup" WHERE id = @id""", new { id }) is not null)
            await db.ExecAsync("""UPDATE "Backup" SET status = @status WHERE id = @id""", new { status, id });
        else
            await db.InsertAsync("Backup", new Dictionary<string, object?>
            {
                ["id"] = id, ["filename"] = record["filename"], ["fileSize"] = record["fileSize"], ["driveFileId"] = record.GetValueOrDefault("driveFileId"),
                ["status"] = status, ["createdAt"] = record["createdAt"] ?? Dates.UtcNow
            });
    }

    private static async Task PersistRestoredAsync(Db db, Dictionary<string, object?> record, string? uploadId, string path, string uploadName)
    {
        if (!string.IsNullOrEmpty(uploadId))
        {
            try
            {
                var info = await Backups.UploadAsync(db, path, uploadName);
                if (JsonValue(info, "id") is string id)
                {
                    record["driveFileId"] = id;
                    record["webViewLink"] = JsonValue(info, "webViewLink");
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Failed to archive manual restore to Drive: " + e.Message);
            }
        }
        if (record.GetValueOrDefault("id") is string existingId)
        {
            await UpsertBackupAsync(db, existingId, record, "restored");
            return;
        }
        var drive = record.GetValueOrDefault("driveFileId") as string;
        var match = drive is not null ? await db.FirstAsync("""SELECT id FROM "Backup" WHERE "driveFileId" = @drive LIMIT 1""", new { drive }) : null;
        if (match is not null)
            await db.UpdateByIdAsync("Backup", match.Str("id"), new Dictionary<string, object?> { ["status"] = "restored", ["driveFileId"] = drive });
        else
            await db.InsertAsync("Backup", new Dictionary<string, object?>
            {
                ["filename"] = record["filename"], ["fileSize"] = record["fileSize"], ["driveFileId"] = drive, ["status"] = "restored",
                ["createdAt"] = record["createdAt"] ?? Dates.UtcNow
            });
    }
}
