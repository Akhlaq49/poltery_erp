using Poultry.Infrastructure.Database;

namespace Poultry.Infrastructure.Erp;

/// <summary>lib/system-settings.ts and lib/notifications.ts</summary>
public static class SystemSettings
{
    public sealed record PublicSettings(string CompanyName, string? CompanyAddress, string? CompanyPhone, string? CompanyEmail);

    public static async Task<PublicSettings> PublicAsync(Db db)
    {
        try
        {
            var s = await db.FirstAsync("""SELECT * FROM "SystemSettings" LIMIT 1""");
            if (s is null)
                return new PublicSettings("Poultry ERP", null, null, null);
            return new PublicSettings(
                s.StrN("companyName") is { Length: > 0 } name ? name : "Poultry ERP",
                s.StrN("companyAddress"), s.StrN("companyPhone"), s.StrN("companyEmail"));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Failed to fetch system settings: " + e.Message);
            return new PublicSettings("Poultry ERP", null, null, null);
        }
    }
}

public static class Notifications
{
    /// <summary>createNotification({ title, message, type = "info", link })</summary>
    public static async Task<Row?> CreateAsync(Db db, string title, string message, string type = "info", string? link = null)
    {
        try
        {
            return await db.InsertAsync("Notification", new Dictionary<string, object?>
            {
                ["title"] = title,
                ["message"] = message,
                ["type"] = type,
                ["link"] = link
            });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Failed to create notification: " + e.Message);
            return null;
        }
    }
}
