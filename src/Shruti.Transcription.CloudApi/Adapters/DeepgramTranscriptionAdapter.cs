using System.Net.Http.Headers;
using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi.Adapters;

public sealed class DeepgramTranscriptionAdapter : ICloudTranscriptionAdapter
{
    public const string ProviderId = "deepgram";

    public CloudProviderDefinition Definition { get; } = new(
        Id: ProviderId,
        DisplayName: "Deepgram",
        DefaultBaseUrl: "https://api.deepgram.com",
        RequiresApiKey: true,
        SupportsCustomBaseUrl: true,
        SupportsCustomModelId: true,
        Models:
        [
            new CloudModelDefinition(
                CatalogId: "cloud-deepgram-nova-3",
                RemoteModelId: "nova-3",
                DisplayName: "Deepgram Nova-3 (API)",
                LanguageHint: "en",
                Description: "Ultra-fast transcription API"),
            new CloudModelDefinition(
                CatalogId: "cloud-deepgram-nova-2",
                RemoteModelId: "nova-2",
                DisplayName: "Deepgram Nova-2 (API)",
                LanguageHint: "en",
                Description: "Low-latency production transcription API")
        ],
        ApiKeyHint: "Deepgram API key");

    public async Task<TranscriptResult> TranscribeAsync(
        CloudTranscriptionRequest request,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException("Deepgram requires an API key.");
        }

        string query = $"model={Uri.EscapeDataString(request.EffectiveModelId)}&smart_format=true&punctuate=true";
        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            query += $"&language={Uri.EscapeDataString(request.Language)}";
        }
        else
        {
            query += "&detect_language=true";
        }

        string endpoint = $"{request.EffectiveBaseUrl.TrimEnd('/')}/v1/listen?{query}";
        using var audioContent = new ByteArrayContent(request.WavAudio);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = audioContent
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Token", request.ApiKey);

        using HttpResponseMessage response = await httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Deepgram API transcription failed with status {(int)response.StatusCode}.");
        }

        return ParseResponse(body, request.AudioDuration);
    }

    internal static TranscriptResult ParseResponse(string json, TimeSpan fallbackDuration)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new TranscriptResult(string.Empty, []);
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out JsonElement results) ||
            !results.TryGetProperty("channels", out JsonElement channels) ||
            channels.ValueKind != JsonValueKind.Array ||
            channels.GetArrayLength() == 0)
        {
            return new TranscriptResult(string.Empty, []);
        }

        JsonElement firstChannel = channels[0];
        if (!firstChannel.TryGetProperty("alternatives", out JsonElement alternatives) ||
            alternatives.ValueKind != JsonValueKind.Array ||
            alternatives.GetArrayLength() == 0)
        {
            return new TranscriptResult(string.Empty, []);
        }

        string text = alternatives[0].TryGetProperty("transcript", out JsonElement transcriptEl) &&
            transcriptEl.ValueKind == JsonValueKind.String
                ? transcriptEl.GetString()?.Trim() ?? string.Empty
                : string.Empty;

        if (TranscriptText.IsEmptyOrNonSpeech(text))
        {
            return new TranscriptResult(string.Empty, []);
        }

        TimeSpan end = fallbackDuration < TimeSpan.Zero ? TimeSpan.Zero : fallbackDuration;
        return new TranscriptResult(text, [new TranscriptSegment(0, TimeSpan.Zero, end, text)]);
    }
}
