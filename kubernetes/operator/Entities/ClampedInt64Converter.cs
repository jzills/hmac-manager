using System.Text.Json;
using System.Text.Json.Serialization;

namespace HmacManager.Operator.Entities;

/// <summary>
/// Reads a number beyond 64 bits as the nearest one that fits, for validation to refuse.
/// </summary>
/// <remarks>
/// Nothing but the CRD limits the size of a number, and one installed by an earlier chart sets no
/// maximum. Failing to read a policy fails the whole list, and with it every other policy.
/// </remarks>
internal sealed class ClampedInt64Converter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TryGetInt64(out var value))
        {
            return value;
        }

        var number = reader.GetDouble();
        return number >= long.MaxValue ? long.MaxValue
            : number <= long.MinValue ? long.MinValue
            : (long)number;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
