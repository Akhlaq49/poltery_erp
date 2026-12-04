using System.Globalization;
using System.Text.Json;
using Poultry.Domain;

namespace Poultry.Api.Http;

/// <summary>A parsed JSON request body with JavaScript value semantics (object, List, string, double, bool, null).</summary>
public sealed class JsObject : Dictionary<string, object?>
{
    public JsObject() : base(StringComparer.Ordinal) { }

    /// <summary>obj.key (null when missing).</summary>
    public object? Get(string key) => TryGetValue(key, out var v) ? v : null;
    public bool Has(string key) => ContainsKey(key);

    /// <summary>typeof obj.key === "string" ? value : null</summary>
    public string? Str(string key) => Get(key) as string;

    /// <summary>String(obj.key ?? "") used in many trims.</summary>
    public string Text(string key) => JsValue.ToStr(Get(key));

    public double Num(string key) => Js.Number(Get(key));
    public bool Truthy(string key) => JsValue.Truthy(Get(key));
    public JsObject? Obj(string key) => Get(key) as JsObject;
    public List<object?>? Arr(string key) => Get(key) as List<object?>;
}

public static class JsValue
{
    public static async Task<object?> ReadJsonAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        var text = await reader.ReadToEndAsync();
        using var doc = JsonDocument.Parse(text); // throws like request.json() on invalid input
        return Convert(doc.RootElement);
    }

    /// <summary>await request.json() expecting an object; non-object bodies become an empty object for destructuring.</summary>
    public static async Task<JsObject> ReadObjectAsync(HttpRequest request)
    {
        var value = await ReadJsonAsync(request);
        return value as JsObject ?? (value is null ? throw new JsTypeError("Cannot destructure null") : new JsObject());
    }

    public static object? Convert(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ConvertObject(element),
        JsonValueKind.Array => element.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static JsObject ConvertObject(JsonElement element)
    {
        var obj = new JsObject();
        foreach (var p in element.EnumerateObject())
            obj[p.Name] = Convert(p.Value);
        return obj;
    }

    public static bool Truthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        double d => d != 0 && !double.IsNaN(d),
        decimal m => m != 0,
        int i => i != 0,
        long l => l != 0,
        _ => true
    };

    /// <summary>JS String(value).</summary>
    public static string ToStr(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        double d => Js.Str(d),
        decimal m => JsonConventions.DecimalString(m),
        List<object?> list => string.Join(",", list.Select(x => x is null ? "" : ToStr(x))),
        JsObject => "[object Object]",
        _ => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };

    /// <summary>`value?.toString().trim()` style helpers.</summary>
    public static string? TrimmedOrNull(object? value) => value is string s ? (s.Trim() is { Length: > 0 } t ? t : null) : null;
}

/// <summary>Mirrors a JavaScript TypeError thrown by property access on null/undefined.</summary>
public sealed class JsTypeError(string message) : Exception(message);
