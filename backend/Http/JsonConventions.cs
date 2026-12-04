using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poultry.Infrastructure.Database;

namespace Poultry.Api.Http;

/// <summary>
/// JSON output identical to the original Next.js handlers:
/// Prisma Decimal -> string ("1500", "12.5"), Date -> ISO with milliseconds and Z, JS numbers (NaN/Infinity -> null, -0 -> 0).
/// </summary>
public static class JsonConventions
{
    public static void Apply(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DictionaryKeyPolicy = null;
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
        options.Converters.Add(new DecimalConverter());
        options.Converters.Add(new DateTimeConverter());
        options.Converters.Add(new DoubleConverter());
        options.Converters.Add(new RawJsonConverter());
        options.Converters.Add(new JsNumberConverter());
    }

    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Apply(options);
        return options;
    }

    /// <summary>Prisma Decimal#toJSON (decimal.js toString: no trailing zeros).</summary>
    public static string DecimalString(decimal value) =>
        value == 0 ? "0" : value.ToString("0.############################", CultureInfo.InvariantCulture);

    private sealed class DecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String
                ? decimal.Parse(reader.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
                : reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteStringValue(DecimalString(value));
    }

    private sealed class DateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTime.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Poultry.Domain.Dates.Iso(value));
    }

    private sealed class DoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                writer.WriteNullValue();
            else if (value == 0)
                writer.WriteNumberValue(0);
            else if (value == Math.Floor(value) && Math.Abs(value) < 1e21)
                writer.WriteRawValue(((decimal)value).ToString(CultureInfo.InvariantCulture));
            else
                writer.WriteRawValue(JsNumber(value));
        }
    }

    /// <summary>JS Number#toString for non-integers (shortest round-trip, JS exponent style).</summary>
    public static string JsNumber(double value)
    {
        var r = value.ToString("R", CultureInfo.InvariantCulture);
        if (!r.Contains('E'))
            return r;
        var abs = Math.Abs(value);
        if (abs >= 1e-7 && abs < 1e21)
            return ((decimal)value).ToString(CultureInfo.InvariantCulture);
        var parts = r.Split('E');
        var exponent = int.Parse(parts[1], CultureInfo.InvariantCulture);
        return parts[0] + "e" + (exponent >= 0 ? "+" : "-") + Math.Abs(exponent);
    }

    private sealed class RawJsonConverter : JsonConverter<RawJson>
    {
        public override RawJson Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            return new RawJson(doc.RootElement.GetRawText());
        }

        public override void Write(Utf8JsonWriter writer, RawJson value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.Json);
    }

    private sealed class JsNumberConverter : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetInt64();
        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }
}
