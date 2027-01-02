using Shruti.Core.TranscriptQuality;
using System.Runtime.CompilerServices;
using Shruti.Core;
using Shruti.Core.Audio;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class DictationCoordinatorTests
{
    [Fact]
    public async Task StreamingFeedsBeforeStopAndInsertsOnlyTheFinalResult()
    {
        var services = TestServices.Create();
        var stream = new StreamingSession();
        services.Transcription.Stream = stream;
        services.AudioCapture.BeforeEnd = async () =>
        {
            await stream.Received.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, services.TextInsertion.InsertCount);
        };

        var result = await services.Coordinator.RunOnceAsync(DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal("final words", services.TextInsertion.LastInsertedText);
        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, stream.Frames.ToArray());
        Assert.Equal(0, stream.TranscriptionCount);
    }

    [Fact]
    public async Task FailedStreamRetriesAllAcceptedAudioOnceAndSavesTheSameRecording()
    {
        var services = TestServices.Create();
        services.Transcription.Stream = new StreamingSession(fail: true);
        var options = CreateTranscriptionOptions() with
        {
            MaximumAudioDuration = TimeSpan.FromSeconds(3d / AudioFormat.Speech16KhzMono.SampleRateHz)
        };
        byte[]? saved = null;
        var request = DictationRequest.AutoInsert(options) with
        {
            SaveRecording = (_, audio, _) => { saved = audio.ToArray(); return "recording.wav"; }
        };

        var result = await services.Coordinator.RunOnceAsync(request, default);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, saved);
        Assert.Equal(saved, services.Transcription.LastSession?.Audio);
        Assert.NotSame(services.Transcription.Stream, services.Transcription.LastSession);
        Assert.Equal(1, services.TextInsertion.InsertCount);
    }

    [Theory]
    [InlineData(false, DictationRunOutcome.NoSpeech)]
    [InlineData(true, DictationRunOutcome.Cancelled)]
    public async Task RejectedOrCancelledStreamNeverInsertsOrRetries(bool cancel, DictationRunOutcome outcome)
    {
        using var cancellation = new CancellationTokenSource();
        var services = TestServices.Create(speechDetector: new FakeSpeechDetector(false));
        var stream = new StreamingSession();
        services.Transcription.Stream = stream;
        services.AudioCapture.BeforeEnd = async () =>
        {
            await stream.Received.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (cancel) cancellation.Cancel();
        };

        var result = await services.Coordinator.RunOnceAsync(
            DictationRequest.AutoInsert(CreateTranscriptionOptions()), cancellation.Token);

        Assert.Equal(outcome, result.Outcome);
        Assert.Same(stream, services.Transcription.LastSession);
        Assert.Equal(0, stream.TranscriptionCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.False(stream.Finalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("[NO_SPEECH]")]
    [InlineData("[BLANK_AUDIO]")]
    public async Task EmptyLiveTextForDetectedSpeechRetriesOnceWithAllAudio(string text)
    {
        var services = TestServices.Create(speechDetector: new FakeSpeechDetector(true));
        services.Transcription.Stream = new StreamingSession(text: text);
        var result = await services.Coordinator.RunOnceAsync(DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal(2, services.Transcription.Created);
        Assert.NotSame(services.Transcription.Stream, services.Transcription.LastSession);
        Assert.Equal(1, services.Transcription.LastSession?.TranscriptionCount);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, services.Transcription.LastSession?.Audio);
        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.Equal("hello from shruti", services.TextInsertion.LastInsertedText);
    }

    [Fact]
    public async Task EmptyRetryAfterDetectedSpeechReportsFailureWithoutInserting()
    {
        var services = TestServices.Create(speechDetector: new FakeSpeechDetector(true));
        services.Transcription.Stream = new StreamingSession(text: "");
        services.Transcription.BatchText = "[NO_SPEECH]";
        var result = await services.Coordinator.RunOnceAsync(DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);

        Assert.Equal(DictationRunOutcome.Failed, result.Outcome);
        Assert.Contains("Speech was detected", result.Message);
        Assert.Equal(2, services.Transcription.Created);
        Assert.Equal(1, services.Transcription.LastSession?.TranscriptionCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
    }

    private sealed class StreamingSession(bool fail = false, string text = "final words") : FakeTranscriptionSession(null), IStreamingTranscriptionSession
    {
        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<byte> Frames { get; } = [];
        public bool Finalized { get; private set; }

        public async Task<TranscriptResult> TranscribeStreamingAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
            CancellationToken cancellationToken)
        {
            await foreach (var frame in frames.WithCancellation(cancellationToken))
            {
                Frames.AddRange(frame.ToArray());
                Received.TrySetResult();
                if (fail) throw new InvalidOperationException("Decoder failure.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            Finalized = true;
            return TranscriptResult.FromText(text);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoAudioOrSilence_DoesNotTranscribeRefineOrInsert(bool captureSilence)
    {
        var pipeline = new FakeQualityPipeline(false);
        var services = TestServices.Create(quality: pipeline,
            audioFrames: captureSilence ? [new AudioFrame(new byte[32000], TimeSpan.Zero)] : []);

        DictationRunResult result = await services.Coordinator.RunOnceAsync(
            DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);

        Assert.Equal(DictationRunOutcome.NoSpeech, result.Outcome);
        Assert.Empty(result.Transcript!.Text);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.Transcription.LastSession!.TranscriptionCount);
        Assert.Equal(0, pipeline.RefineCount);
        Assert.True(pipeline.Disposed);
    }

    [Theory]
    [InlineData(false, DictationRunOutcome.NoSpeech)]
    [InlineData(true, DictationRunOutcome.Inserted)]
    public async Task SpeechDetection_ControlsWhetherRecognitionAndCleanupRun(bool hasSpeech, DictationRunOutcome outcome)
    {
        var pipeline = new FakeQualityPipeline(false);
        var detector = new FakeSpeechDetector(hasSpeech);
        var services = TestServices.Create(quality: pipeline, speechDetector: detector);

        var result = await services.Coordinator.RunOnceAsync(DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(1, detector.Calls);
        Assert.Equal(hasSpeech ? 1 : 0, services.Transcription.LastSession!.TranscriptionCount);
        Assert.Equal(hasSpeech ? 1 : 0, pipeline.RefineCount);
        Assert.Equal(hasSpeech ? 1 : 0, services.TextInsertion.InsertCount);
    }

    [Fact]
    public async Task SpeechDetectionFailure_DoesNotTranscribeOrInsert()
    {
        var services = TestServices.Create(speechDetector: new FakeSpeechDetector(false, fail: true));
        var result = await services.Coordinator.RunOnceAsync(DictationRequest.AutoInsert(CreateTranscriptionOptions()), default);
        Assert.Equal(DictationRunOutcome.Failed, result.Outcome);
        Assert.Equal(0, services.Transcription.LastSession!.TranscriptionCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
    }

    private sealed class FakeSpeechDetector(bool speech, bool fail = false) : ISpeechActivityDetector
    {
        public int Calls { get; private set; }
        public Task<bool> ContainsSpeechAsync(ReadOnlyMemory<byte> audio, CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(8, audio.Length);
            return fail ? throw new InvalidOperationException("fixture detection failure") : Task.FromResult(speech);
        }
    }

    [Fact]
    public async Task AutoInsert_RunCompletesAndInsertsTranscript()
    {
        var services = TestServices.Create();
        var request = DictationRequest.AutoInsert(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.True(result.Inserted);
        Assert.Equal("hello from shruti", result.Transcript?.Text);
        Assert.Equal("hello from shruti", services.TextInsertion.LastInsertedText);
        Assert.Equal(1, services.TargetFocus.CaptureCount);
        Assert.Equal(1, services.TargetFocus.RestoreCount);
        Assert.Equal(1, services.AudioCapture.StartCount);
        Assert.Equal(1, services.TextInsertion.InspectCount);
        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.Equal(1, services.Transcription.LastSession?.TranscriptionCount);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, services.Transcription.LastSession?.Audio);
    }

    [Fact]
    public async Task AudioLimit_FinalizesCapturedAudioInsteadOfFailingTheRun()
    {
        var services = TestServices.Create();
        TimeSpan limit = TimeSpan.FromSeconds(3d / AudioFormat.Speech16KhzMono.SampleRateHz);
        var options = CreateTranscriptionOptions() with { MaximumAudioDuration = limit };
        byte[]? savedAudio = null;
        var request = DictationRequest.AutoInsert(options) with
        {
            SaveRecording = (id, audio, _) => { savedAudio = audio.ToArray(); return $"Dictation-{id:N}.wav"; }
        };

        DictationRunResult result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, services.Transcription.LastSession?.Audio);
        Assert.Equal(services.Transcription.LastSession?.Audio, savedAudio);
        Assert.Equal(limit, result.AudioDuration);
        Assert.Equal(1, services.AudioCapture.LastSession?.StopCount);
        Assert.DoesNotContain(result.StatusHistory, status => status.State == DictationSessionState.Failed);
        Assert.Contains(
            result.StatusHistory,
            status => status.Message == "Recording limit reached; finalizing captured audio");
    }

    [Fact]
    public async Task Transcription_StartsAfterCaptureStopsAndReportsFinalText()
    {
        var services = TestServices.Create();
        services.Transcription.OnTranscribe = () => Assert.Equal(1, services.AudioCapture.LastSession?.StopCount);
        var finalTranscriptProgress = new RecordingProgress<string>();
        var request = new DictationRequest(
            CreateTranscriptionOptions(),
            finalTranscriptProgress: finalTranscriptProgress);

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal("hello from shruti", Assert.Single(finalTranscriptProgress.Values));
    }

    [Fact]
    public async Task PreviewFirst_RunCompletesWithoutInsertionAndRequiresPreview()
    {
        var services = TestServices.Create();
        var request = DictationRequest.PreviewFirst(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.PreviewRequired, result.Outcome);
        Assert.True(result.RequiresPreview);
        Assert.Equal("hello from shruti", result.Transcript?.Text);
        Assert.Equal(0, services.TextInsertion.InspectCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);
    }

    [Fact]
    public async Task CopyOnly_RunCompletesWithoutInsertion()
    {
        var services = TestServices.Create();
        var request = DictationRequest.CopyOnly(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.CopyOnly, result.Outcome);
        Assert.True(result.ShouldCopyToClipboard);
        Assert.Equal("hello from shruti", result.Transcript?.Text);
        Assert.Equal(0, services.TextInsertion.InspectCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);
    }

    [Fact]
    public async Task Cancellation_DoesNotInsertText()
    {
        using var cancellation = new CancellationTokenSource();
        var services = TestServices.Create(onComplete: () => cancellation.Cancel());
        var request = DictationRequest.AutoInsert(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, cancellation.Token);

        Assert.Equal(DictationRunOutcome.Cancelled, result.Outcome);
        Assert.True(result.IsCancelled);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TextInsertion.InspectCount);
        Assert.Equal(1, services.Transcription.LastSession?.CancelCount);
        Assert.Contains(
            result.StatusHistory,
            status => status.State == DictationSessionState.Cancelled);
    }

    [Fact]
    public async Task UnsupportedInsertionCapability_RequiresPreview()
    {
        var services = TestServices.Create(
            capability: new TextInsertionCapability(
                TextInsertionCapabilityOutcome.Unsupported,
                TextInsertionMethod.None,
                "Target does not support safe insertion."));
        var request = DictationRequest.AutoInsert(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.PreviewRequired, result.Outcome);
        Assert.True(result.RequiresPreview);
        Assert.Equal("Target does not support safe insertion.", result.Message);
        Assert.Equal(1, services.TextInsertion.InspectCount);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);
    }

    [Fact]
    public async Task InsertFinalizedTranscriptAsync_RestoresTargetAndInsertsEditedPreview()
    {
        var services = TestServices.Create();

        var result = await services.Coordinator.InsertFinalizedTranscriptAsync(
            services.Target,
            TranscriptResult.FromText("edited preview text"),
            new TextInsertionOptions(AllowReplacingSelection: true),
            statusProgress: null,
            CancellationToken.None);

        Assert.Equal(DictationRunOutcome.Inserted, result.Outcome);
        Assert.Equal("edited preview text", services.TextInsertion.LastInsertedText);
        Assert.Equal(1, services.TargetFocus.RestoreCount);
        Assert.Equal(1, services.TextInsertion.InspectCount);
        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.Contains(result.StatusHistory, status => status.State == DictationSessionState.InsertingText);
    }

    [Fact]
    public async Task ClipboardPasteSubmission_CompletesAsPreviewRecoveryWorkflow()
    {
        var services = TestServices.Create(
            capability: new TextInsertionCapability(
                TextInsertionCapabilityOutcome.ClipboardFallbackOnly,
                TextInsertionMethod.ClipboardPaste,
                "This target is more reliable with clipboard paste than direct text input."),
            insertionResult: new TextInsertionResult(
                Inserted: false,
                TextInsertionMethod.ClipboardPaste,
                "Clipboard paste was submitted but cannot be confirmed.",
                Submitted: true));
        var request = DictationRequest.AutoInsert(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        Assert.Equal(DictationRunOutcome.PreviewRequired, result.Outcome);
        Assert.True(result.RequiresPreview);
        Assert.False(result.Inserted);
        Assert.False(result.InsertionResult?.Inserted);
        Assert.True(result.InsertionResult?.Submitted);
        Assert.Equal("Clipboard paste was submitted but cannot be confirmed.", result.Message);
        Assert.Equal(1, services.TargetFocus.RestoreCount);
        Assert.Equal(1, services.TextInsertion.InsertCount);
    }

    [Fact]
    public async Task StatusHistory_FollowsExpectedCoreStates()
    {
        var services = TestServices.Create();
        var request = DictationRequest.AutoInsert(CreateTranscriptionOptions());

        var result = await services.Coordinator.RunOnceAsync(request, CancellationToken.None);

        var states = result.StatusHistory.Select(status => status.State).ToArray();
        Assert.Equal(
            [
                DictationSessionState.RequestingMicrophone,
                DictationSessionState.Recording,
                DictationSessionState.TranscribingFinalAudio,
                DictationSessionState.InsertingText,
                DictationSessionState.Complete
            ],
            states);
    }

    private static TranscriptionSessionOptions CreateTranscriptionOptions()
    {
        var model = new TranscriptionModelDescriptor(
            "mock",
            "Mock model",
            "mock-provider",
            "mock.gguf",
            "en",
            1024,
            new HashSet<ComputeBackend> { ComputeBackend.Cpu });

        return new TranscriptionSessionOptions(
            model,
            ComputeBackend.Cpu,
            "en",
            TranscriptionMode.Balanced);
    }

    [Fact]
    public async Task RefinementFailure_InsertsRawAndStillSucceeds()
    {
        var pipeline = new FakeQualityPipeline(throwRefinement: true);
        var services = TestServices.Create(quality: pipeline);
        var result = await services.Coordinator.RunOnceAsync(new DictationRequest(CreateTranscriptionOptions()), default);
        Assert.True(result.Inserted);
        Assert.True(result.RefinedTranscript!.UsedRawFallback);
        Assert.Equal("hello from shruti", result.Transcript!.Text);
        Assert.True(pipeline.Disposed);
    }

    [Fact]
    public async Task Refinement_ReturnsRawAndFinalAndReportsRefiningState()
    {
        var pipeline = new FakeQualityPipeline(throwRefinement: false);
        var services = TestServices.Create(quality: pipeline);
        var result = await services.Coordinator.RunOnceAsync(new DictationRequest(CreateTranscriptionOptions()), default);
        Assert.True(result.Inserted);
        Assert.Equal("hello from shruti", result.RefinedTranscript!.Raw.Text);
        Assert.Equal("Hello from Shruti.", result.Transcript!.Text);
        Assert.Contains(result.StatusHistory, status => status.State == DictationSessionState.RefiningTranscript);
        Assert.True(pipeline.Disposed);
    }

    [Fact]
    public async Task RefinementTimeout_InsertsRawAndDisposesSession()
    {
        var pipeline = new FakeQualityPipeline(false, neverFinish: true);
        var services = TestServices.Create(quality: pipeline);
        var result = await services.Coordinator.RunOnceAsync(new DictationRequest(CreateTranscriptionOptions(),
            qualitySettings: new() { RefinementTimeout = TimeSpan.FromMilliseconds(30) }), default);
        Assert.True(result.Inserted);
        Assert.True(result.RefinedTranscript!.UsedRawFallback);
        Assert.True(pipeline.Disposed);
    }

    private sealed class FakeQualityPipeline(bool throwRefinement, bool neverFinish = false) : ITranscriptQualityPipeline, ITranscriptQualitySession
    {
        public bool Disposed { get; private set; }
        public int RefineCount { get; private set; }
        public RecognitionHints RecognitionHints => RecognitionHints.Empty;
        public Task<ITranscriptQualitySession> BeginAsync(FocusTarget? target, TranscriptQualitySettings settings, CancellationToken token)
            => Task.FromResult<ITranscriptQualitySession>(this);
        public Task<RefinedTranscript> RefineAsync(TranscriptResult raw, CancellationToken token)
        {
            RefineCount++;
            return neverFinish ? new TaskCompletionSource<RefinedTranscript>().Task
                : throwRefinement ? throw new InvalidOperationException("fixture failure")
                : Task.FromResult(new RefinedTranscript(raw, "Hello from Shruti.", [], false));
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class TestServices
    {
        private TestServices(
            FakeTargetFocusService targetFocus,
            FakeAudioCaptureService audioCapture,
            FakeTextInsertionService textInsertion,
            FakeTranscriptionProvider transcription, ITranscriptQualityPipeline? quality = null,
            ISpeechActivityDetector? speechDetector = null)
        {
            TargetFocus = targetFocus;
            AudioCapture = audioCapture;
            TextInsertion = textInsertion;
            Transcription = transcription;
            Coordinator = new DictationCoordinator(
                targetFocus,
                audioCapture,
                textInsertion,
                transcription, quality, speechDetector);
        }

        public DictationCoordinator Coordinator { get; }

        public FakeTargetFocusService TargetFocus { get; }

        public FakeAudioCaptureService AudioCapture { get; }

        public FakeTextInsertionService TextInsertion { get; }

        public FakeTranscriptionProvider Transcription { get; }

        public FocusTarget Target => TargetFocus.Target;

        public static TestServices Create(
            TextInsertionCapability? capability = null,
            TextInsertionResult? insertionResult = null,
            Action? onComplete = null,
            ITranscriptQualityPipeline? quality = null,
            IReadOnlyList<AudioFrame>? audioFrames = null,
            ISpeechActivityDetector? speechDetector = null)
        {
            var targetFocus = new FakeTargetFocusService();
            var audioCapture = new FakeAudioCaptureService(audioFrames ??
            [
                new AudioFrame(new byte[] { 1, 2, 3, 4 }, TimeSpan.Zero),
                new AudioFrame(new byte[] { 5, 6, 7, 8 }, TimeSpan.FromMilliseconds(10))
            ]);
            var textInsertion = new FakeTextInsertionService(
                capability ?? new TextInsertionCapability(
                    TextInsertionCapabilityOutcome.DirectInputAvailable,
                    TextInsertionMethod.DirectInput),
                insertionResult ?? new TextInsertionResult(
                    Inserted: true,
                    TextInsertionMethod.DirectInput));
            var transcription = new FakeTranscriptionProvider { OnTranscribe = onComplete };

            return new TestServices(
                targetFocus,
                audioCapture,
                textInsertion,
                transcription, quality, speechDetector);
        }
    }

    private sealed class FakeTargetFocusService : ITargetFocusService
    {
        private static readonly FocusTarget CapturedTarget = new(
            WindowHandle: new IntPtr(42),
            ProcessId: 100,
            ProcessName: "notepad",
            WindowTitle: "Untitled - Notepad",
            AutomationElementId: "edit",
            IsEditable: true,
            HasSelectedText: false);

        public FocusTarget Target => CapturedTarget;

        public int CaptureCount { get; private set; }

        public int RestoreCount { get; private set; }

        public Task<FocusTarget?> CaptureCurrentTargetAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CaptureCount++;
            return Task.FromResult<FocusTarget?>(CapturedTarget);
        }

        public Task<FocusRestoreResult> RestoreAsync(
            FocusTarget target,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RestoreCount++;
            return Task.FromResult(new FocusRestoreResult(Restored: true));
        }
    }

    private sealed class FakeAudioCaptureService : IAudioCaptureService
    {
        private readonly IReadOnlyList<AudioFrame> _frames;

        public FakeAudioCaptureService(IReadOnlyList<AudioFrame> frames)
        {
            _frames = frames;
        }

        public Func<Task>? BeforeEnd { get; set; }

        public int StartCount { get; private set; }

        public AudioFormat? RequestedOutputFormat { get; private set; }

        public FakeAudioCaptureSession? LastSession { get; private set; }

        public Task<IReadOnlyList<AudioInputDevice>> ListInputDevicesAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<AudioInputDevice> devices =
            [
                new AudioInputDevice("default", "Default microphone", IsDefault: true)
            ];

            return Task.FromResult(devices);
        }

        public Task<IAudioCaptureSession> StartAsync(
            AudioCaptureOptions options,
            AudioFormat outputFormat,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StartCount++;
            RequestedOutputFormat = outputFormat;
            LastSession = new FakeAudioCaptureSession(_frames) { BeforeEnd = BeforeEnd };
            return Task.FromResult<IAudioCaptureSession>(LastSession);
        }
    }

    private sealed class FakeAudioCaptureSession : IAudioCaptureSession
    {
        private readonly IReadOnlyList<AudioFrame> _frames;

        public FakeAudioCaptureSession(IReadOnlyList<AudioFrame> frames)
        {
            _frames = frames;
        }

        public IAsyncEnumerable<AudioFrame> Frames => EnumerateFrames();

        public IAsyncEnumerable<AudioLevelFrame> Levels => EnumerateLevels();

        public Func<Task>? BeforeEnd { get; init; }

        public int StopCount { get; private set; }

        public Task PauseAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task ResumeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            StopCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        private async IAsyncEnumerable<AudioFrame> EnumerateFrames(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var frame in _frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return frame;
            }
            if (BeforeEnd is not null) await BeforeEnd();
        }

        private static async IAsyncEnumerable<AudioLevelFrame> EnumerateLevels(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class FakeTextInsertionService : ITextInsertionService
    {
        private readonly TextInsertionCapability _capability;
        private readonly TextInsertionResult _result;

        public FakeTextInsertionService(
            TextInsertionCapability capability,
            TextInsertionResult result)
        {
            _capability = capability;
            _result = result;
        }

        public int InspectCount { get; private set; }

        public int InsertCount { get; private set; }

        public string? LastInsertedText { get; private set; }

        public Task<TextInsertionCapability> InspectAsync(
            FocusTarget target,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InspectCount++;
            return Task.FromResult(_capability);
        }

        public Task<TextInsertionResult> InsertAsync(
            FocusTarget target,
            string text,
            TextInsertionOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InsertCount++;
            LastInsertedText = text;
            return Task.FromResult(_result);
        }
    }

    private sealed class FakeTranscriptionProvider : ITranscriptionProvider
    {
        public StreamingSession? Stream { get; set; }
        public string BatchText { get; set; } = "hello from shruti";
        public int Created { get; private set; }

        public Action? OnTranscribe { get; set; }

        public string Id => "mock-provider";

        public string DisplayName => "Mock provider";

        public FakeTranscriptionSession? LastSession { get; private set; }

        public Task<IReadOnlyList<EngineCapability>> ProbeAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<EngineCapability> capabilities =
            [
                new EngineCapability(
                    Id,
                    DisplayName,
                    ComputeBackend.Cpu,
                    "Mock CPU",
                    SupportsTimestamps: true,
                    SupportsLanguageDetection: false,
                    Warnings: [])
            ];

            return Task.FromResult(capabilities);
        }

        public Task<bool> CanRunModelAsync(
            TranscriptionModelDescriptor model,
            ComputeBackend requestedBackend,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(true);
        }

        public Task<ITranscriptionSession> CreateSessionAsync(
            TranscriptionSessionOptions options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Created++;
            LastSession = LastSession is null && Stream is not null ? Stream : new FakeTranscriptionSession(OnTranscribe, BatchText);
            return Task.FromResult<ITranscriptionSession>(LastSession);
        }
    }

    private class FakeTranscriptionSession(Action? onTranscribe, string text = "hello from shruti") : ITranscriptionSession
    {
        public AudioFormat RequiredInputFormat => AudioFormat.Speech16KhzMono;

        public byte[]? Audio { get; private set; }
        public int CancelCount { get; private set; }
        public int TranscriptionCount { get; private set; }

        public Task<TranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TranscriptionCount++;
            Audio = pcmAudio.ToArray();
            onTranscribe?.Invoke();
            return Task.FromResult(TranscriptResult.FromText(text));
        }

        public Task CancelAsync()
        {
            CancelCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        private readonly object _sync = new();
        private readonly List<T> _values = [];

        public IReadOnlyList<T> Values
        {
            get
            {
                lock (_sync)
                {
                    return _values.ToArray();
                }
            }
        }

        public void Report(T value)
        {
            lock (_sync)
            {
                _values.Add(value);
            }
        }
    }
}
