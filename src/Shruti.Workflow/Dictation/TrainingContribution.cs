using System.Net.Http.Headers;
using System.Text.Json;

namespace Shruti.Workflow.Dictation;

public static class TrainingContribution
{
    public const int MaxTranscriptLength = 8000;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    public static async Task SendAsync(Uri endpoint, Guid receipt, byte[] wav, string transcript)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp))
            throw new ArgumentException("Training uploads require HTTPS or a local test receiver.", nameof(endpoint));
        if (string.IsNullOrWhiteSpace(transcript) || transcript.Length > MaxTranscriptLength)
            throw new ArgumentException("Check the reviewed transcript.", nameof(transcript));

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { consentVersion = 1, transcript, wav });
        using var body = new ByteArrayContent(json);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await Client.PutAsync(new Uri(endpoint, $"/v1/contributions/{receipt:D}"), body).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode is not (System.Net.HttpStatusCode.Created or System.Net.HttpStatusCode.OK) ||
            !Guid.TryParse(await response.Content.ReadAsStringAsync().ConfigureAwait(false), out var returned) || returned != receipt)
            throw new InvalidDataException("The contribution service did not confirm the receipt.");
    }
}
