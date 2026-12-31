using System.Text;
using System.Text.Json;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.TinyAsr;

internal sealed class TinyAsrSession : ITranscriptionSession
{
    private readonly TinyAsrTranscriptionProvider _provider;
    private readonly TranscriptionSessionOptions _options;
    private readonly CancellationTokenSource _cancel = new();
    private readonly int _maximumBytes;
    private int _started;
    private bool _disposed;

    internal TinyAsrSession(TinyAsrTranscriptionProvider provider, TranscriptionSessionOptions options)
    {
        _provider = provider;
        _options = options;
        _maximumBytes = options.GetMaximumPcm16Bytes(RequiredInputFormat);
    }

    public AudioFormat RequiredInputFormat => AudioFormat.Speech16KhzMono;

    public async Task<TranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token, cancellationToken);
        CancellationToken token = linked.Token;
        token.ThrowIfCancellationRequested();
        if (pcmAudio.IsEmpty || pcmAudio.Length % sizeof(short) != 0 || pcmAudio.Length > _maximumBytes)
            throw new ArgumentException("Expected complete PCM16 samples within the configured duration.", nameof(pcmAudio));
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("This TinyASR session has already transcribed a recording.");

        return await Task.Run(() => _provider.Recognize(_options, pcmAudio, token), token).ConfigureAwait(false);
    }

    public Task CancelAsync()
    {
        lock (_cancel)
        {
            if (!_disposed) _cancel.Cancel();
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_cancel)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            _cancel.Cancel();
            _cancel.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    internal static TranscriptResult Decode(TinyAsrNative.SessionHandle session, ReadOnlyMemory<byte> audio,
        RecognitionHints? hints, CancellationToken token)
    {
        if (hints is { Terms.Count: > 0 })
            TinyAsrNative.SetContext(session, string.Join(", ", hints.Terms), IntPtr.Zero, IntPtr.Zero, 1.5f);

        // Replay 32 ms blocks after Stop. Only commit events are final. Native JSON expires on the next call.
        const int blockBytes = 512 * sizeof(short);
        var text = new StringBuilder();
        var segments = new List<TranscriptSegment>();
        while (!audio.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            float[] samples = Pcm16Signal.DecodeSamples(audio.Span, blockBytes);
            ReadCommits(TinyAsrNative.Push(session, samples), text, segments);
            audio = audio[(samples.Length * sizeof(short))..];
        }

        token.ThrowIfCancellationRequested();
        ReadCommits(TinyAsrNative.Finish(session), text, segments);
        token.ThrowIfCancellationRequested();
        return new TranscriptResult(text.ToString(), segments);
    }

    internal static void ReadCommits(string json, StringBuilder text, List<TranscriptSegment> segments)
    {
        if (json == "[]") return;

        using JsonDocument document = JsonDocument.Parse(json);
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (!item.GetProperty("type").ValueEquals("commit")) continue;
            foreach (JsonElement word in item.GetProperty("words").EnumerateArray())
            {
                string? value = word.GetProperty("text").GetString();
                if (string.IsNullOrEmpty(value)) continue;
                if (text.Length > 0 && !(word.TryGetProperty("join", out JsonElement join) && join.GetBoolean()))
                    text.Append(' ');
                text.Append(value);
                segments.Add(new TranscriptSegment(segments.Count,
                    TimeSpan.FromSeconds(word.GetProperty("start").GetDouble()),
                    TimeSpan.FromSeconds(word.GetProperty("end").GetDouble()), value));
            }
        }
    }
}
