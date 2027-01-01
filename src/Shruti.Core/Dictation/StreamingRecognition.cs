using System.Threading.Channels;
using Shruti.Transcription.Abstractions;

namespace Shruti.Core.Dictation;

// Capture must keep draining even during model startup or a slow decoder step.
internal sealed class StreamingRecognition : IAsyncDisposable
{
    private readonly Channel<ReadOnlyMemory<byte>> _frames = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _stop;
    private readonly Task<TranscriptResult?> _result;

    public StreamingRecognition(IStreamingTranscriptionSession session, CancellationToken cancellationToken)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _result = Task.Run(async () =>
        {
            try
            {
                return await session.TranscribeStreamingAsync(_frames.Reader.ReadAllAsync(_stop.Token), _stop.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception)
            {
                if (!_stop.IsCancellationRequested)
                    System.Diagnostics.Trace.TraceWarning("Live recognition failed. Retrying with the complete recording.");
                return null;
            }
        });
    }

    public void Append(ReadOnlyMemory<byte> frame)
    {
        if (!_result.IsCompleted) _frames.Writer.TryWrite(frame);
    }

    public Task<TranscriptResult?> FinishAsync()
    {
        _frames.Writer.TryComplete();
        return _result;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _frames.Writer.TryComplete();
        await _result.ConfigureAwait(false);
        _stop.Dispose();
    }
}
