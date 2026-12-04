using System.Globalization;
using System.Text.RegularExpressions;

namespace Poultry.Domain;

/// <summary>lib/permissions.ts</summary>
public static class Resources
{
    public const string Dashboard = "dashboard";
    public const string B2CPurchase = "b2c_purchase";
    public const string B2CSale = "b2c_sale";
    public const string Expenses = "expenses";
    public const string Vendors = "vendors";
    public const string Customers = "customers";
    public const string Vehicles = "vehicles";
    public const string Employees = "employees";
    public const string Ledger = "ledger";
    public const string CashBankLedger = "cash_bank_ledger";
    public const string TrialBalance = "trial_balance";
    public const string Profit = "profit";
    public const string ChartOfAccounts = "chart_of_accounts";
    public const string ActivityLog = "activity_log";
    public const string Settings = "settings";
    public const string SettingsUsers = "settings_users";
    public const string SettingsCompany = "settings_company";
    public const string SettingsSystem = "settings_system";
    public const string SettingsBanks = "settings_banks";

    public static readonly string[] All =
    [
        Dashboard, B2CPurchase, B2CSale, Expenses, Vendors, Customers, Vehicles, Employees, Ledger,
        CashBankLedger, TrialBalance, Profit, ChartOfAccounts, ActivityLog, Settings, SettingsUsers,
        SettingsCompany, SettingsSystem, SettingsBanks
    ];
}

public sealed class PermissionSet
{
    public bool CanView { get; set; }
    public bool CanCreate { get; set; }
    public bool CanEdit { get; set; }
    public bool CanDelete { get; set; }
    public bool CanExport { get; set; }

    public bool Get(string action) => action switch
    {
        "canView" => CanView,
        "canCreate" => CanCreate,
        "canEdit" => CanEdit,
        "canDelete" => CanDelete,
        "canExport" => CanExport,
        _ => false
    };
}

