using Poultry.Infrastructure.Database;

namespace Poultry.Api.Http;

/// <summary>Helpers for passing request values into Prisma-style data objects.</summary>
public static class Prisma
{
    /// <summary>body.key as a Prisma data value: missing -> undefined (column untouched), arrays -> text[].</summary>
    public static object? Val(JsObject body, string key) => body.Has(key) ? Value(body.Get(key)) : Undefined.Value;

    public static object? Value(object? value) => value switch
    {
        List<object?> list => list.Select(x => x as string ?? JsValue.ToStr(x)).ToArray(),
        _ => value
    };

    /// <summary>`x ? new Prisma.Decimal(x) : null`</summary>
    public static object? DecimalOrNull(object? value) => JsValue.Truthy(value) ? ToDecimal(value) : null;

    /// <summary>new Prisma.Decimal(value) (throws DecimalError on invalid input).</summary>
    public static decimal ToDecimal(object? value) => value switch
    {
        double d when Poultry.Domain.Js.IsFinite(d) => Poultry.Domain.Js.Dec(d),
        string s when decimal.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) => m,
        decimal m => m,
        _ => throw new Exception("[DecimalError] Invalid argument: " + JsValue.ToStr(value))
    };

    /// <summary>`x || null`</summary>
    public static object? OrNull(object? value) => JsValue.Truthy(value) ? Value(value) : null;
}
