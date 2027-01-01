using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Shruti.Transcription.Abstractions;

// Local engines that decode complete buffers can start at a pause while capture continues.
// All offsets refer to the original 16 kHz mono PCM16 recording.
internal static class PhraseTranscriber
{
    private const int BytesPerSecond = 16_000 * sizeof(short);
    private const int BlockBytes = BytesPerSecond / 25; // 40 ms
    private const int PaddingBytes = 3 * BlockBytes;
    private const int WindowBytes = 18 * BytesPerSecond;
    private const int OverlapBytes = 3 * BytesPerSecond;

    internal static async Task<TranscriptResult> RunAsync(
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames, int maximumBytes, ISpeechActivityDetector? detector,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task<TranscriptResult>> decode, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        bool overlapsPrevious = false;
        var phrases = new List<string>();
        var segments = new List<TranscriptSegment>();
        int offset = 0, quietBytes = 0;
        double peak = 0;

        async Task CommitAsync(int count, bool keepOverlap = false)
        {
            var audio = buffer.GetBuffer().AsMemory(0, count);
            var fresh = overlapsPrevious ? audio[OverlapBytes..] : audio;
            bool speech = Pcm16Signal.HasSignal(fresh.Span) &&
                (detector is null || await detector.ContainsSpeechAsync(fresh, token).ConfigureAwait(false));
            if (speech)
            {
                token.ThrowIfCancellationRequested();
                var result = await decode(audio, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (TranscriptText.IsEmptyOrNonSpeech(result.Text))
                    throw new InvalidDataException("A speech phrase produced no text. Retry with the complete recording.");

                TimeSpan start = TimeSpan.FromSeconds((double)offset / BytesPerSecond);
                TimeSpan end = TimeSpan.FromSeconds((double)(offset + count) / BytesPerSecond);
                if (overlapsPrevious)
                {
                    phrases[^1] = JoinOverlap(phrases[^1], result.Text.Trim());
                    segments[^1] = segments[^1] with { Text = phrases[^1], End = end };
                }
                else
                {
                    phrases.Add(result.Text.Trim());
                    if (keepOverlap || result.Segments.Count == 0)
                        segments.Add(new TranscriptSegment(segments.Count, start, end, phrases[^1]));
                    else
                        foreach (var segment in result.Segments)
                            segments.Add(segment with { Index = segments.Count, Start = start + segment.Start, End = start + segment.End });
                }
            }

            overlapsPrevious = speech && keepOverlap;
            int consumed = overlapsPrevious ? count - OverlapBytes : count;
            offset += consumed;
            int remaining = (int)buffer.Length - consumed;
            buffer.GetBuffer().AsSpan(consumed, remaining).CopyTo(buffer.GetBuffer());
            buffer.SetLength(remaining);
            quietBytes = 0;
            peak = 0;
        }

        var blocks = Pcm16Signal.BlocksAsync(frames, BlockBytes, maximumBytes, token);
        await foreach (var block in blocks.ConfigureAwait(false))
        {
            buffer.Write(block.Span);
            int length = (int)buffer.Length;
            double power = MeanSquare(block.Span);
            peak = Math.Max(peak, power);
            quietBytes = power <= peak / 100 ? quietBytes + block.Length : 0;
            int pauseBytes = length < 12 * BytesPerSecond ? 10 * BlockBytes : 6 * BlockBytes;
            if (length >= WindowBytes)
            {
                // Continuous speech has no safe cut. Decode the last three seconds
                // again with the next window so the boundary can be checked.
                await CommitAsync(length, keepOverlap: true).ConfigureAwait(false);
                continue;
            }
            if (length < 6 * BytesPerSecond || quietBytes < pauseBytes || peak == 0) continue;

            // A soft syllable can look like silence. Confirm the gap, then leave
            // 120 ms ahead of the next phrase so its first consonant stays intact.
            var gap = buffer.GetBuffer().AsMemory(length - pauseBytes, pauseBytes);
            if (detector is not null && await detector.ContainsSpeechAsync(gap, token).ConfigureAwait(false))
            {
                // Slide the gap check forward by 80 ms if the previous word
                // extended into the start of this otherwise quiet interval.
                quietBytes = pauseBytes - 2 * BlockBytes;
                continue;
            }
            await CommitAsync(length - PaddingBytes).ConfigureAwait(false);
        }

        if (buffer.Length > 0) await CommitAsync((int)buffer.Length).ConfigureAwait(false);
        return new TranscriptResult(string.Join(" ", phrases), segments);
    }

    private static string JoinOverlap(string left, string right)
    {
        // Match words, ignoring case and punctuation. A repeated phrase can admit
        // more than one alignment. In that case the coordinator retries the full audio.
        const string word = @"[\p{L}\p{M}\p{Nd}]+";
        var suffix = Regex.Matches(left, word).TakeLast(16).ToArray();
        var prefix = Regex.Matches(right, word).Take(16).ToArray();
        bool Same(int i, int j) => suffix[i].Value.Equals(prefix[j].Value, StringComparison.OrdinalIgnoreCase);
        string? joined = null;
        for (int j = 0; j <= 2 && j < prefix.Length; j++)
        {
            for (int i = 0; i < suffix.Length; i++)
            {
                if (i > 0 && j > 0 && Same(i - 1, j - 1)) continue;
                int count = 0;
                while (i + count < suffix.Length && j + count < prefix.Length && Same(i + count, j + count))
                    count++;

                // At a cut the first window can guess an ending, or the next can
                // miss the start of a word. Require a longer match to replace either.
                int trailing = suffix.Length - i - count;
                if (count < 2 || trailing > 4) continue;
                if (trailing + j > 0 && (count < 4 || count <= trailing + j)) continue;
                if (joined is not null) throw new InvalidDataException("Multiple possible speech overlaps.");

                var lastLeft = suffix[i + count - 1];
                var lastRight = prefix[j + count - 1];
                joined = left[..(lastLeft.Index + lastLeft.Length)] + right[(lastRight.Index + lastRight.Length)..];
            }
        }
        return joined ?? throw new InvalidDataException("No reliable speech overlap.");
    }

    private static double MeanSquare(ReadOnlySpan<byte> block)
    {
        double sum = 0;
        for (int i = 0; i < block.Length; i += sizeof(short))
        {
            int sample = BinaryPrimitives.ReadInt16LittleEndian(block[i..]);
            sum += sample * sample;
        }
        return sum / (block.Length / sizeof(short));
    }
}
