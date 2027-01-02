using Shruti.Transcription.Abstractions;
using Shruti.Transcription.WhisperCpp;
using Xunit;

namespace Shruti.Tests;

public sealed class WhisperCppTranscriptionProviderTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "Shruti.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task TranscribeAsync_NormalizesPcmAndMapsNativeSegments()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(new WhisperCppTranscriptionResult(
        [
            new WhisperCppSegment(TimeSpan.Zero, TimeSpan.FromSeconds(0.5), "hello"),
            new WhisperCppSegment(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), "world")
        ]));
        var provider = new WhisperCppTranscriptionProvider(engine);
        ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[] { 0, 64, 0, 192 }, CancellationToken.None);

        Assert.NotNull(engine.LastSamples);
        Assert.Equal([0.5f, -0.5f], engine.LastSamples);
        Assert.Equal("hello world", result.Text);
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(TimeSpan.FromSeconds(0.5), result.Segments[1].Start);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task CanRunModelAsync_RequiresCpuAndExistingWhisperModel()
    {
        string modelPath = await CreateModelFileAsync();
        var provider = new WhisperCppTranscriptionProvider(new FakeEngine(TranscriptResult: null));
        TranscriptionModelDescriptor descriptor = CreateOptions(modelPath).Model;

        bool cpu = await provider.CanRunModelAsync(descriptor, ComputeBackend.Cpu, CancellationToken.None);
        bool gpu = await provider.CanRunModelAsync(descriptor, ComputeBackend.Gpu, CancellationToken.None);
        bool npu = await provider.CanRunModelAsync(descriptor, ComputeBackend.Npu, CancellationToken.None);
        bool missing = await provider.CanRunModelAsync(descriptor with { LocalPath = Path.Combine(_rootPath, "missing.bin") }, ComputeBackend.Cpu, CancellationToken.None);

        Assert.True(cpu);
        Assert.False(gpu);
        Assert.False(npu);
        Assert.False(missing);
    }

    [Fact]
    public async Task CanRunModelAsync_AllowsGpuWhenNativeRuntimeReportsGpu()
    {
        string modelPath = await CreateModelFileAsync();
        var provider = new WhisperCppTranscriptionProvider(new FakeEngine(
            TranscriptResult: null,
            SupportsGpu: true));
        TranscriptionModelDescriptor descriptor = CreateOptions(
            modelPath,
            supportedBackends: new HashSet<ComputeBackend> { ComputeBackend.Cpu, ComputeBackend.Gpu }).Model;

        bool gpu = await provider.CanRunModelAsync(descriptor, ComputeBackend.Gpu, CancellationToken.None);
        IReadOnlyList<EngineCapability> capabilities = await provider.ProbeAsync(CancellationToken.None);

        Assert.True(gpu);
        Assert.Contains(capabilities, capability => capability.Backend == ComputeBackend.Gpu);
    }

    [Fact]
    public async Task CanRunModelAsync_AutoRequiresMatchingNativeAndModelBackend()
    {
        string modelPath = await CreateModelFileAsync();
        var provider = new WhisperCppTranscriptionProvider(new FakeEngine(
            TranscriptResult: null,
            SupportsCpu: false,
            SupportsGpu: true));
        TranscriptionModelDescriptor descriptor = CreateOptions(
            modelPath,
            supportedBackends: new HashSet<ComputeBackend> { ComputeBackend.Cpu }).Model;

        bool canRun = await provider.CanRunModelAsync(descriptor, ComputeBackend.Auto, CancellationToken.None);

        Assert.False(canRun);
    }

    [Fact]
    public async Task CreateSessionAsync_ResolvesAutoToGpuWhenGpuIsAvailable()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(
            TranscriptResult: null,
            SupportsGpu: true);
        var provider = new WhisperCppTranscriptionProvider(engine);
        TranscriptionSessionOptions options = CreateOptions(
            modelPath,
            backend: ComputeBackend.Auto,
            supportedBackends: new HashSet<ComputeBackend> { ComputeBackend.Cpu, ComputeBackend.Gpu });

        ITranscriptionSession session = await provider.CreateSessionAsync(options, CancellationToken.None);

        Assert.Equal(ComputeBackend.Gpu, engine.LastOptions?.Backend);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task CreateSessionAsync_ReusesLoadedInferenceSessionForMatchingOptions()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(TranscriptResult: null);
        var provider = new WhisperCppTranscriptionProvider(engine);
        TranscriptionSessionOptions options = CreateOptions(modelPath);

        ITranscriptionSession first = await provider.CreateSessionAsync(options with
        { RecognitionHints = new(["Shruti"], "Shruti") }, CancellationToken.None);
        await first.TranscribeAsync(new byte[] { 0, 64, 0, 192 }, CancellationToken.None);
        Assert.Equal("Shruti", engine.LastPrompt);
        await first.DisposeAsync();
        ITranscriptionSession second = await provider.CreateSessionAsync(options with
        { RecognitionHints = new(["OpenVINO"], "OpenVINO") }, CancellationToken.None);
        await second.TranscribeAsync(new byte[] { 0, 64, 0, 192 }, CancellationToken.None);
        Assert.Equal("OpenVINO", engine.LastPrompt);
        await second.DisposeAsync();

        Assert.Equal(1, engine.SessionCreationCount);
        Assert.Equal(0, engine.DisposeCount);

        await provider.DisposeAsync();

        Assert.Equal(1, engine.DisposeCount);
    }

    [Fact]
    public async Task TranscribeAsync_RejectsOddLengthPcm()
    {
        string modelPath = await CreateModelFileAsync();
        var provider = new WhisperCppTranscriptionProvider(new FakeEngine(TranscriptResult: null));
        ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentException>(() => session.TranscribeAsync(new byte[] { 1 }, CancellationToken.None));

        await session.DisposeAsync();
    }

    [Fact]
    public async Task TranscribeAsync_TrimsAudioToTheSessionLimit()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(TranscriptResult: null);
        var provider = new WhisperCppTranscriptionProvider(engine);
        ITranscriptionSession session = await provider.CreateSessionAsync(
            CreateOptions(modelPath, maximumAudioDuration: TimeSpan.FromMilliseconds(1)),
            CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[34], CancellationToken.None);

        Assert.Empty(result.Segments);
        Assert.Equal(16, engine.LastSamples?.Length);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task CancelAsync_PreventsTranscription()
    {
        string modelPath = await CreateModelFileAsync();
        var provider = new WhisperCppTranscriptionProvider(new FakeEngine(TranscriptResult: null));
        ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);

        await session.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.TranscribeAsync(new byte[64], CancellationToken.None));
        await session.DisposeAsync();
    }

    [Fact]
    public async Task CreateSessionAsync_DoesNotRunInferenceUntilTranscriptionIsRequested()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(new WhisperCppTranscriptionResult(
            [new WhisperCppSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), "final transcript")]));
        await using var provider = new WhisperCppTranscriptionProvider(engine);
        await using ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);
        Assert.Equal(0, engine.TranscriptionCount);
        TranscriptResult result = await session.TranscribeAsync(new byte[64], CancellationToken.None);
        Assert.Equal(1, engine.TranscriptionCount);
        Assert.Equal("final transcript", result.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" [BLANK_AUDIO]")]
    [InlineData("[BLANK_AUDIO] [BLANK_AUDIO]")]
    public async Task TranscribeAsync_DropsNonSpeechAnnotations(string text)
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new FakeEngine(new WhisperCppTranscriptionResult(
            [new WhisperCppSegment(TimeSpan.Zero, TimeSpan.FromSeconds(1), text)]));
        await using var provider = new WhisperCppTranscriptionProvider(engine);
        await using ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);
        TranscriptResult result = await session.TranscribeAsync(new byte[64], CancellationToken.None);
        Assert.Empty(result.Text);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task LiveWhisperStartsBeforeReleaseAndDoesNotRepeatTheCompletedPhrase()
    {
        var engine = new BlockingEngine(new WhisperCppTranscriptionResult(
            [new WhisperCppSegment(TimeSpan.Zero, TimeSpan.FromSeconds(2), "first phrase")]));
        await using var provider = new WhisperCppTranscriptionProvider(engine);
        await using var session = await provider.CreateSessionAsync(CreateOptions(await CreateModelFileAsync()), default);
        var live = Assert.IsAssignableFrom<IStreamingTranscriptionSession>(session);
        var input = System.Threading.Channels.Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var result = live.TranscribeStreamingAsync(input.Reader.ReadAllAsync(), default);

        input.Writer.TryWrite(Speech(7));
        input.Writer.TryWrite(new byte[32_000]);
        await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        engine.Complete();
        Assert.False(result.IsCompleted);
        input.Writer.Complete();
        Assert.Equal("first phrase", (await result).Text);
    }

    private static byte[] Speech(int seconds)
    {
        var audio = new byte[seconds * 32_000];
        for (int i = 1; i < audio.Length; i += 4) audio[i] = 64;
        return audio;
    }

    [Fact]
    public async Task DisposeAsync_WaitsForFinalInferenceBeforeReleasingItsModel()
    {
        string modelPath = await CreateModelFileAsync();
        var engine = new BlockingEngine(new WhisperCppTranscriptionResult([]));
        var provider = new WhisperCppTranscriptionProvider(engine);
        ITranscriptionSession session = await provider.CreateSessionAsync(CreateOptions(modelPath), CancellationToken.None);
        Task<TranscriptResult> completion = session.TranscribeAsync(new byte[64], CancellationToken.None);
        await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task disposal = session.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);
        Assert.False(engine.Disposed.Task.IsCompleted);
        engine.Complete();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion);
        await disposal.WaitAsync(TimeSpan.FromSeconds(2));
        await provider.DisposeAsync();
        Assert.True(engine.Disposed.Task.IsCompleted);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }

    private async Task<string> CreateModelFileAsync()
    {
        Directory.CreateDirectory(_rootPath);
        string modelPath = Path.Combine(_rootPath, "test-model.bin");
        await File.WriteAllBytesAsync(modelPath, [1]);
        return modelPath;
    }

    private static TranscriptionSessionOptions CreateOptions(
        string modelPath,
        TimeSpan? maximumAudioDuration = null,
        ComputeBackend backend = ComputeBackend.Cpu,
        IReadOnlySet<ComputeBackend>? supportedBackends = null)
    {
        return new TranscriptionSessionOptions(
            new TranscriptionModelDescriptor(
                "test-model",
                "Test model",
                "whisper.cpp",
                modelPath,
                "en",
                1,
                supportedBackends ?? new HashSet<ComputeBackend> { ComputeBackend.Cpu }),
            backend,
            "en",
            TranscriptionMode.Balanced,
            maximumAudioDuration);
    }

    private sealed class FakeEngine : IWhisperCppTranscriptionEngine
    {
        private readonly WhisperCppTranscriptionResult? _result;
        private readonly object _sync = new();

        public FakeEngine(
            WhisperCppTranscriptionResult? TranscriptResult,
            bool SupportsCpu = true,
            bool SupportsGpu = false)
        {
            _result = TranscriptResult;
            Capabilities = new WhisperCppBackendCapabilities(
                SupportsCpu,
                SupportsGpu,
                SupportsNpu: false,
                SystemInfo: "fake whisper.cpp");
        }

        public WhisperCppBackendCapabilities Capabilities { get; }

        public float[]? LastSamples { get; private set; }
        public string? LastPrompt { get; private set; }

        public WhisperCppTranscriptionSessionOptions? LastOptions { get; private set; }

        public int SessionCreationCount { get; private set; }

        public int TranscriptionCount { get; private set; }

        public int DisposeCount { get; private set; }

        public Task<IWhisperCppInferenceSession> CreateSessionAsync(
            WhisperCppTranscriptionSessionOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SessionCreationCount++;
            LastOptions = options;
            return Task.FromResult<IWhisperCppInferenceSession>(new FakeInferenceSession(this));
        }

        private sealed class FakeInferenceSession : IWhisperCppInferenceSession
        {
            private readonly FakeEngine _owner;

            public FakeInferenceSession(FakeEngine owner)
            {
                _owner = owner;
            }

            public Task<WhisperCppTranscriptionResult> TranscribeAsync(
                float[] samples,
                CancellationToken cancellationToken, string? initialPrompt = null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_owner._sync)
                {
                    _owner.LastSamples = samples;
                    _owner.LastPrompt = initialPrompt;
                    _owner.TranscriptionCount++;
                }

                return Task.FromResult(_owner._result ?? new WhisperCppTranscriptionResult([]));
            }

            public ValueTask DisposeAsync()
            {
                lock (_owner._sync)
                {
                    _owner.DisposeCount++;
                }

                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class BlockingEngine : IWhisperCppTranscriptionEngine
    {
        private readonly WhisperCppTranscriptionResult _result;
        private readonly TaskCompletionSource<WhisperCppTranscriptionResult> _completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingEngine(WhisperCppTranscriptionResult result)
        {
            _result = result;
        }

        public WhisperCppBackendCapabilities Capabilities { get; } = new(
            SupportsCpu: true,
            SupportsGpu: false,
            SupportsNpu: false,
            SystemInfo: "fake whisper.cpp");

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IWhisperCppInferenceSession> CreateSessionAsync(
            WhisperCppTranscriptionSessionOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IWhisperCppInferenceSession>(new BlockingInferenceSession(this));
        }

        public void Complete()
        {
            _completion.TrySetResult(_result);
        }

        private sealed class BlockingInferenceSession : IWhisperCppInferenceSession
        {
            private readonly BlockingEngine _owner;

            public BlockingInferenceSession(BlockingEngine owner)
            {
                _owner = owner;
            }

            public Task<WhisperCppTranscriptionResult> TranscribeAsync(
                float[] samples,
                CancellationToken cancellationToken, string? initialPrompt = null)
            {
                _owner.Started.TrySetResult();
                return _owner._completion.Task;
            }

            public ValueTask DisposeAsync()
            {
                _owner.Disposed.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }
}
