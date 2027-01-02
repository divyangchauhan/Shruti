using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public sealed record CrispAsrHardwareCapabilities(
    bool IsAvailable,
    bool SupportsGpu,
    bool SupportsCpu,
    string GpuDeviceName,
    string CpuDeviceName);

public sealed record CrispAsrTranscriptionRequest(
    TranscriptionModelDescriptor Model,
    ComputeBackend Backend,
    string Language,
    byte[] WavAudio,
    TimeSpan AudioDuration,
    RecognitionHints? RecognitionHints);

public interface ICrispAsrProcessRunner : IAsyncDisposable
{
    Task<CrispAsrHardwareCapabilities> ProbeAsync(CancellationToken cancellationToken);

    Task PrepareAsync(TranscriptionModelDescriptor model, ComputeBackend backend, CancellationToken cancellationToken)
        => Task.CompletedTask;

    Task<TranscriptResult> TranscribeQwenAsync(
        TranscriptionSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
        CancellationToken cancellationToken);

    Task<TranscriptResult> TranscribeAsync(
        CrispAsrTranscriptionRequest request,
        CancellationToken cancellationToken);
}