/// <summary>The object returned by validateSession() in lib/auth.ts (field order preserved for JSON).</summary>
public sealed class SessionUser
{
    public string Id { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public bool IsFirstAdmin { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public bool IsImpersonating { get; set; }
    public string? ImpersonatedBy { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalAdminName { get; set; }
    public Dictionary<string, PermissionSet> Permissions { get; set; } = new();
}

/// <summary>lib/permission-utils.ts, lib/settings-sections.ts, lib/default-route.ts</summary>
public static class Access
{
    public static bool Has(SessionUser? user, string resource, string action) =>
        user?.Role == "ADMIN"
        || (user?.Permissions.TryGetValue(resource, out var p) == true && p.Get(action))
        || (resource.StartsWith("settings_", StringComparison.Ordinal)
            && user?.Permissions.TryGetValue(Resources.Settings, out var s) == true && s.Get(action));

    public static readonly string[] SettingsSections = ["users", "company", "system", "banks"];

    public static string SettingsResource(string section) => section switch
    {
        "users" => Resources.SettingsUsers,
        "company" => Resources.SettingsCompany,
        "system" => Resources.SettingsSystem,
        "banks" => Resources.SettingsBanks,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public static bool IsSettingsSection(string? value) => value is not null && SettingsSections.Contains(value);

    public static List<string> AccessibleSettingsSections(SessionUser user) =>
        SettingsSections.Where(s => Has(user, SettingsResource(s), "canView")).ToList();

    public static bool CanAccessSettings(SessionUser user) => AccessibleSettingsSections(user).Count > 0;

    private static readonly (string Path, string Resource)[] DefaultRoutes =
    [
        ("/dashboard", Resources.Dashboard), ("/purchases", Resources.B2CPurchase), ("/sales", Resources.B2CSale),
        ("/expenses", Resources.Expenses), ("/vendors", Resources.Vendors), ("/customers", Resources.Customers),
        ("/vehicles", Resources.Vehicles), ("/employees", Resources.Employees), ("/ledger", Resources.Ledger),
        ("/cash-bank-ledger", Resources.CashBankLedger), ("/trial-balance", Resources.TrialBalance),
        ("/profit", Resources.Profit), ("/settings", Resources.Settings)
    ];

    public static string DefaultRoute(SessionUser user)
    {
        if (user.Role == "ADMIN")
            return "/dashboard";
        foreach (var (path, resource) in DefaultRoutes)
        {
            if (path == "/settings")
            {
                if (CanAccessSettings(user))
                    return path;
                continue;
            }
            if (Has(user, resource, "canView"))
                return path;
        }
        return "/no-access";
    }
}

/// <summary>lib/sanitize.ts, lib/strings.ts, lib/string-case.ts</summary>
public static partial class Text
{
    public static string SanitizeString(string? value) =>
        string.IsNullOrEmpty(value)
            ? ""
            : OnHandler().Replace(JsProtocol().Replace(value.Replace("<", "").Replace(">", ""), ""), "").Trim();

    public static string SanitizeEmail(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        var lower = value.ToLowerInvariant().Trim();
        return EmailPattern().IsMatch(lower) ? lower : "";
    }

    /// <summary>Upper snake case used for expense types: "fuel cost" -> "FUEL_COST".</summary>
    public static string ToUpperSnake(string value) => Whitespace().Replace(value.Trim().ToUpperInvariant(), "_");

    /// <summary>"FUEL_COST" -> "Fuel Cost".</summary>
    public static string FromUpperSnake(string value) =>
        string.Join(' ', value.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));

    [GeneratedRegex("on\\w+=", RegexOptions.IgnoreCase)] private static partial Regex OnHandler();
    [GeneratedRegex("javascript:", RegexOptions.IgnoreCase)] private static partial Regex JsProtocol();
    [GeneratedRegex("^[^\\s@]+@[^\\s@]+\\.[^\\s@]+$")] private static partial Regex EmailPattern();
    [GeneratedRegex("\\s+")] private static partial Regex Whitespace();
}

/// <summary>JavaScript number semantics used by the original code.</summary>
public static class Js
{
    /// <summary>Math.round((value + Number.EPSILON) * 100) / 100</summary>
    public static double Round2(double value) => Math.Floor((value + Epsilon) * 100 + 0.5) / 100;

    /// <summary>Number.EPSILON</summary>
    public const double Epsilon = 2.220446049250313e-16;

    /// <summary>Math.round((value + Number.EPSILON) * 1000) / 1000</summary>
    public static double Round3(double value) => Math.Floor((value + Epsilon) * 1000 + 0.5) / 1000;

    /// <summary>JS Math.round (half up towards +infinity).</summary>
    public static double MathRound(double value) => Math.Floor(value + 0.5);

    /// <summary>JS Number#toFixed for the magnitudes used by the app.</summary>
    public static string ToFixed(double value, int digits) =>
        value.ToString("F" + digits, CultureInfo.InvariantCulture); // .NET formats the exact binary value, as JS does

    /// <summary>Converts a JS number to the Decimal Prisma would store (via its shortest string form).</summary>
    public static decimal Dec(double value) =>
        decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>JS String(number).</summary>
    public static string Str(double value) =>
        double.IsNaN(value) ? "NaN" : value == Math.Floor(value) && Math.Abs(value) < 1e21
            ? ((decimal)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>JS Number(x) for request values (string/number/bool/null).</summary>
    public static double Number(object? value) => value switch
    {
        null => 0,
        double d => d,
        decimal m => (double)m,
        int i => i,
        long l => l,
        bool b => b ? 1 : 0,
        string s => ParseNumberString(s),
        _ => double.NaN
    };

    public static double ParseNumberString(string s)
    {
        var t = s.Trim();
        if (t.Length == 0)
            return 0;
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : double.NaN;
        if (t is "Infinity" or "+Infinity")
            return double.PositiveInfinity;
        if (t == "-Infinity")
            return double.NegativeInfinity;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !t.Contains(',') ? d : double.NaN;
    }

    /// <summary>JS parseFloat.</summary>
    public static double ParseFloat(string? s)
    {
        if (s is null)
            return double.NaN;
        var m = Regex.Match(s.TrimStart(), @"^[+-]?(Infinity|\d+\.?\d*(e[+-]?\d+)?|\.\d+(e[+-]?\d+)?)", RegexOptions.IgnoreCase);
        if (!m.Success)
            return double.NaN;
        return m.Value.EndsWith("Infinity", StringComparison.Ordinal)
            ? (m.Value.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity)
            : double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>JS parseInt(s, 10).</summary>
    public static double ParseInt(string? s)
    {
        if (s is null)
            return double.NaN;
        var m = Regex.Match(s.TrimStart(), @"^[+-]?\d+");
        return m.Success ? double.Parse(m.Value, CultureInfo.InvariantCulture) : double.NaN;
    }

    /// <summary>Number(x) || fallback</summary>
    public static double NumberOr(object? value, double fallback)
    {
        var n = Number(value);
        return double.IsNaN(n) || n == 0 ? fallback : n;
    }

    public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}

/// <summary>lib/date-utils.ts, lib/date-range.ts, lib/date-format.ts with the server timezone (TZ=Asia/Karachi).</summary>
public static partial class Dates
{
    public static TimeZoneInfo Zone { get; } = ResolveZone();

    private static TimeZoneInfo ResolveZone()
    {
        var tz = Environment.GetEnvironmentVariable("TZ");
        foreach (var id in new[] { tz, "Asia/Karachi" })
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); } catch { }
        }
        return TimeZoneInfo.Utc;
    }

    public static DateTime UtcNow => DateTime.SpecifyKind(TruncateMs(DateTime.UtcNow), DateTimeKind.Utc);

    public static DateTime TruncateMs(DateTime value) => new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, value.Kind);

    public static DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>new Date().getFullYear() on the server.</summary>
    public static int CurrentYear => ToLocal(DateTime.UtcNow).Year;

    public static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0, int second = 0, int ms = 0) =>
        new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(month - 1).AddDays(day - 1)
            .AddHours(hour).AddMinutes(minute).AddSeconds(second).AddMilliseconds(ms);

