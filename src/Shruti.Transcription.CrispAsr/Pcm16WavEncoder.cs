using System.Buffers.Binary;
using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public static class Pcm16WavEncoder
{
    public const int HeaderBytes = 44;

    public static byte[] Encode(ReadOnlySpan<byte> pcm16Audio, AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.SampleFormat != AudioSampleFormat.Int16)
        {
            throw new ArgumentException("WAV encoding requires 16-bit PCM audio.", nameof(format));
        }

        if (pcm16Audio.IsEmpty || pcm16Audio.Length % sizeof(short) != 0)
        {
            throw new ArgumentException("PCM16 audio must be non-empty and 16-bit aligned.", nameof(pcm16Audio));
        }

        int dataLength = pcm16Audio.Length;
        byte[] wav = new byte[HeaderBytes + dataLength];
        Span<byte> header = wav.AsSpan(0, HeaderBytes);

        // RIFF chunk descriptor
        "RIFF"u8.CopyTo(header[..4]);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], 36 + dataLength);
        "WAVE"u8.CopyTo(header[8..12]);

        // fmt sub-chunk
        "fmt "u8.CopyTo(header[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..20], 16); // PCM chunk size
        BinaryPrimitives.WriteInt16LittleEndian(header[20..22], 1); // PCM format
        BinaryPrimitives.WriteInt16LittleEndian(header[22..24], checked((short)format.ChannelCount));
        BinaryPrimitives.WriteInt32LittleEndian(header[24..28], format.SampleRateHz);
        int byteRate = checked(format.SampleRateHz * format.ChannelCount * sizeof(short));
        short blockAlign = checked((short)(format.ChannelCount * sizeof(short)));
        BinaryPrimitives.WriteInt32LittleEndian(header[28..32], byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..34], blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..36], 16);

        // data sub-chunk
        "data"u8.CopyTo(header[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..44], dataLength);

        pcm16Audio.CopyTo(wav.AsSpan(HeaderBytes));
        return wav;
    }
}
