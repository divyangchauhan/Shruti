using NAudio.Wave;

namespace Shruti.Audio.Windows;

public static class TrainingRecording
{
    public const int MaxSeconds = 60;
    private const int BytesPerSecond = 32000;

    // Copy only PCM samples into a fresh WAV. Legacy files can contain unrelated metadata.
    public static byte[] ReadForReview(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > BytesPerSecond * MaxSeconds + 65536)
            throw new InvalidDataException("Choose a recording up to 60 seconds long.");
        using var reader = new WaveFileReader(file);
        var format = reader.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Pcm || format.SampleRate != 16000 ||
            format.Channels != 1 || format.BitsPerSample != 16 || format.BlockAlign != 2)
            throw new InvalidDataException("Choose a mono 16 kHz PCM recording saved by Shruti.");
        if (reader.Length is <= 0 or > BytesPerSecond * MaxSeconds || reader.Length % 2 != 0)
            throw new InvalidDataException("Choose a nonempty recording up to 60 seconds long.");

        int length = (int)reader.Length;
        byte[] wav = new byte[44 + length];
        using var writer = new BinaryWriter(new MemoryStream(wav));
        writer.Write("RIFF"u8);
        writer.Write(36 + length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(16000);
        writer.Write(BytesPerSecond);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(length);
        reader.ReadExactly(wav, 44, length);
        return wav;
    }
}
