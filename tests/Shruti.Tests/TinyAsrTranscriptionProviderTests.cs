using System.IO.Compression;
using System.Text;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.TinyAsr;
using Xunit;

namespace Shruti.Tests;

public sealed class TinyAsrTranscriptionProviderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("Shruti.TinyAsr-").FullName;

    private TranscriptionModelDescriptor Model => new(
        "tinyasr-en", "TinyASR English", "tinyasr", _directory, "en", 2, new HashSet<ComputeBackend> { ComputeBackend.Cpu });

    [Fact]
    public async Task OnlyCpuIsAvailableAndBothBundleFilesAreRequired()
    {
        using var provider = new TinyAsrTranscriptionProvider();
        EngineCapability capability = Assert.Single(await provider.ProbeAsync(default));
        Assert.Equal(ComputeBackend.Cpu, capability.Backend);
        Assert.False(capability.SupportsLanguageDetection);
        Assert.False(await provider.CanRunModelAsync(Model, ComputeBackend.Auto, default));
        File.WriteAllBytes(Path.Combine(_directory, "model.tzf.gz"), [1]);
        Assert.False(await provider.CanRunModelAsync(Model, ComputeBackend.Cpu, default));
        File.WriteAllBytes(Path.Combine(_directory, "silero_vad.onnx.gz"), [1]);
        Assert.False(await provider.CanRunModelAsync(Model, ComputeBackend.Cpu, default));
        Assert.False(await provider.CanRunModelAsync(Model, ComputeBackend.Gpu, default));
        Assert.False(await provider.CanRunModelAsync(Model with { ProviderId = "whisper.cpp" }, ComputeBackend.Cpu, default));
    }

    [Fact]
    public async Task InvalidModelInValidGzipCannotStartDictation()
    {
        foreach (string name in new[] { "model.tzf.gz", "silero_vad.onnx.gz" })
        {
            using FileStream file = File.Create(Path.Combine(_directory, name));
            using var gzip = new GZipStream(file, CompressionLevel.Fastest);
            gzip.Write("invalid speech data"u8);
        }

        using var provider = new TinyAsrTranscriptionProvider();
        var options = new TranscriptionSessionOptions(Model, ComputeBackend.Auto, "en", TranscriptionMode.Balanced);
        Assert.False(await provider.CanRunModelAsync(Model, ComputeBackend.Cpu, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CreateSessionAsync(options, default));
    }

    [Fact]
    public async Task CancellationStopsReadinessBeforeOpeningThePack()
    {
        using var provider = new TinyAsrTranscriptionProvider();
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.CanRunModelAsync(Model, ComputeBackend.Auto, cancelled));
    }

    [Fact]
    public async Task SessionRejectsIncompleteAndOversizedAudioAndHonorsCancellation()
    {
        using var provider = new TinyAsrTranscriptionProvider();
        var options = new TranscriptionSessionOptions(Model, ComputeBackend.Cpu, "en", TranscriptionMode.Balanced,
            MaximumAudioDuration: TimeSpan.FromSeconds(1));
        await using var session = new TinyAsrSession(provider, options);
        await Assert.ThrowsAsync<ArgumentException>(() => session.TranscribeAsync(new byte[3], default));
        await Assert.ThrowsAsync<ArgumentException>(() => session.TranscribeAsync(new byte[32_002], default));
        await session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.TranscribeAsync(new byte[32_000], default));
        await session.DisposeAsync();
    }

    [Fact]
    public void OnlyCommittedWordsReachTheTranscriptAndJoinedPunctuationHasNoSpace()
    {
        var text = new StringBuilder();
        var segments = new List<TranscriptSegment>();
        TinyAsrSession.ReadCommits("""
            [{"type":"partial","open":[{"text":"wrong"}]},
             {"type":"commit","words":[{"text":"नमस्ते","start":0.1,"end":0.6}]}]
            """, text, segments);
        TinyAsrSession.ReadCommits("""
            [{"type":"commit","words":[{"text":"Shruti","start":0.7,"end":1.2},
              {"text":"!","join":true,"start":1.2,"end":1.2}]},{"type":"eou"}]
            """, text, segments);

        Assert.Equal("नमस्ते Shruti!", text.ToString());
        Assert.Equal(3, segments.Count);
        Assert.Equal(new TranscriptSegment(1, TimeSpan.FromSeconds(0.7), TimeSpan.FromSeconds(1.2), "Shruti"), segments[1]);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
