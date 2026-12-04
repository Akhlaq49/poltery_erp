using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Poultry.Domain;
using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>lib/crypto.ts — AES-256-GCM with sha256(key); "iv.tag.ciphertext" in base64 (compatible with the original).</summary>
public static class TokenCrypto
{
    public static string? Encrypt(string? key, string? value)
    {
        if (string.IsNullOrEmpty(key) || value is null)
            return value;
        var k = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var iv = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(value);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(k, 16);
        aes.Encrypt(iv, plain, cipher, tag);
        return Convert.ToBase64String(iv) + "." + Convert.ToBase64String(tag) + "." + Convert.ToBase64String(cipher);
    }

    public static string? Decrypt(string? key, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        if (string.IsNullOrEmpty(key))
            return value;
        try
        {
            var parts = value.Split('.');
            if (parts.Length != 3)
                return value;
            var iv = Convert.FromBase64String(parts[0]);
            var tag = Convert.FromBase64String(parts[1]);
            var cipher = Convert.FromBase64String(parts[2]);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 16);
            aes.Decrypt(iv, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return value;
        }
    }
}

public sealed class DriveApiException(int status, string message, string? reason) : Exception(message)
{
    public int Status { get; } = status;
    public string? Reason { get; } = reason;
}

/// <summary>Minimal Google Drive v3 client (the subset of googleapis the original used).</summary>
public sealed class DriveClient(string accessToken)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    private HttpRequestMessage Request(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw Error((int)response.StatusCode, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static DriveApiException Error(int status, string body)
    {
        string message = body;
        string? reason = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                message = error.TryGetProperty("message", out var m) ? m.GetString() ?? body : body;
                if (error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                    && errors[0].TryGetProperty("reason", out var r))
                    reason = r.GetString();
            }
        }
        catch { }
        return new DriveApiException(status, message, reason);
    }

    public async Task<JsonElement> GetAsync(string fileId, string fields) =>
        await ReadAsync(await Http.SendAsync(Request(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?fields={Uri.EscapeDataString(fields)}")));

    public async Task<Stream> DownloadAsync(string fileId)
    {
        var response = await Http.SendAsync(Request(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?alt=media"), HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
            throw Error((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadAsStreamAsync();
    }

    public async Task<List<JsonElement>> ListAsync(string q, string fields, int? pageSize = null, string? orderBy = null)
    {
        var url = $"https://www.googleapis.com/drive/v3/files?q={Uri.EscapeDataString(q)}&fields={Uri.EscapeDataString(fields)}"
                  + (pageSize is not null ? $"&pageSize={pageSize}" : "") + (orderBy is not null ? $"&orderBy={Uri.EscapeDataString(orderBy)}" : "");
        var json = await ReadAsync(await Http.SendAsync(Request(HttpMethod.Get, url)));
        return json.TryGetProperty("files", out var files) ? files.EnumerateArray().ToList() : [];
    }

    public async Task DeleteAsync(string fileId)
    {
        var response = await Http.SendAsync(Request(HttpMethod.Delete, $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}"));
        if (!response.IsSuccessStatusCode)
            throw Error((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public async Task<string?> CreateFolderAsync(string name)
    {
        var request = Request(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files?fields=id");
        request.Content = new StringContent(JsonSerializer.Serialize(new { name, mimeType = "application/vnd.google-apps.folder" }), Encoding.UTF8, "application/json");
        var json = await ReadAsync(await Http.SendAsync(request));
        return json.TryGetProperty("id", out var id) ? id.GetString() : null;
    }

    public async Task<JsonElement> UploadAsync(string path, string name, string? parent)
    {
        var request = Request(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name,webViewLink,createdTime");
        var metadata = parent is null ? JsonSerializer.Serialize(new { name }) : JsonSerializer.Serialize(new { name, parents = new[] { parent } });
        var content = new MultipartContent("related");
        content.Add(new StringContent(metadata, Encoding.UTF8, "application/json"));
        var file = new StreamContent(File.OpenRead(path));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file);
        request.Content = content;
        return await ReadAsync(await Http.SendAsync(request));
    }
}

/// <summary>lib/backup.ts</summary>
public static partial class Backups
{
    private static readonly HttpClient Http = new();
    public static string ConnectionString { get; set; } = "";

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    public static bool IsValidTimeZone(string id)
    {
        try { TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch { return false; }
    }

    /// <summary>buildBackupFilename(date): Backup_{INITIALS}_{yyyy-MM-dd_HH-mm-ss}.dump in the backup timezone.</summary>
    public static async Task<string> FileNameAsync(Db db, DateTime? at = null)
    {
        var settings = await db.FirstAsync("""SELECT "companyName", "backupTimezone" FROM "SystemSettings" LIMIT 1""");
        var words = WordPattern().Matches(settings?.StrN("companyName")?.Trim() ?? "").Select(m => char.ConvertFromUtf32(char.ConvertToUtf32(m.Value, 0)));
        var initials = string.Concat(words).ToUpperInvariant();
        if (initials.Length == 0)
            initials = "BACKUP";
        var tzId = settings?.StrN("backupTimezone")?.Trim() is { Length: > 0 } tz && IsValidTimeZone(tz) ? tz : Dates.Zone.Id;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tzId);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at ?? DateTime.UtcNow, DateTimeKind.Utc), zone);
        return $"Backup_{initials}_{local:yyyy-MM-dd_HH-mm-ss}.dump";
    }

    /// <summary>Writes a full database backup (see <see cref="SqlServerBackup"/>). Progress lines go to the callback.</summary>
    public static Task DumpToFileAsync(string path, Func<string, string, Task>? onOutput = null) =>
        SqlServerBackup.DumpAsync(ConnectionString, path, onOutput is null ? null : text => onOutput("stdout", text));

    /// <summary>Replaces the database contents with a backup file; returns 0 on success (like the original's pg_restore exit code).</summary>
    public static Task<int> RestoreFromFileAsync(string path, Func<string, string, Task>? onOutput = null) =>
        SqlServerBackup.RestoreAsync(ConnectionString, path, onOutput);

    /// <summary>createDatabaseDump(): full backup to the temp folder.</summary>
    public static async Task<(string Path, string FileName)> DumpAsync(Db db)
    {
        var fileName = await FileNameAsync(db);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), fileName);
        try
        {
            await DumpToFileAsync(path);
        }
        catch (Exception e)
        {
            throw new Exception($"Backup failed: {e.Message}");
        }
        return (path, fileName);
    }

    public static async Task<DriveClient?> DriveOrNullAsync(Db db)
    {
        var clientId = Env("GOOGLE_DRIVE_CLIENT_KEY");
        var secret = Env("GOOGLE_DRIVE_CLIENT_SECRET");
        var refresh = Env("GOOGLE_DRIVE_REFRESH_TOKEN");
        Row? settings = null;
        try { settings = await db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1"""); } catch { }
        if (settings is not null)
        {
            clientId ??= settings.StrN("googleDriveClientId") is { Length: > 0 } c ? c : null;
            secret ??= settings.StrN("googleDriveClientSecret") is { Length: > 0 } s ? s : null;
            refresh ??= settings.StrN("googleDriveRefreshToken") is { Length: > 0 } r ? r : null;
        }
        var key = Env("DRIVE_TOKEN_ENCRYPTION_KEY");
        if (refresh is not null)
            refresh = TokenCrypto.Decrypt(key, refresh) ?? refresh;
        if (clientId is null || secret is null || refresh is null)
            return null;
        var response = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["client_secret"] = secret, ["refresh_token"] = refresh, ["grant_type"] = "refresh_token"
        }));
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            using var err = JsonDocument.Parse(body);
            throw new Exception(err.RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : err.RootElement.TryGetProperty("error", out var e) ? e.GetString() : body);
        }
        using var doc = JsonDocument.Parse(body);
        var accessToken = doc.RootElement.GetProperty("access_token").GetString()!;
        if (doc.RootElement.TryGetProperty("refresh_token", out var rotated) && rotated.GetString() is { } newRefresh && newRefresh != refresh)
        {
            try
            {
                var encrypted = TokenCrypto.Encrypt(key, newRefresh);
                var existing = await db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                if (existing is not null)
                    await db.UpdateByIdAsync("SystemSettings", existing.Str("id"), new Dictionary<string, object?> { ["googleDriveRefreshToken"] = encrypted });
                else
                    await db.InsertAsync("SystemSettings", new Dictionary<string, object?> { ["googleDriveRefreshToken"] = encrypted });
            }
            catch { }
        }
        return new DriveClient(accessToken);
    }

    public static async Task<DriveClient> DriveAsync(Db db) =>
        await DriveOrNullAsync(db) ?? throw new Exception("No Google Drive auth configured — set up OAuth client and connect via Settings");

    public static async Task<string?> FolderIdAsync(Db db)
    {
        var folder = Env("GOOGLE_DRIVE_FOLDER_ID");
        try
        {
            if (await db.ScalarAsync<string>("""SELECT "googleDriveFolderId" FROM "SystemSettings" LIMIT 1""") is { Length: > 0 } f)
                folder = f;
        }
        catch { }
        return folder;
    }

    /// <summary>isDriveFileNotFoundError</summary>
    public static bool IsNotFound(Exception e) =>
        e is DriveApiException d && (d.Status == 404 || d.Reason == "notFound") || NotFound().IsMatch(e.Message);

    /// <summary>uploadToDrive(path, name)</summary>
    public static async Task<JsonElement> UploadAsync(Db db, string path, string name)
    {
        var drive = await DriveAsync(db);
        var folder = await FolderIdAsync(db);
        if (folder is null)
        {
            try
            {
                var company = ((await db.ScalarAsync<string>("""SELECT "companyName" FROM "SystemSettings" LIMIT 1""")) is { Length: > 0 } cn ? cn : "Company").Trim();
                var cleaned = TrimUnderscores().Replace(NonAlnum().Replace(company, "_"), "");
                var id = await drive.CreateFolderAsync($"DO_NOT_DELETE_FOR_{cleaned}_Backup");
                if (id is not null)
                {
                    folder = id;
                    try
                    {
                        var existing = await db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                        if (existing is not null)
                            await db.UpdateByIdAsync("SystemSettings", existing.Str("id"), new Dictionary<string, object?> { ["googleDriveFolderId"] = id });
                        else
                            await db.InsertAsync("SystemSettings", new Dictionary<string, object?> { ["googleDriveFolderId"] = id });
                    }
                    catch { }
                }
            }
            catch { }
        }
        return await drive.UploadAsync(path, name, folder);
    }

    /// <summary>cleanupOldBackups(retentionDays)</summary>
    public static async Task CleanupAsync(Db db, int retentionDays)
    {
        var drive = await DriveAsync(db);
        var folder = await FolderIdAsync(db);
        if (folder is null)
            return;
        var cutoff = DateTime.UtcNow.AddMilliseconds(-(double)retentionDays * 24 * 60 * 60 * 1000);
        try
        {
            var records = await db.QueryAsync("""SELECT id, "driveFileId" FROM "Backup" WHERE "createdAt" < @cutoff AND "driveFileId" IS NOT NULL""", new { cutoff });
            var removedRecords = new HashSet<string>();
            var removedFiles = new HashSet<string>();
            var deleted = 0;
            foreach (var r in records)
            {
                if (r.StrN("driveFileId") is not { } fileId)
                    continue;
                try
                {
                    await drive.DeleteAsync(fileId);
                    removedRecords.Add(r.Str("id"));
                    removedFiles.Add(fileId);
                    deleted++;
                }
                catch (Exception e) when (IsNotFound(e))
                {
                    removedRecords.Add(r.Str("id"));
                    removedFiles.Add(fileId);
                }
                catch { }
            }
            foreach (var f in await drive.ListAsync($"'{folder}' in parents and createdTime < '{Dates.Iso(cutoff)}' and trashed = false", "files(id, name)"))
            {
                var id = f.TryGetProperty("id", out var x) ? x.GetString() : null;
                if (id is null || removedFiles.Contains(id))
                    continue;
                try
                {
                    await drive.DeleteAsync(id);
                    removedFiles.Add(id);
                    deleted++;
                }
                catch (Exception e) when (IsNotFound(e))
                {
                    removedFiles.Add(id);
                }
                catch { }
            }
            if (removedRecords.Count > 0 || removedFiles.Count > 0)
                await db.ExecAsync("""DELETE FROM "Backup" WHERE id = ANY(@ids) OR "driveFileId" = ANY(@files)""",
                    new { ids = removedRecords.ToArray(), files = removedFiles.ToArray() });
            if (deleted > 0 || removedRecords.Count > 0)
            {
                var remaining = (await drive.ListAsync($"'{folder}' in parents and trashed = false and mimeType != 'application/vnd.google-apps.folder'", "files(id)")).Count;
                await Notifications.CreateAsync(db, "Backup Cleanup",
                    $"Deleted {deleted} old backup files from Google Drive and removed {removedRecords.Count} backup record(s) from the database. {remaining} backups remaining.",
                    "info", "/settings");
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Cleanup failed: " + e.Message);
        }
    }

    public sealed record RunResult(bool Success, JsonElement? Info, string? Error);

    /// <summary>runBackup(kind = "manual")</summary>
    public static async Task<RunResult> RunAsync(Db db, string kind = "manual")
    {
        string? path = null;
        var label = kind == "scheduled" ? "Scheduled" : "Manual";
        try
        {
            var dump = await DumpAsync(db);
            path = dump.Path;
            var info = await UploadAsync(db, dump.Path, dump.FileName);
            try
            {
                await db.InsertAsync("Backup", new Dictionary<string, object?>
                {
                    ["filename"] = dump.FileName, ["fileSize"] = new FileInfo(dump.Path).Length,
                    ["driveFileId"] = info.TryGetProperty("id", out var id) ? id.GetString() : null, ["status"] = "uploaded"
                });
            }
            catch { }
            await Notifications.CreateAsync(db, $"{label} Backup Success", $"Database backup {dump.FileName} uploaded successfully to Google Drive.", "success", "/settings");
            return new RunResult(true, info, null);
        }
        catch (Exception e)
        {
            await Notifications.CreateAsync(db, $"{label} Backup Failed", $"{label} backup failed: {e.Message}", "error", "/settings");
            return new RunResult(false, null, e.Message);
        }
        finally
        {
            if (path is not null)
                try { File.Delete(path); } catch { }
        }
    }

    [GeneratedRegex("[\\p{L}\\p{N}]+")] private static partial Regex WordPattern();
    [GeneratedRegex("file not found", RegexOptions.IgnoreCase)] private static partial Regex NotFound();
    [GeneratedRegex("[^A-Za-z0-9]+")] private static partial Regex NonAlnum();
    [GeneratedRegex("^_+|_+$")] private static partial Regex TrimUnderscores();
}

/// <summary>lib/backup-scheduler.ts — daily scheduled Google Drive backups.</summary>
public static partial class BackupScheduler
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static CancellationTokenSource? _loop;
    public static Func<Task<Db>>? OpenDb { get; set; }
    public static DateTime? LastRun { get; private set; }
    public static DateTime? NextRun { get; private set; }
    public static bool Initialized { get; private set; }
    public static string? TimeZone { get; private set; }
    public static bool IsScheduled => _loop is not null;
    private static int _running;

    private static string ResolveZone(string? preferred)
    {
        foreach (var candidate in new[] { preferred, Environment.GetEnvironmentVariable("TZ") })
        {
            var t = candidate?.Trim();
            if (string.IsNullOrEmpty(t))
                continue;
            if (Backups.IsValidTimeZone(t))
                return t;
            Console.Error.WriteLine($"Invalid scheduler timezone \"{t}\", falling back to the next available timezone");
        }
        return Dates.Zone.Id;
    }

    /// <summary>initBackupScheduler(): runs once.</summary>
    public static async Task InitializeAsync()
    {
        if (!Initialized)
            await ScheduleAsync();
    }

    private static async Task ScheduleAsync()
    {
        await Gate.WaitAsync();
        try
        {
            _loop?.Cancel();
            _loop = null;
            NextRun = null;
            if (OpenDb is null)
                return;
            await using var db = await OpenDb();
            var settings = await db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1""");
            if (settings is null)
            {
                Initialized = true;
                TimeZone = ResolveZone(null);
                return;
            }
            var time = settings.StrN("backupTime") is { Length: > 0 } t ? t : "02:00";
            var retention = settings.TryGetValue("backupRetentionDays", out var rd) && rd is not null ? Convert.ToInt32(rd) : 3;
            var zoneId = ResolveZone(settings.StrN("backupTimezone"));
            Initialized = true;
            TimeZone = zoneId;
            if (!settings.Bool("autoBackupEnabled"))
                return;
            var m = TimePattern().Match(time);
            if (!m.Success || int.Parse(m.Groups[1].Value) > 23 || int.Parse(m.Groups[2].Value) > 59)
            {
                Console.Error.WriteLine($"Invalid backup scheduler time \"{time}\"");
                return;
            }
            var (hour, minute) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
            var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
            var cts = new CancellationTokenSource();
            _loop = cts;
            NextRun = NextOccurrence(zone, hour, minute);
            _ = Task.Run(() => LoopAsync(zone, hour, minute, retention, cts.Token));
        }
        finally
        {
            Gate.Release();
        }
    }

    private static DateTime NextOccurrence(TimeZoneInfo zone, int hour, int minute)
    {
        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        var candidate = nowLocal.Date.AddHours(hour).AddMinutes(minute);
        if (candidate <= nowLocal)
            candidate = candidate.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(candidate, DateTimeKind.Unspecified), zone);
    }

    private static async Task LoopAsync(TimeZoneInfo zone, int hour, int minute, int retention, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var next = NextOccurrence(zone, hour, minute);
            NextRun = next;
            var delay = next - DateTime.UtcNow;
            try { await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, ct); }
            catch (OperationCanceledException) { return; }
            if (Interlocked.Exchange(ref _running, 1) == 1)
                continue; // noOverlap
            try
            {
                await using var db = await OpenDb!();
                if ((await Backups.RunAsync(db, "scheduled")).Success)
                {
                    LastRun = DateTime.UtcNow;
                    var settings = await db.FirstAsync("""SELECT id FROM "SystemSettings" LIMIT 1""");
                    if (settings is not null)
                        await db.UpdateByIdAsync("SystemSettings", settings.Str("id"), new Dictionary<string, object?> { ["lastSuccessfulScheduledBackupRunAt"] = LastRun });
                    else
                        await db.InsertAsync("SystemSettings", new Dictionary<string, object?> { ["lastSuccessfulScheduledBackupRunAt"] = LastRun });
                    await Backups.CleanupAsync(db, retention);
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Scheduled backup failed: " + e.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }
    }

    static BackupScheduler()
    {
        Reschedule = ScheduleAsync;
    }

    /// <summary>getBackupSchedulerStatus()</summary>
    public static async Task<Dictionary<string, object?>> StatusAsync(Db db)
    {
        var stored = await db.ScalarAsync<DateTime?>("""SELECT "lastSuccessfulScheduledBackupRunAt" FROM "SystemSettings" LIMIT 1""");
        var last = LastRun ?? (stored is { } s ? DateTime.SpecifyKind(s, DateTimeKind.Utc) : null);
        if (LastRun is null && last is not null)
            LastRun = last;
        return new Dictionary<string, object?>
        {
            ["lastRun"] = last, ["nextRun"] = NextRun, ["isScheduled"] = IsScheduled, ["timezone"] = TimeZone
        };
    }

    [GeneratedRegex("^(\\d{2}):(\\d{2})$")] private static partial Regex TimePattern();
}
