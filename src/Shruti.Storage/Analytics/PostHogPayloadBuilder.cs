using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Shruti.Storage.Analytics;

public sealed record AnalyticsPingMetadata(
    string AppVersion,
    string Channel,
    string Os,
    string? ModelId = null,
    string? Backend = null);

public static class PostHogPayloadBuilder
{
    public const string AppName = "shruti";
    public const string ActiveEventName = "app_active";

    /// <summary>
    /// Generates a cryptographically random RFC 4122 UUIDv4 for a single request.
    /// </summary>
    public static string CreateRandomDistinctId()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);

        return string.Create(36, bytes.ToArray(), static (span, b) =>
        {
            WriteHex(span, 0, b, 0, 4);
            span[8] = '-';
            WriteHex(span, 9, b, 4, 2);
            span[13] = '-';
            WriteHex(span, 14, b, 6, 2);
            span[18] = '-';
            WriteHex(span, 19, b, 8, 2);
            span[23] = '-';
            WriteHex(span, 24, b, 10, 6);
        });
    }

    public static JsonObject BuildPayload(
        string token,
        string distinctId,
        AnalyticsPingPlan plan,
        AnalyticsPingMetadata metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(distinctId);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(metadata);

        var properties = new JsonObject
        {
            ["app"] = AppName,
            ["app_version"] = metadata.AppVersion,
            ["channel"] = metadata.Channel,
            ["os"] = metadata.Os,
            ["daily"] = plan.Daily,
            ["weekly"] = plan.Weekly,
            ["monthly"] = plan.Monthly,
            ["first_seen"] = plan.FirstSeen
        };

        if (plan.DaysSinceLastActive is int days)
        {
            properties["days_since_last_active"] = days;
        }

        if (!string.IsNullOrWhiteSpace(metadata.ModelId))
        {
            properties["model_id"] = metadata.ModelId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(metadata.Backend))
        {
            properties["backend"] = metadata.Backend.Trim();
        }

        properties["$process_person_profile"] = false;
        properties["$geoip_disable"] = true;

        return new JsonObject
        {
            ["api_key"] = token,
            ["event"] = ActiveEventName,
            ["distinct_id"] = distinctId,
            ["properties"] = properties
        };
    }

    private static void WriteHex(Span<char> destination, int destinationOffset, byte[] source, int sourceOffset, int byteCount)
    {
        const string hexChars = "0123456789abcdef";
        for (int index = 0; index < byteCount; index++)
        {
            byte value = source[sourceOffset + index];
            int charIndex = destinationOffset + (index * 2);
            destination[charIndex] = hexChars[value >> 4];
            destination[charIndex + 1] = hexChars[value & 0x0f];
        }
    }
}
