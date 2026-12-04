namespace Poultry.Domain;

/// <summary>Port of lib/business-mode.ts (server side).</summary>
public static class BusinessModes
{
    public sealed record ModeOption(string Value, string Label, string ShortLabel);

    // NEXT_PUBLIC_* values inlined in the original build.
    private const string AllModesSetting = "B2B:Brokerage,B2C:Urban/City,OFFAL:Offal";
    private const string ActiveModesSetting = "B2B,B2C,OFFAL";
    private const string DefaultModeSetting = "B2B";

    public static IReadOnlyList<ModeOption> AllOptions { get; }
    public static IReadOnlyList<ModeOption> ActiveOptions { get; }
    public static string DefaultMode { get; }
    private static readonly HashSet<string> ActiveModeSet;

    static BusinessModes()
    {
        var all = (Environment.GetEnvironmentVariable("NEXT_PUBLIC_ALL_BUSINESS_MODES") is { Length: > 0 } a ? a : AllModesSetting)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry =>
            {
                var parts = entry.Split(':');
                var value = Canonical(parts[0]);
                return CreateOption(value, parts.Length > 1 ? parts[1] : null, parts.Length > 2 ? parts[2] : null);
            })
            .Where(o => o.Value.Length > 0)
            .GroupBy(o => o.Value).Select(g => g.First())
            .ToList();
        if (all.Count == 0)
            all = [new("B2B", "Brokerage", "B2B"), new("B2C", "Urban/City", "B2C"), new("OFFAL", "Offal", "OFFAL")];
        AllOptions = all;

        var activeValues = (Environment.GetEnvironmentVariable("NEXT_PUBLIC_ACTIVE_BUSINESS_MODES") is { Length: > 0 } b ? b : ActiveModesSetting)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Canonical)
            .Where(v => v.Length > 0)
            .Distinct()
            .ToList();
        var active = activeValues.Select(v => all.FirstOrDefault(o => o.Value == v) ?? CreateOption(v, null, null)).ToList();
        if (active.Count == 0)
            active = all.ToList();
        ActiveOptions = active;
        ActiveModeSet = active.Select(o => o.Value).ToHashSet();

        var defaultValue = Canonical(Environment.GetEnvironmentVariable("NEXT_PUBLIC_DEFAULT_BUSINESS_MODE") is { Length: > 0 } c ? c : DefaultModeSetting);
        DefaultMode = ActiveModeSet.Contains(defaultValue) ? defaultValue : active[0].Value;
    }

    private static string Canonical(string value) =>
        System.Text.RegularExpressions.Regex.Replace(value.Trim(), @"[\s-]+", "_").ToUpperInvariant();

    private static string Humanize(string value) =>
        string.Join(' ', value.ToLowerInvariant().Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static ModeOption CreateOption(string value, string? label, string? shortLabel) =>
        new(value,
            string.IsNullOrWhiteSpace(label) ? Humanize(value) : label.Trim(),
            string.IsNullOrWhiteSpace(shortLabel) ? value : shortLabel.Trim());

    public static IReadOnlyList<string> ActiveValues => ActiveOptions.Select(o => o.Value).ToList();

    /// <summary>parseBusinessMode: null when not an active mode.</summary>
    public static string? Parse(string? value)
    {
        if (value is null)
            return null;
        var canonical = Canonical(value);
        return canonical.Length > 0 && ActiveModeSet.Contains(canonical) ? canonical : null;
    }

    public static bool IsActive(string? value) => Parse(value) is not null;

    /// <summary>resolveBusinessMode(value, fallback = default).</summary>
    public static string Resolve(string? value, string? fallback = null) =>
        Parse(value) ?? Parse(fallback ?? DefaultMode) ?? DefaultMode;

    public static string Label(string mode) =>
        (AllOptions.FirstOrDefault(o => o.Value == mode) ?? CreateOption(mode, null, null)).Label;

    public static string DisplayLabel(string mode)
    {
        var option = AllOptions.FirstOrDefault(o => o.Value == mode) ?? CreateOption(mode, null, null);
        return option.Label == option.ShortLabel ? option.Label : $"{option.Label} ({option.ShortLabel})";
    }

    /// <summary>Kept for existing callers: validates against the active modes.</summary>
    public static bool TryNormalize(string value, out string normalized)
    {
        var parsed = Parse(value);
        normalized = parsed ?? value.Trim().ToUpperInvariant();
        return parsed is not null;
    }
}
