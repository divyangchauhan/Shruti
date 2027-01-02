namespace Shruti.Transcription.Abstractions;

/// <summary>Consumes ordered PCM during capture. The stream ends only after speech validation.
/// Return one final transcript. Cancellation discards all in-progress text.</summary>
public interface IStreamingTranscriptionSession : ITranscriptionSession
{
    Task<TranscriptResult> TranscribeStreamingAsync(
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
        CancellationToken cancellationToken);
}
