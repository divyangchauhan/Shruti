using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi.Adapters;

public sealed class AssemblyAiTranscriptionAdapter : ICloudTranscriptionAdapter
{
    public const string ProviderId = "assemblyai";

    private readonly TimeSpan _pollInterval;

    public AssemblyAiTranscriptionAdapter(TimeSpan? pollInterval = null)
    {
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(500);
    }

    public CloudProviderDefinition Definition { get; } = new(
        Id: ProviderId,
        DisplayName: "AssemblyAI",
        DefaultBaseUrl: "https://api.assemblyai.com",
        RequiresApiKey: true,
        SupportsCustomBaseUrl: true,
        SupportsCustomModelId: true,
        Models:
        [
            new CloudModelDefinition(
                CatalogId: "cloud-assemblyai-universal",
                RemoteModelId: "universal",
                DisplayName: "AssemblyAI Universal (API)",
                LanguageHint: "en",
                Description: "Strong accented English with custom vocabulary biasing")
        ],
        ApiKeyHint: "AssemblyAI API key");

    public async Task<TranscriptResult> TranscribeAsync(
        CloudTranscriptionRequest request,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException("AssemblyAI requires an API key.");
        }

        string baseUrl = request.EffectiveBaseUrl.TrimEnd('/');
        string uploadUrl = await UploadAudioAsync(baseUrl, request.ApiKey, request.WavAudio, httpClient, cancellationToken)
            .ConfigureAwait(false);
        string transcriptId = await CreateTranscriptAsync(baseUrl, request, uploadUrl, httpClient, cancellationToken)
            .ConfigureAwait(false);

        return await PollTranscriptAsync(baseUrl, request.ApiKey, transcriptId, request.AudioDuration, httpClient, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<string> UploadAudioAsync(
        string baseUrl,
        string apiKey,
        byte[] wavAudio,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        using var audioContent = new ByteArrayContent(wavAudio);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v2/upload")
        {
            Content = audioContent
        };
        uploadRequest.Headers.TryAddWithoutValidation("Authorization", apiKey);

        using HttpResponseMessage response = await httpClient
            .SendAsync(uploadRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"AssemblyAI audio upload failed with status {(int)response.StatusCode}.");
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("upload_url", out JsonElement urlEl) ||
            urlEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(urlEl.GetString()))
        {
            throw new InvalidOperationException("AssemblyAI audio upload did not return an upload URL.");
        }

        return urlEl.GetString()!;
    }

    private static async Task<string> CreateTranscriptAsync(
        string baseUrl,
        CloudTranscriptionRequest request,
        string uploadUrl,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["audio_url"] = uploadUrl,
            ["speech_model"] = request.EffectiveModelId,
            ["punctuate"] = true,
            ["format_text"] = true
        };

        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            payload["language_code"] = request.Language;
        }
        else
        {
            payload["language_detection"] = true;
        }

        if (request.RecognitionHints?.Terms is { Count: > 0 } terms)
        {
            string[] cleanedTerms = terms
                .Where(term => !string.IsNullOrWhiteSpace(term))
                .Select(term => term.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(100)
                .ToArray();
            if (cleanedTerms.Length > 0)
            {
                payload["word_boost"] = cleanedTerms;
            }
        }

        string json = JsonSerializer.Serialize(payload);
        using var createRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v2/transcript")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        createRequest.Headers.TryAddWithoutValidation("Authorization", request.ApiKey);

        using HttpResponseMessage response = await httpClient
            .SendAsync(createRequest, cancellationToken)
            .ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"AssemblyAI transcription creation failed with status {(int)response.StatusCode}.");
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("id", out JsonElement idEl) ||
            idEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(idEl.GetString()))
        {
            throw new InvalidOperationException("AssemblyAI did not return a transcript job ID.");
        }

        return idEl.GetString()!;
    }

    private async Task<TranscriptResult> PollTranscriptAsync(
        string baseUrl,
        string apiKey,
        string transcriptId,
        TimeSpan fallbackDuration,
        HttpClient httpClient,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));

        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var pollRequest = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v2/transcript/{transcriptId}");
            pollRequest.Headers.TryAddWithoutValidation("Authorization", apiKey);

            using HttpResponseMessage response = await httpClient
                .SendAsync(pollRequest, deadline.Token)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"AssemblyAI status polling failed with status {(int)response.StatusCode}.");
            }

            using JsonDocument doc = JsonDocument.Parse(body);
            string status = doc.RootElement.TryGetProperty("status", out JsonElement statusEl) &&
                statusEl.ValueKind == JsonValueKind.String
                    ? statusEl.GetString() ?? string.Empty
                    : string.Empty;

            if (string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase))
            {
                string text = doc.RootElement.TryGetProperty("text", out JsonElement textEl) &&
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

            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("AssemblyAI returned an error status for the transcription job.");
            }

            if (_pollInterval > TimeSpan.Zero)
            {
                await Task.Delay(_pollInterval, deadline.Token).ConfigureAwait(false);
            }
        }
    }
}
