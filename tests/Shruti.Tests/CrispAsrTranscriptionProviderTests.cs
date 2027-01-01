using System.Buffers.Binary;
using System.Text;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.CrispAsr;
using Xunit;

namespace Shruti.Tests;

public sealed class CrispAsrTranscriptionProviderTests
{
    [Fact]
    public void Pcm16WavEncoder_ProducesValid16KhzMonoRiffHeader()
    {
        byte[] pcm = new byte[3200]; // 0.1s at 16kHz mono PCM16
        pcm[0] = 0x12;
        pcm[1] = 0x34;

        byte[] wav = Pcm16WavEncoder.Encode(pcm, AudioFormat.Speech16KhzMono);

        Assert.Equal(44 + pcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.Equal(0x12, wav[44]);
        Assert.Equal(0x34, wav[45]);
    }

    [Theory]
    [InlineData("qwen3-asr-0.6b-q8", "qwen3-asr-0.6b-q8_0.gguf", "qwen3", true)]
    [InlineData("qwen3-asr-1.7b-q4k", "qwen3-asr-1.7b-q4_k-imatrix.gguf", "qwen3-1.7b", true)]
    [InlineData("cohere-transcribe-2-nano-q8", "cohere-transcribe-2-nano-q8_0.gguf", "cohere_v2", false)]
    [InlineData("cohere-transcribe-2-q8", "cohere-transcribe-2-q8_0.gguf", "cohere_v2", false)]
    [InlineData("granite-speech-4.1-2b-q4k", "granite-speech-4.1-2b-q4_k-f16enc.gguf", "granite-4.1", false)]
    public void BackendResolver_MapsCatalogModelsToExpectedCrispAsrBackends(
        string modelId,
        string fileName,
        string expectedBackend,
        bool expectedContextField)
    {
        var descriptor = new TranscriptionModelDescriptor(
            modelId,
            modelId,
            CrispAsrTranscriptionProvider.ProviderId,
            Path.Combine("C:\\models", fileName),
            "en",
            1024,
            new HashSet<ComputeBackend> { ComputeBackend.Gpu, ComputeBackend.Cpu });

        CrispAsrBackendSpec spec = CrispAsrBackendResolver.Resolve(descriptor);

        Assert.Equal(expectedBackend, spec.BackendName);
        Assert.Equal(expectedContextField, spec.UsesContextField);
    }

    [Fact]
    public void ResponseParser_ParsesVerboseJsonSegmentsAndNormalizesText()
    {
        const string json = """
            {
              "text": "  Hello from Shruti.  ",
              "segments": [
                { "id": 0, "start": 0.1, "end": 1.25, "text": " Hello from" },
                { "id": 1, "start": 1.25, "end": 2.0, "text": "Shruti. " }
              ]
            }
            """;

        TranscriptResult result = CrispAsrResponseParser.Parse(json, TimeSpan.FromSeconds(2));

        Assert.Equal("Hello from Shruti.", result.Text);
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(100), result.Segments[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(1250), result.Segments[0].End);
        Assert.Equal("Hello from", result.Segments[0].Text);
        Assert.Equal("Shruti.", result.Segments[1].Text);
    }

    [Fact]
    public void ResponseParser_DiscardsNonSpeechMarkers()
    {
        const string json = """{"text":"[BLANK_AUDIO]"}""";

        TranscriptResult result = CrispAsrResponseParser.Parse(json, TimeSpan.FromSeconds(1));

        Assert.Equal(string.Empty, result.Text);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public void DiagnosticsParser_DetectsVulkanGpuAndCpu()
    {
        const string diagnostics = """
            === build info ===
              ggml backends : cpu,vulkan
            === ggml backends + devices ===
            ggml_vulkan: Found 1 Vulkan devices:
            ggml_vulkan: 0 = Intel(R) Arc(TM) 140T GPU (16GB) (Intel Corporation) | uma: 1
              registered backends: 2
                [0] Vulkan (devices: 1)
                [1] CPU (devices: 1)
              registered devices : 2
                [0] igpu   name=Vulkan0 desc=Intel(R) Arc(TM) 140T GPU (16GB) mem=17616/18384 MiB id=?
                [1] cpu    name=CPU desc=Intel(R) Core(TM) Ultra 9 285H mem=1816/32253 MiB id=?
            """;

        CrispAsrHardwareCapabilities capabilities = CrispAsrProcessRunner.ParseDiagnosticsOutput(diagnostics);

        Assert.True(capabilities.IsAvailable);
        Assert.True(capabilities.SupportsGpu);
        Assert.True(capabilities.SupportsCpu);
        Assert.Contains("Intel(R) Arc(TM) 140T", capabilities.GpuDeviceName, StringComparison.Ordinal);
        Assert.Contains("Ultra 9 285H", capabilities.CpuDeviceName, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticsParser_FallsBackToCpuOnlyWhenVulkanDeviceIsAbsent()
    {
        const string diagnostics = """
            === build info ===
              ggml backends : cpu,vulkan
            === ggml backends + devices ===
              registered backends: 1
                [0] CPU (devices: 1)
              registered devices : 1
                [0] cpu    name=CPU desc=Generic CPU mem=1000/16000 MiB id=?
            """;

        CrispAsrHardwareCapabilities capabilities = CrispAsrProcessRunner.ParseDiagnosticsOutput(diagnostics);

        Assert.True(capabilities.IsAvailable);
        Assert.False(capabilities.SupportsGpu);
        Assert.True(capabilities.SupportsCpu);
    }

    [Fact]
    public async Task Provider_PrefersGpuForAutoAndEncodesAudioToRunner()
    {
        var runner = new FakeCrispAsrProcessRunner(
            new CrispAsrHardwareCapabilities(true, true, true, "Arc GPU", "Core CPU"),
            new TranscriptResult("Transcribed accent speech.", [new TranscriptSegment(0, TimeSpan.Zero, TimeSpan.FromSeconds(1), "Transcribed accent speech.")]));
        var provider = new CrispAsrTranscriptionProvider(runner, fileExists: _ => true);
        var model = new TranscriptionModelDescriptor(
            "qwen3-asr-1.7b-q4k",
            "Qwen3-ASR 1.7B Q4_K",
            CrispAsrTranscriptionProvider.ProviderId,
            "C:\\models\\qwen3-asr-1.7b-q4_k-imatrix.gguf",
            "en",
            1_607_208_832,
            new HashSet<ComputeBackend> { ComputeBackend.Gpu, ComputeBackend.Cpu });

        IReadOnlyList<EngineCapability> capabilities = await provider.ProbeAsync(CancellationToken.None);
        Assert.Equal(2, capabilities.Count);
        Assert.True(await provider.CanRunModelAsync(model, ComputeBackend.Auto, CancellationToken.None));
        Assert.True(await provider.CanRunModelAsync(model, ComputeBackend.Gpu, CancellationToken.None));
        Assert.True(await provider.CanRunModelAsync(model, ComputeBackend.Cpu, CancellationToken.None));
        Assert.False(await provider.CanRunModelAsync(model, ComputeBackend.Npu, CancellationToken.None));

        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(
                model,
                ComputeBackend.Auto,
                "en",
                TranscriptionMode.Balanced,
                RecognitionHints: new RecognitionHints(["Shruti", "CrispASR"], "Shruti, CrispASR")),
            CancellationToken.None);

        byte[] pcm = new byte[32_000]; // 1 second
        TranscriptResult result = await session.TranscribeAsync(pcm, CancellationToken.None);

        Assert.Equal("Transcribed accent speech.", result.Text);
        Assert.NotNull(runner.LastRequest);
        Assert.Equal(ComputeBackend.Gpu, runner.LastRequest!.Backend);
        Assert.Equal("en", runner.LastRequest.Language);
        Assert.Equal(44 + pcm.Length, runner.LastRequest.WavAudio.Length);
        Assert.Equal("Shruti, CrispASR", runner.LastRequest.RecognitionHints?.InitialPrompt);
    }

    [Theory]
    [InlineData("qwen3-asr-0.6b-q8", true)]
    [InlineData("qwen3-asr-1.7b-q4k", true)]
    [InlineData("cohere-transcribe-2-nano-q8", false)]
    [InlineData("cohere-transcribe-2-q8", false)]
    [InlineData("granite-speech-4.1-2b-q4k", false)]
    public async Task LiveSessionPreservesSelectedProcessorAndHints(string id, bool qwen)
    {
        var runner = new FakeCrispAsrProcessRunner(
            new CrispAsrHardwareCapabilities(true, true, true, "GPU", "CPU"), TranscriptResult.FromText("Final"));
        await using var provider = new CrispAsrTranscriptionProvider(runner, _ => true);
        var model = new TranscriptionModelDescriptor(id, id, provider.Id, id + ".gguf", "en", 1024,
            new HashSet<ComputeBackend> { ComputeBackend.Gpu, ComputeBackend.Cpu });
        var options = new TranscriptionSessionOptions(model, ComputeBackend.Cpu, "en", TranscriptionMode.Balanced,
            RecognitionHints: new RecognitionHints(["Shruti"], "Shruti"));
        await using var session = await provider.CreateSessionAsync(options, default);

        var live = Assert.IsAssignableFrom<IStreamingTranscriptionSession>(session);
        var frames = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var audio = new byte[3200];
        audio[1] = 64;
        frames.Writer.TryWrite(audio);
        frames.Writer.Complete();
        var result = await live.TranscribeStreamingAsync(frames.Reader.ReadAllAsync(), default);

        Assert.Equal("Final", result.Text);
        if (qwen)
            Assert.Equal(options, runner.LiveOptions);
        else
        {
            Assert.Equal(ComputeBackend.Cpu, runner.LastRequest?.Backend);
            Assert.Equal(options.RecognitionHints, runner.LastRequest?.RecognitionHints);
            Assert.Equal(options.Language, runner.LastRequest?.Language);
            Assert.Equal(audio, runner.LastRequest!.WavAudio[44..]);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.TranscribeAsync(new byte[3200], default));
    }

    [Fact]
    public async Task Provider_RejectsMissingModelFile()
    {
        var runner = new FakeCrispAsrProcessRunner(
            new CrispAsrHardwareCapabilities(true, true, true, "GPU", "CPU"),
            new TranscriptResult(string.Empty, []));
        var provider = new CrispAsrTranscriptionProvider(runner, fileExists: _ => false);
        var model = new TranscriptionModelDescriptor(
            "cohere-transcribe-2-q8",
            "Cohere Transcribe 2 (2B) Q8",
            CrispAsrTranscriptionProvider.ProviderId,
            "C:\\missing\\cohere-transcribe-2-q8_0.gguf",
            "en",
            2_313_732_064,
            new HashSet<ComputeBackend> { ComputeBackend.Gpu, ComputeBackend.Cpu });

        Assert.False(await provider.CanRunModelAsync(model, ComputeBackend.Auto, CancellationToken.None));
    }

    private sealed class FakeCrispAsrProcessRunner : ICrispAsrProcessRunner
    {
        private readonly CrispAsrHardwareCapabilities _capabilities;
        private readonly TranscriptResult _result;

        public FakeCrispAsrProcessRunner(CrispAsrHardwareCapabilities capabilities, TranscriptResult result)
        {
            _capabilities = capabilities;
            _result = result;
        }

        public CrispAsrTranscriptionRequest? LastRequest { get; private set; }

        public Task<CrispAsrHardwareCapabilities> ProbeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_capabilities);

        public Task<TranscriptResult> TranscribeAsync(CrispAsrTranscriptionRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_result);
        }

        public TranscriptionSessionOptions? LiveOptions { get; private set; }

        public Task<TranscriptResult> TranscribeQwenAsync(TranscriptionSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> frames, CancellationToken cancellationToken)
        {
            LiveOptions = options;
            return Task.FromResult(_result);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
