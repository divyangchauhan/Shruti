using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi;

/// <summary>
/// Extensibility point for adding any speech-to-text API provider.
/// Implement this interface and register the instance in <see cref="CloudTranscriptionAdapterRegistry"/>.
/// </summary>
public interface ICloudTranscriptionAdapter
{
    CloudProviderDefinition Definition { get; }

    Task<TranscriptResult> TranscribeAsync(
        CloudTranscriptionRequest request,
        HttpClient httpClient,
        CancellationToken cancellationToken);
}
