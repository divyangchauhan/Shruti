using System.Buffers.Binary;
using Shruti.Audio.Windows;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class TrainingRecordingTests
{
    [Fact]
    public void ReviewStripsAncillaryChunksAndPreservesSamples()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            byte[] pcm = [1, 0, 2, 0];
            string name = new DictationRecordingWriter(directory.FullName).Save(Guid.NewGuid(), pcm, AudioFormat.Speech16KhzMono);
            string path = Path.Combine(directory.FullName, name);
            byte[] original = File.ReadAllBytes(path);
            byte[] withMetadata = [.. original, .. "JUNK"u8, 6, 0, 0, 0, .. "secret"u8];
            BinaryPrimitives.WriteInt32LittleEndian(withMetadata.AsSpan(4), withMetadata.Length - 8);
            File.WriteAllBytes(path, withMetadata);

            var review = TrainingRecording.ReadForReview(path);
            Assert.Equal(44 + pcm.Length, review.Length);
            Assert.Equal(pcm, review[44..]);
            Assert.Equal("data"u8.ToArray(), review[36..40]);
            Assert.Equal(withMetadata, File.ReadAllBytes(path));
        }
        finally { directory.Delete(true); }
    }
}
