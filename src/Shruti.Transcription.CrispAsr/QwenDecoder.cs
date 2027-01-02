using System.Runtime.InteropServices;
using System.Text;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

internal sealed class QwenDecoder : IDisposable
{
    private const int SampleRate = 16_000;
    private const int BlockSamples = SampleRate / 25; // 40 ms
    private readonly int _threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    private readonly string _path;
    private readonly DateTime _lastWrite;
    private readonly ComputeBackend _backend;
    private readonly QwenNative.ModelHandle _model;

    public QwenDecoder(TranscriptionSessionOptions options)
    {
        _path = options.Model.LocalPath;
        _lastWrite = File.GetLastWriteTimeUtc(_path);
        _backend = options.Backend;
        var parameters = new QwenNative.OpenParameters
        {
            Version = 1,
            Threads = _threads,
            UseGpu = _backend == ComputeBackend.Gpu ? 1 : 0
        };
        _model = QwenNative.Open(_path, "qwen3", in parameters);
        if (_model.IsInvalid || QwenNative.StreamKind(_model) != 3)
        {
            _model.Dispose();
            throw new InvalidOperationException("The selected Qwen model does not support prefix streaming.");
        }
    }

    public bool Matches(TranscriptionSessionOptions options) =>
        _backend == options.Backend && _path == options.Model.LocalPath && _lastWrite == File.GetLastWriteTimeUtc(_path);

    public void Dispose() => _model.Dispose();

    public async Task<TranscriptResult> DecodeAsync(TranscriptionSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames, ISpeechActivityDetector? detector, CancellationToken token)
    {
        string? hints = CrispAsrProcessRunner.FormatRecognitionHints(options.RecognitionHints);
        if (QwenNative.SetHints(_model, hints ?? string.Empty, 1.5f) < 0)
            throw new InvalidOperationException("Could not set the Qwen vocabulary.");

        // Qwen re-encodes the entire open phrase on each two-second step. Close it
        // during a pause. Its prefix API ignores vocabulary, so use the context-aware
        // decoder at these same boundaries when a dictionary or prompt is present.
        int maximumBytes = options.GetMaximumPcm16Bytes(AudioFormat.Speech16KhzMono);
        var segments = new List<TranscriptSegment>();
        var phrase = new byte[Math.Min(maximumBytes, 28 * SampleRate * sizeof(short))];
        int offset = 0, length = 0, quiet = 0;
        float peakPower = 0;
        QwenNative.StreamHandle? stream = null;

        async Task FinishPhraseAsync(bool last)
        {
            token.ThrowIfCancellationRequested();
            if (length == 0) return;
            var pcm = phrase.AsMemory(0, length * sizeof(short));
            // A pause at the very end can leave a short tail of breath or room noise.
            // The coordinator checks the whole recording. Check split phrases too.
            bool speech = (last && offset == 0) || detector is null ||
                await detector.ContainsSpeechAsync(pcm, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string text = !speech ? string.Empty : stream is null
                ? TranscribePhrase(Pcm16Signal.DecodeSamples(pcm.Span, pcm.Length), length, options.Language)
                : FinishPrefix(stream);
            stream?.Dispose();
            stream = null;
            if (speech && TranscriptText.IsEmptyOrNonSpeech(text))
                throw new InvalidDataException("Qwen returned no text for detected speech.");
            if (speech)
            {
                segments.Add(new TranscriptSegment(segments.Count, TimeSpan.FromSeconds((double)offset / SampleRate),
                    TimeSpan.FromSeconds((double)(offset + length) / SampleRate), text.Trim()));
            }
            offset += length;
            length = quiet = 0;
            peakPower = 0;
        }

        try
        {
            var blocks = Pcm16Signal.BlocksAsync(frames, BlockSamples * sizeof(short), maximumBytes, token);
            await foreach (var block in blocks.ConfigureAwait(false))
            {
                var samples = Pcm16Signal.DecodeSamples(block.Span, block.Length);
                if (block.Length > phrase.Length - length * sizeof(short))
                    throw new InvalidOperationException("No safe phrase boundary. Use full-recording transcription.");

                block.CopyTo(phrase.AsMemory(length * sizeof(short)));
                length += samples.Length;
                float power = 0;
                foreach (float sample in samples) power += sample * sample;
                power /= samples.Length;
                peakPower = Math.Max(peakPower, power);
                quiet = power <= peakPower / 100 ? quiet + samples.Length : 0;

                if (hints is null && length <= 16 * SampleRate)
                {
                    stream ??= QwenNative.Begin(_model, _threads, 2000, 30000, 200, options.Language, 0);
                    if (stream.IsInvalid || QwenNative.Feed(stream, samples, samples.Length) < 0)
                        throw new InvalidOperationException("Qwen could not process live audio.");
                }
                else if (stream is not null)
                {
                    // Avoid building an ever-growing queue on uninterrupted speech.
                    stream.Dispose();
                    stream = null;
                }

                int pauseSamples = length < 12 * SampleRate ? 8 * BlockSamples : 4 * BlockSamples;
                int minimumSamples = (hints is null ? 10 : 5) * SampleRate;
                if (length >= minimumSamples && quiet >= pauseSamples && peakPower > 0)
                    await FinishPhraseAsync(last: false).ConfigureAwait(false);
            }

            if (peakPower > 0) await FinishPhraseAsync(last: true).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (offset > 0 && segments.Count == 0)
                throw new InvalidDataException("Qwen could not recognize any of the split phrases.");
            return new TranscriptResult(string.Join(" ", segments.Select(segment => segment.Text)), segments);
        }
        finally
        {
            stream?.Dispose();
            QwenNative.SetHints(_model, string.Empty, 1.5f);
        }
    }

    private static string FinishPrefix(QwenNative.StreamHandle stream)
    {
        if (QwenNative.Flush(stream) < 0) throw new InvalidOperationException("Qwen could not finalize speech.");
        var utf8 = new byte[65536];
        int count = QwenNative.Read(stream, utf8, utf8.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (count < 0 || count >= utf8.Length) throw new InvalidDataException("Invalid Qwen transcript length.");
        return Encoding.UTF8.GetString(utf8, 0, count);
    }

    private string TranscribePhrase(float[] samples, int count, string language)
    {
        using var result = QwenNative.Transcribe(_model, samples, count, language);
        if (result.IsInvalid) throw new InvalidOperationException("Qwen could not transcribe speech.");
        int segments = QwenNative.SegmentCount(result);
        var text = new StringBuilder();
        for (int i = 0; i < segments; i++)
            text.Append(Marshal.PtrToStringUTF8(QwenNative.SegmentText(result, i)));
        return text.ToString();
    }
}