    /// <summary>parseLocalDate: noon UTC of the calendar date.</summary>
    public static DateTime ParseLocalDate(object? input)
    {
        switch (input)
        {
            case null:
            case string { Length: 0 }:
                return UtcNow;
            case DateTime date:
            {
                var local = ToLocal(date);
                return Utc(local.Year, local.Month, local.Day, 12);
            }
        }
        var text = Convert.ToString(input, CultureInfo.InvariantCulture) ?? "";
        var match = IsoDatePrefix().Match(text);
        if (match.Success)
            return Utc(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), 12);
        var parsed = ParseJsDate(text);
        if (parsed is null)
            return UtcNow;
        var l = ToLocal(parsed.Value);
        return Utc(l.Year, l.Month, l.Day, 12);
    }

    public static DateTime? ParseLocalDateOrNull(object? input) =>
        input is null || input is string { Length: 0 } ? null : ParseLocalDate(input);

    /// <summary>Approximation of new Date(string): ISO forms (UTC when zoned or date-only; local otherwise).</summary>
    public static DateTime? ParseJsDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim();
        if (DateOnlyPattern().IsMatch(t))
        {
            var parts = t.Split('-');
            return Utc(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
        }
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            if (!HasZone().IsMatch(t))
            {
                var unspecified = DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Unspecified);
                return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(unspecified, Zone), DateTimeKind.Utc);
            }
            return DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
        }
        return null;
    }

    public sealed record DateFilter(DateTime? Gte, DateTime? Lte);

    /// <summary>buildDateRangeFilter(date, fromDate, toDate) from lib/date-range.ts</summary>
    public static DateFilter? RangeFilter(string? date, string? fromDate, string? toDate)
    {
        var single = ParseYmd(date);
        var from = ParseYmd(fromDate);
        var to = ParseYmd(toDate);
        if (single is { } s)
            return new DateFilter(StartOfDay(s), EndOfDay(s));
        if (from is not null || to is not null)
            return new DateFilter(from is { } f ? StartOfDay(f) : null, to is { } e ? EndOfDay(e) : null);
        return null;
    }

    private static (int Y, int M, int D)? ParseYmd(string? value)
    {
        if (value is null)
            return null;
        var t = value.Trim();
        var m = YmdPattern().Match(t);
        if (!m.Success)
            return null;
        int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
        var check = Utc(y, mo, d, 12);
        return check.Year == y && check.Month == mo && check.Day == d ? (y, mo, d) : null;
    }

    private static DateTime StartOfDay((int Y, int M, int D) d) => Utc(d.Y, d.M, d.D, -5);
    private static DateTime EndOfDay((int Y, int M, int D) d) => Utc(d.Y, d.M, d.D, 18, 59, 59, 999);

    /// <summary>Strict date validation used by lib/inventory.ts and expense-service (parseRequiredDate).</summary>
    public static DateTime ParseRequiredDate(object? value, string label, Func<string, Exception> error, bool allowFreeForm = false)
    {
        if (value is DateTime dt)
            return ParseLocalDate(dt);
        if (value is not string s)
            throw error(label + " is required");
        var t = s.Trim();
        if (t.Length == 0)
            throw error(label + " is required");
        var m = YmdPrefixStrict().Match(t);
        if (!m.Success)
        {
            if (!allowFreeForm)
                throw error(label + " is invalid");
            var parsed = ParseJsDate(t) ?? throw error(label + " is invalid");
            return ParseLocalDate(parsed);
        }
        int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
        if (mo is < 1 or > 12 || d < 1 || d > 31)
            throw error(label + " is invalid");
        var result = Utc(y, mo, d, 12);
        if (result.Year != y || result.Month != mo || result.Day != d)
            throw error(label + " is invalid");
        return result;
    }

    /// <summary>formatDateInput from lib/date-format.ts (server local parts).</summary>
    public static string? FormatYmd(DateTime? value)
    {
        if (value is null)
            return null;
        var l = ToLocal(value.Value);
        return $"{l.Year:D4}-{l.Month:D2}-{l.Day:D2}";
    }

    /// <summary>getCurrentMonthRange()</summary>
    public static (string FromDate, string ToDate) CurrentMonthRange()
    {
        var now = ToLocal(DateTime.UtcNow);
        return ($"{now.Year:D4}-{now.Month:D2}-01", $"{now.Year:D4}-{now.Month:D2}-{now.Day:D2}");
    }

    public static string Iso(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    [GeneratedRegex("^(\\d{4})-(\\d{2})-(\\d{2})")] private static partial Regex IsoDatePrefix();
    [GeneratedRegex("^(\\d{4})-(\\d{2})-(\\d{2})$")] private static partial Regex YmdPattern();
    [GeneratedRegex("^(\\d{4})-(\\d{2})-(\\d{2})(?:$|T)")] private static partial Regex YmdPrefixStrict();
    [GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}$")] private static partial Regex DateOnlyPattern();
    [GeneratedRegex("(Z|[+-]\\d{2}:?\\d{2})$", RegexOptions.IgnoreCase)] private static partial Regex HasZone();
}

