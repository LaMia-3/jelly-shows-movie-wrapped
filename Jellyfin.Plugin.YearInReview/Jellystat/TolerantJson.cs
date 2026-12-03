using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.YearInReview.Jellystat;

/// <summary>
/// JSON settings for Jellystat payloads, tolerant of the scalars Node and node-postgres put on the wire.
/// </summary>
/// <remarks>
/// Jellystat reads Postgres through knex, and that stack does not keep column types honest on the way
/// out: a <c>bigint</c> arrives as a JSON string because JavaScript cannot hold one, the paging fields
/// are echoed back from the query string and so arrive as the strings HTTP gave them, and a column added
/// as <c>text</c> can hold anything the reporting plugin sent. A strict POCO against that either throws
/// away a user's whole year or silently zeroes their watch time, which is worse. Every scalar here is
/// read as "best effort, absent when it makes no sense"; nothing in this plugin needs a Jellystat value
/// precisely enough to prefer an exception over a null.
/// </remarks>
public static class TolerantJson
{
    /// <summary>Gets the options used to read Jellystat responses and to write its request bodies.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters =
        {
            new TolerantStringConverter(),
            new TolerantInt32Converter(),
            new TolerantDoubleConverter(),
            new TolerantBooleanConverter()
        }
    };

    /// <summary>
    /// Consumes a value the converter has decided not to use. A converter must leave the reader on the
    /// last token it read, so a structure has to be stepped over rather than glanced at; forgetting that
    /// makes the serializer fail the whole row with "read too much or not enough".
    /// </summary>
    /// <param name="reader">Reader positioned on the value being abandoned.</param>
    internal static void StepOver(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            reader.Skip();
        }
    }
}

/// <summary>
/// Reads a string out of any JSON scalar. A Guid stored in a <c>text</c> column arrives as a string; a
/// count in one arrives as digits; a structure means this field carries nothing usable.
/// </summary>
public sealed class TolerantStringConverter : JsonConverter<string?>
{
    /// <inheritdoc />
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var whole)
                    ? whole.ToString(CultureInfo.InvariantCulture)
                    : reader.TryGetDouble(out var number)
                        ? number.ToString(CultureInfo.InvariantCulture)
                        : null; // a number too large to hold is not a value worth keeping
            case JsonTokenType.True:
                return bool.TrueString;
            case JsonTokenType.False:
                return bool.FalseString;
            case JsonTokenType.Null:
                return null;
            default:
                // An object or array where a scalar belongs: this value is unusable, the row is not.
                TolerantJson.StepOver(ref reader);
                return null;
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}

/// <summary>
/// Reads an integer out of a number, a numeric string, or a fractional string truncated to whole units.
/// Absent or meaningless input becomes zero rather than an exception, because the fields using it are
/// paging hints that only ever answer "how many, approximately".
/// </summary>
public sealed class TolerantInt32Converter : JsonConverter<int>
{
    /// <inheritdoc />
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number when reader.TryGetInt32(out var whole):
                return whole;
            case JsonTokenType.Number when reader.TryGetInt64(out var wide):
                return wide is >= int.MinValue and <= int.MaxValue ? (int)wide : default;
            case JsonTokenType.Number when reader.TryGetDouble(out var number):
                return ToInt32(number);
            case JsonTokenType.Number:
                return default;
            case JsonTokenType.String:
                return Parse(reader.GetString());
            default:
                TolerantJson.StepOver(ref reader);
                return default;
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        => writer.WriteNumberValue(value);

    private static int Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return default;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        // "500.0" is what a driver that lost the column type hands over.
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? ToInt32(number)
            : default;
    }

    private static int ToInt32(double number)
        => number is >= int.MinValue and <= int.MaxValue ? (int)number : default;
}

/// <summary>
/// Reads seconds out of a number or a numeric string, including the fractional form an exact-numeric
/// column produces. Anything else is "no duration recorded", which the aggregator already treats as a
/// row that watched nothing.
/// </summary>
public sealed class TolerantDoubleConverter : JsonConverter<double?>
{
    /// <inheritdoc />
    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number when reader.TryGetDouble(out var number):
                return number;
            case JsonTokenType.Number:
                return null;
            case JsonTokenType.String:
                var raw = reader.GetString();
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;
            default:
                TolerantJson.StepOver(ref reader);
                return null;
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

/// <summary>
/// Reads a boolean out of <c>true</c>/<c>false</c>, the <c>t</c>/<c>f</c> and <c>1</c>/<c>0</c> forms a
/// dump can carry, or their string spellings. Unknown arrives as null, which means "not a pause row"
/// downstream and is the reading that loses nothing.
/// </summary>
public sealed class TolerantBooleanConverter : JsonConverter<bool?>
{
    /// <inheritdoc />
    public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Number when reader.TryGetInt32(out var flag):
                return flag != 0;
            case JsonTokenType.Number:
                return null;
            case JsonTokenType.String:
                return Parse(reader.GetString());
            default:
                TolerantJson.StepOver(ref reader);
                return null;
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteBooleanValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static bool? Parse(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (bool.TryParse(text, out var spelled))
        {
            return spelled;
        }

        return text.ToLowerInvariant() switch
        {
            "t" or "y" or "yes" or "1" => true,
            "f" or "n" or "no" or "0" => false,
            _ => null
        };
    }
}
