namespace Shruti.Transcription.Abstractions;

/// <summary>One recording per session. An engine can decode several phrases against
/// the same model before releasing it. Disposal waits for any native call to finish.</summary>
public abstract class PcmTranscriptionSession : IStreamingTranscriptionSession
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly ISpeechActivityDetector? _detector;
    private Task<TranscriptResult>? _completion;
    private Task? _disposal;

    protected PcmTranscriptionSession(TranscriptionSessionOptions options, ISpeechActivityDetector? detector)
    {
        Options = options;
        MaximumBytes = options.GetMaximumPcm16Bytes(RequiredInputFormat);
        _detector = detector;
    }

    public AudioFormat RequiredInputFormat => AudioFormat.Speech16KhzMono;
    protected TranscriptionSessionOptions Options { get; }
    protected int MaximumBytes { get; }

    public Task<TranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken cancellationToken) =>
        Start(token => DecodeAsync(pcmAudio, token), cancellationToken);

    public Task<TranscriptResult> TranscribeStreamingAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
        CancellationToken cancellationToken) =>
        Start(token => DecodeStreamAsync(frames, token), cancellationToken);

    protected abstract Task<TranscriptResult> DecodeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken token);

    protected virtual Task<TranscriptResult> DecodeStreamAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
        CancellationToken token) =>
        PhraseTranscriber.RunAsync(frames, MaximumBytes, _detector, DecodeAsync, token);

    protected virtual Task ReleaseAsync() => Task.CompletedTask;

    private Task<TranscriptResult> Start(Func<CancellationToken, Task<TranscriptResult>> decode, CancellationToken token)
    {
        lock (_sync)
        {
            token.ThrowIfCancellationRequested();
            if (_stop.IsCancellationRequested) throw new OperationCanceledException("Transcription was cancelled.");
            if (_completion is not null) throw new InvalidOperationException("This session already started transcription.");

            // A native decode can run synchronously. Keep it outside the lock used for cancellation.
            _completion = Task.Run(async () =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
                linked.Token.ThrowIfCancellationRequested();
                var result = await decode(linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                return result;
            });
            return _completion;
        }
    }

    public Task CancelAsync()
    {
        lock (_sync)
        {
            if (!_stop.IsCancellationRequested) _stop.Cancel();
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            return new ValueTask(_disposal ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        _stop.Cancel();
        if (_completion is not null)
        {
            try { await _completion.ConfigureAwait(false); }
            catch { /* The caller observes the original failure through the transcription task. */ }
        }
        _stop.Dispose();
        await ReleaseAsync().ConfigureAwait(false);
    }
}
