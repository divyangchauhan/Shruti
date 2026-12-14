using System.Net.Http.Headers;
using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi.Adapters;

public sealed class ElevenLabsTranscriptionAdapter : ICloudTranscriptionAdapter
{
    public const string ProviderId = "elevenlabs";

    public CloudProviderDefinition Definition { get; } = new(
        Id: ProviderId,
        DisplayName: "ElevenLabs",
        DefaultBaseUrl: "https://api.elevenlabs.io",
        RequiresApiKey: true,
        SupportsCustomBaseUrl: true,
        SupportsCustomModelId: true,
        Models:
        [
            new CloudModelDefinition(
                CatalogId: "cloud-elevenlabs-scribe-v2",
                RemoteModelId: "scribe_v2",
                DisplayName: "ElevenLabs Scribe v2 (API)",
                LanguageHint: "en",
                Description: "Top accuracy on accented and non-native English"),
            new CloudModelDefinition(
                CatalogId: "cloud-elevenlabs-scribe-v1",
                RemoteModelId: "scribe_v1",
                DisplayName: "ElevenLabs Scribe v1 (API)",
                LanguageHint: "en",
                Description: "Multilingual batch speech-to-text API")
        ],
        ApiKeyHint: "ElevenLabs API key (xi-api-key)");

    public async Task<TranscriptResult> TranscribeAsync(
        CloudTranscriptionRequest request,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException("ElevenLabs requires an API key.");
        }

        string endpoint = $"{request.EffectiveBaseUrl.TrimEnd('/')}/v1/speech-to-text";
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(request.WavAudio);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "dictation.wav");
        content.Add(new StringContent(request.EffectiveModelId), "model_id");
        content.Add(new StringContent("false"), "tag_audio_events");

        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            content.Add(new StringContent(request.Language), "language_code");
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = content
        };
        httpRequest.Headers.TryAddWithoutValidation("xi-api-key", request.ApiKey);

        using HttpResponseMessage response = await httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"ElevenLabs API transcription failed with status {(int)response.StatusCode}.");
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
        JsonElement root = doc.RootElement;
        string text = root.TryGetProperty("text", out JsonElement textEl) &&
            textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString()?.Trim() ?? string.Empty
                : string.Empty;

        if (TranscriptText.IsEmptyOrNonSpeech(text))
        {
            return new TranscriptResult(string.Empty, []);
        }

        TimeSpan end = fallbackDuration < TimeSpan.Zero ? TimeSpan.Zero : fallbackDuration;
        return new TranscriptResult(text, [new TranscriptSegment(0, TimeSpan.Zero, end, text)]);
    }
}
