using System.Net.Http.Headers;
using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi.Adapters;

/// <summary>
/// Adapter for any OpenAI-compatible <c>/audio/transcriptions</c> API
/// (OpenAI, Groq, Fireworks, Together, self-hosted vLLM/CrispASR/Speaches, etc.).
/// </summary>
public sealed class OpenAiCompatibleTranscriptionAdapter : ICloudTranscriptionAdapter
{
    public const string OpenAiProviderId = "openai";
    public const string CustomOpenAiCompatibleProviderId = "openai-compatible";

    public OpenAiCompatibleTranscriptionAdapter(CloudProviderDefinition definition)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
    }

    public CloudProviderDefinition Definition { get; }

    public static OpenAiCompatibleTranscriptionAdapter CreateOpenAi() => new(new CloudProviderDefinition(
        Id: OpenAiProviderId,
        DisplayName: "OpenAI",
        DefaultBaseUrl: "https://api.openai.com/v1",
        RequiresApiKey: true,
        SupportsCustomBaseUrl: true,
        SupportsCustomModelId: true,
        Models:
        [
            new CloudModelDefinition(
                CatalogId: "cloud-openai-gpt-4o-transcribe",
                RemoteModelId: "gpt-4o-transcribe",
                DisplayName: "OpenAI GPT-4o Transcribe (API)",
                LanguageHint: "en",
                Description: "High-accuracy multimodal transcription"),
            new CloudModelDefinition(
                CatalogId: "cloud-openai-gpt-4o-mini-transcribe",
                RemoteModelId: "gpt-4o-mini-transcribe",
                DisplayName: "OpenAI GPT-4o Mini Transcribe (API)",
                LanguageHint: "en",
                Description: "Fast, lower-cost transcription"),
            new CloudModelDefinition(
                CatalogId: "cloud-openai-whisper-1",
                RemoteModelId: "whisper-1",
                DisplayName: "OpenAI Whisper-1 (API)",
                LanguageHint: "en",
                Description: "Classic multilingual Whisper API")
        ],
        ApiKeyHint: "OpenAI API key (sk-...)"));

    public static OpenAiCompatibleTranscriptionAdapter CreateCustom() => new(new CloudProviderDefinition(
        Id: CustomOpenAiCompatibleProviderId,
        DisplayName: "OpenAI-Compatible (Custom)",
        DefaultBaseUrl: "https://api.groq.com/openai/v1",
        RequiresApiKey: false,
        SupportsCustomBaseUrl: true,
        SupportsCustomModelId: true,
        Models:
        [
            new CloudModelDefinition(
                CatalogId: "cloud-openai-compatible-custom",
                RemoteModelId: "whisper-large-v3-turbo",
                DisplayName: "Custom OpenAI-Compatible Endpoint (API)",
                LanguageHint: "en",
                Description: "Works with Groq, Fireworks, Together, or self-hosted servers")
        ],
        ApiKeyHint: "Bearer API key (optional for local servers)"));

    public async Task<TranscriptResult> TranscribeAsync(
        CloudTranscriptionRequest request,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (Definition.RequiresApiKey && string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException($"{Definition.DisplayName} requires an API key.");
        }

        string baseUrl = request.EffectiveBaseUrl.TrimEnd('/');
        string endpoint = baseUrl.EndsWith("/audio/transcriptions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/audio/transcriptions";

        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(request.WavAudio);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "dictation.wav");
        content.Add(new StringContent(request.EffectiveModelId), "model");
        content.Add(new StringContent("json"), "response_format");

        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            content.Add(new StringContent(request.Language), "language");
        }

        string? prompt = FormatPrompt(request.RecognitionHints);
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            content.Add(new StringContent(prompt), "prompt");
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = content
        };
        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.ApiKey);
        }

        using HttpResponseMessage response = await httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"{Definition.DisplayName} API transcription failed with status {(int)response.StatusCode}.");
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

    private static string? FormatPrompt(RecognitionHints? hints)
    {
        if (hints is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(hints.InitialPrompt))
        {
            return hints.InitialPrompt.Trim();
        }

        if (hints.Terms is { Count: > 0 })
        {
            string joined = string.Join(", ", hints.Terms.Where(term => !string.IsNullOrWhiteSpace(term)));
            return string.IsNullOrWhiteSpace(joined) ? null : joined;
        }

        return null;
    }
}