/// <summary>lib/entity-labels.ts</summary>
public static partial class EntityLabels
{
    private static readonly Dictionary<string, (string Singular, string Plural)> Labels = new()
    {
        ["vendor"] = ("Vendor", "Vendors"), ["customer"] = ("Customer", "Customers"),
        ["employee"] = ("Employee", "Employees"), ["vehicle"] = ("Vehicle", "Vehicles"),
        ["expense"] = ("Expense", "Expenses"), ["b2cpurchase"] = ("Purchase", "Purchases"),
        ["b2csale"] = ("Sale", "Sales"), ["invoice"] = ("Invoice", "Invoices"),
        ["vendorbill"] = ("Vendor Bill", "Vendor Bills"), ["fixedasset"] = ("Fixed Asset", "Fixed Assets"),
        ["payment"] = ("Payment", "Payments"), ["journal"] = ("Journal", "Journals"),
        ["cashbanktransfer"] = ("Cash/Bank Transfer", "Cash/Bank Transfers"),
        ["modetransfer"] = ("Mode Transfer", "Mode Transfers"),
        ["ownerwithdrawal"] = ("Owner Withdrawal", "Owner Withdrawals"), ["user"] = ("User", "Users"),
        ["chartofaccounts"] = ("Chart of Accounts", "Chart of Accounts")
    };

    private static readonly Dictionary<string, string> Canonical = new()
    {
        ["vendor"] = "Vendor", ["customer"] = "Customer", ["employee"] = "Employee", ["vehicle"] = "Vehicle",
        ["expense"] = "Expense", ["b2cpurchase"] = "B2CPurchase", ["b2csale"] = "B2CSale", ["invoice"] = "Invoice",
        ["vendorbill"] = "VendorBill", ["fixedasset"] = "FixedAsset", ["payment"] = "Payment", ["journal"] = "Journal",
        ["cashbanktransfer"] = "CashBankTransfer", ["modetransfer"] = "ModeTransfer",
        ["ownerwithdrawal"] = "OwnerWithdrawal", ["user"] = "User", ["chartofaccounts"] = "ChartOfAccounts"
    };

    private static string Key(string value) => NonAlnum().Replace(value, "").ToLowerInvariant();

    public static string Label(string entity, bool plural = false)
    {
        if (Labels.TryGetValue(Key(entity), out var l))
            return plural ? l.Plural : l.Singular;
        var words = CamelBoundary().Replace(entity, "$1 $2");
        words = Separators().Replace(words, " ").Trim();
        var result = string.Join(' ', words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
        if (!plural)
            return result;
        return result.EndsWith('s') ? result : result + "s";
    }

    public static string CanonicalName(string entity) => Canonical.TryGetValue(Key(entity), out var c) ? c : entity;

    [GeneratedRegex("[^a-z0-9]", RegexOptions.IgnoreCase)] private static partial Regex NonAlnum();
    [GeneratedRegex("([a-z0-9])([A-Z])")] private static partial Regex CamelBoundary();
    [GeneratedRegex("[_-]+")] private static partial Regex Separators();
}
