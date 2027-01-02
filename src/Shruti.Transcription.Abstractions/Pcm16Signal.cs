using System.Buffers.Binary;

namespace Shruti.Transcription.Abstractions;

public static class Pcm16Signal
{
    // Microphone packets have device-dependent lengths. Keep decoder steps identical
    // for live input and saved audio, including a final short block.
    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> BlocksAsync(
        IAsyncEnumerable<ReadOnlyMemory<byte>> frames, int blockBytes, int maximumBytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockBytes);
        if (blockBytes % sizeof(short) != 0)
            throw new ArgumentException("A block must contain complete PCM16 samples.", nameof(blockBytes));
        var block = new byte[blockBytes];
        int buffered = 0;
        int total = 0;
        await foreach (var frame in frames.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (frame.Length > maximumBytes - total || frame.Length % sizeof(short) != 0)
                throw new ArgumentException("Expected complete PCM16 samples within the configured duration.", nameof(frames));
            total += frame.Length;
            var rest = frame;
            while (!rest.IsEmpty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(rest.Length, blockBytes - buffered);
                rest[..count].CopyTo(block.AsMemory(buffered));
                buffered += count;
                rest = rest[count..];
                if (buffered == blockBytes)
                {
                    yield return block;
                    block = new byte[blockBytes];
                    buffered = 0;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (total == 0) throw new ArgumentException("A recording must contain audio.", nameof(frames));
        if (buffered > 0) yield return block.AsMemory(0, buffered);
    }

    public static float[] DecodeSamples(ReadOnlySpan<byte> pcmAudio, int maximumBytes)
    {
        if (pcmAudio.Length % sizeof(short) != 0)
        {
            throw new ArgumentException("PCM16 audio must contain complete samples.", nameof(pcmAudio));
        }

        var samples = new float[Math.Min(pcmAudio.Length, maximumBytes) / sizeof(short)];
        for (int index = 0; index < samples.Length; index++)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcmAudio.Slice(index * sizeof(short), sizeof(short)));
            samples[index] = sample / AudioFormat.Pcm16SampleScale;
        }

        return samples;
    }

    // Reject digital silence and fixed DC offsets. This is only a cheap precheck,
    // not speech classification. The local VAD handles room noise and other sounds.
    public static bool HasSignal(ReadOnlySpan<byte> audio)
    {
        if (audio.Length % sizeof(short) != 0)
            throw new ArgumentException("PCM16 audio must contain complete samples.", nameof(audio));
        int minimum = short.MaxValue;
        int maximum = short.MinValue;
        for (int index = 0; index < audio.Length; index += sizeof(short))
        {
            int sample = BinaryPrimitives.ReadInt16LittleEndian(audio.Slice(index, sizeof(short)));
            minimum = Math.Min(minimum, sample);
            maximum = Math.Max(maximum, sample);
            if (maximum - minimum > 4) return true;
        }
        return false;
    }
}
