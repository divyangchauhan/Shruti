using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public static class CrispAsrResponseParser
{
    public static TranscriptResult Parse(string responseJson, TimeSpan fallbackDuration)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            return new TranscriptResult(string.Empty, []);
        }

        using JsonDocument document = JsonDocument.Parse(responseJson);
        JsonElement root = document.RootElement;

        string rawText = root.TryGetProperty("text", out JsonElement textElement) &&
            textElement.ValueKind == JsonValueKind.String
                ? textElement.GetString() ?? string.Empty
                : string.Empty;
        string normalizedText = NormalizeText(rawText);

        var segments = new List<TranscriptSegment>();
        if (root.TryGetProperty("segments", out JsonElement segmentsElement) &&
            segmentsElement.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in segmentsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string segmentText = item.TryGetProperty("text", out JsonElement segTextEl) &&
                    segTextEl.ValueKind == JsonValueKind.String
                        ? NormalizeText(segTextEl.GetString() ?? string.Empty)
                        : string.Empty;

                if (string.IsNullOrEmpty(segmentText))
                {
                    continue;
                }

                TimeSpan start = TryReadTimeSpan(item, "start", "t0") ?? TimeSpan.Zero;
                TimeSpan end = TryReadTimeSpan(item, "end", "t1") ?? fallbackDuration;
                if (end < start)
                {
                    end = start;
                }

                segments.Add(new TranscriptSegment(index++, start, end, segmentText));
            }
        }

        if (segments.Count == 0 && !string.IsNullOrEmpty(normalizedText))
        {
            TimeSpan end = fallbackDuration < TimeSpan.Zero ? TimeSpan.Zero : fallbackDuration;
            segments.Add(new TranscriptSegment(0, TimeSpan.Zero, end, normalizedText));
        }

        if (string.IsNullOrEmpty(normalizedText) && segments.Count > 0)
        {
            normalizedText = NormalizeText(string.Join(" ", segments.Select(segment => segment.Text)));
        }

        return new TranscriptResult(normalizedText, segments);
    }

    private static string NormalizeText(string text)
    {
        if (TranscriptText.IsEmptyOrNonSpeech(text))
        {
            return string.Empty;
        }

        return text.Trim();
    }

    private static TimeSpan? TryReadTimeSpan(JsonElement element, string secondsProperty, string fallbackMsProperty)
    {
        if (element.TryGetProperty(secondsProperty, out JsonElement secEl) &&
            secEl.ValueKind == JsonValueKind.Number &&
            secEl.TryGetDouble(out double seconds) &&
            double.IsFinite(seconds) &&
            seconds >= 0)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        if (element.TryGetProperty(fallbackMsProperty, out JsonElement msEl) &&
            msEl.ValueKind == JsonValueKind.Number &&
            msEl.TryGetDouble(out double milliseconds) &&
            double.IsFinite(milliseconds) &&
            milliseconds >= 0)
        {
            return TimeSpan.FromMilliseconds(milliseconds);
        }

        return null;
    }
}
