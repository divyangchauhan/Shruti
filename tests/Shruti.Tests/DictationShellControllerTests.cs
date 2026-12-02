using Shruti.Workflow.Dictation;
using Shruti.Core;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class DictationShellControllerTests
{
    [Fact]
    public async Task FinishingRunKeepsProcessingUntilHistoryAndOutcomeAreReady()
    {
        var services = MockDictationAppServices.Create();
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new DictationShellController(
            new DictationCoordinator(services.TargetFocus, services.AudioCapture, services.TextInsertion, services.Transcription),
            services.AudioCapture, services.Clipboard, saveHistory: async _ =>
            {
                saving.SetResult();
                await release.Task;
            });

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        Task completion = controller.StopAsync();
        try
        {
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(controller.State.IsRunning);
            Assert.False(controller.State.CanStop);
            Assert.Null(controller.State.LastOutcome);
        }
        finally
        {
            release.SetResult();
            await completion;
        }
        Assert.False(controller.State.IsRunning);
        Assert.Equal(DictationRunOutcome.Inserted, controller.State.LastOutcome);
    }

    [Fact]
    public async Task CompletedFailureKeepsTheOperationThatFailed()
    {
        var services = MockDictationAppServices.Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Transcription.CompleteGate = gate;
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        gate.SetException(new InvalidOperationException("Sample speech provider failed."));
        await controller.StopAsync();

        Assert.Equal(DictationRunOutcome.Failed, controller.State.LastOutcome);
        Assert.Equal(DictationSessionState.TranscribingFinalAudio, controller.State.FailedOperation);
    }

    [Fact]
    public async Task TrainingSampleRetainsOnlyThatRunAndRequiresPreview()
    {
        var services = MockDictationAppServices.Create();
        var saved = new List<Guid>();
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture,
            services.Clipboard, saveRecording: (id, _, _) => { saved.Add(id); return $"Dictation-{id:N}.wav"; });
        await controller.StartTrainingSampleAsync();
        await controller.StopAsync();
        Assert.Equal(controller.LastResult!.Id, Assert.Single(saved));
        Assert.True(controller.LastResult.RequiresPreview);
        Assert.False(controller.KeepRecordings);
        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        await controller.StopAsync();
        Assert.Single(saved);
    }

    [Fact]
    public async Task AudioRetention_WritesLocalWaveOnlyForOptedInCompletedRecordings()
    {
        var services = MockDictationAppServices.Create();
        var folder = Directory.CreateTempSubdirectory("shruti-audio-");
        var writer = new Shruti.Audio.Windows.DictationRecordingWriter(folder.FullName);
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture,
            services.Clipboard, saveRecording: writer.Save);
        try
        {
            await controller.StartAsync(DictationInsertionMode.CopyOnly);
            await controller.StopAsync();
            Assert.Empty(folder.GetFiles());

            controller.KeepRecordings = true;
            await controller.StartAsync(DictationInsertionMode.CopyOnly);
            await controller.CancelAsync();
            Assert.Empty(folder.GetFiles());

            await controller.StartAsync(DictationInsertionMode.CopyOnly);
            await controller.StopAsync();
            string file = Assert.Single(folder.GetFiles("*.wav")).FullName;
            Assert.Equal($"Dictation-{controller.LastResult!.Id:N}.wav", Path.GetFileName(file));
            Assert.Equal(Path.GetFileName(file), controller.LastResult.RecordingFileName);
            using (var audio = new NAudio.Wave.WaveFileReader(file))
            {
                Assert.Equal(16000, audio.WaveFormat.SampleRate);
                Assert.Equal(16, audio.WaveFormat.BitsPerSample);
                Assert.Equal(1, audio.WaveFormat.Channels);
                Assert.True(audio.Length > 0);
            }

            controller.KeepRecordings = false;
            await controller.StartAsync(DictationInsertionMode.CopyOnly);
            await controller.StopAsync();
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AudioSaveFailure_PreservesTranscriptionOutcome()
    {
        var services = MockDictationAppServices.Create();
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture,
            services.Clipboard, saveRecording: (_, _, _) => throw new IOException("Disk full"))
        { KeepRecordings = true };
        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        await controller.StopAsync();
        Assert.Equal(DictationRunOutcome.CopyOnly, controller.LastResult?.Outcome);
        Assert.True(controller.LastResult?.RecordingSaveFailed);
    }

    [Fact]
    public async Task UseOriginal_KeepsRawForPreviewInsertionAndClearsItOnNextRun()
    {
        var services = MockDictationAppServices.Create();
        var coordinator = new DictationCoordinator(services.TargetFocus, services.AudioCapture,
            services.TextInsertion, services.Transcription, new PreviewQuality());
        var controller = new DictationShellController(coordinator, services.AudioCapture, services.Clipboard);
        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        string raw = controller.State.RawTranscript;
        Assert.True(controller.State.CanUseRawTranscript);
        controller.UseRawTranscript();
        Assert.Equal(raw, controller.State.TranscriptPreview);
        Assert.False(controller.State.CanUseRawTranscript);
        await controller.InsertPreviewAsync(raw, allowReplacingSelection: false);
        Assert.Equal(raw, services.TextInsertion.LastInsertedText);
        Assert.Equal(raw, controller.State.RawTranscript);
        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        Assert.Empty(controller.State.RawTranscript);
        Assert.Null(controller.LastResult);
        await controller.CancelAsync();
    }

    private sealed class PreviewQuality : ITranscriptQualityPipeline, ITranscriptQualitySession
    {
        public RecognitionHints RecognitionHints => RecognitionHints.Empty;
        public Task<ITranscriptQualitySession> BeginAsync(FocusTarget? target, TranscriptQualitySettings settings, CancellationToken token)
            => Task.FromResult<ITranscriptQualitySession>(this);
        public Task<RefinedTranscript> RefineAsync(TranscriptResult raw, CancellationToken token)
            => Task.FromResult(new RefinedTranscript(raw, "Cleaned preview.", [new("fixture", 0, raw.Text.Length, "Cleaned preview.")], false));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("", DictationInsertionMode.AutoInsert)]
    [InlineData(" \r\n ", DictationInsertionMode.AutoInsert)]
    [InlineData(" [BLANK_AUDIO]", DictationInsertionMode.AutoInsert)]
    [InlineData("[BLANK_AUDIO] [BLANK_AUDIO]", DictationInsertionMode.CopyOnly)]
    [InlineData("[NO_SPEECH]", DictationInsertionMode.PreviewFirst)]
    public async Task NoSpeech_DoesNotInsertRestoreFocusCopyOrOfferPreview(string text, DictationInsertionMode mode)
    {
        var services = MockDictationAppServices.Create();
        services.Transcription.ResultText = text;
        await services.Clipboard.CopyTextAsync("original clipboard", CancellationToken.None);
        var controller = services.CreateShellController();
        await controller.StartAsync(mode);
        await controller.StopAsync();
        Assert.Equal(DictationRunOutcome.NoSpeech, controller.LastResult?.Outcome);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);
        Assert.Equal("original clipboard", services.Clipboard.LastCopiedText);
        Assert.Empty(controller.State.TranscriptPreview);
        Assert.False(controller.State.CanCopy);
        Assert.False(controller.State.CanInsertPreview);
        Assert.DoesNotContain(controller.LastResult!.StatusHistory, item => item.State == DictationSessionState.InsertingText);
    }

    [Fact]
    public async Task StartAsync_CompletesAfterAudioCaptureSessionStarts()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);

        Assert.Equal(1, services.AudioCapture.StartCount);
        Assert.True(controller.State.IsRunning);

        await controller.StopAsync();
    }

    [Fact]
    public async Task AutoInsert_StopCompletesAndInsertsMockTranscript()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await controller.StopAsync();

        Assert.Equal(DictationSessionState.Complete, controller.State.SessionState);
        Assert.Equal(DictationRunOutcome.Inserted, controller.LastResult?.Outcome);
        Assert.Equal("hello from the Shruti mock dictation loop", controller.State.TranscriptPreview);
        Assert.Equal(controller.State.TranscriptPreview, services.TextInsertion.LastInsertedText);
        Assert.Equal(1, services.TargetFocus.CaptureCount);
        Assert.Equal(1, services.TargetFocus.RestoreCount);
        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.False(controller.State.IsRunning);
        Assert.True(controller.State.CanCopy);
    }

    [Fact]
    public async Task Recording_DoesNotShowTranscript()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await WaitForStateAsync(
            controller,
            state => state.SessionState == DictationSessionState.Recording);

        Assert.Equal(DictationSessionState.Recording, controller.State.SessionState);
        Assert.Empty(controller.State.TranscriptPreview);
        Assert.Equal(0, services.TextInsertion.InsertCount);

        await controller.CancelAsync();
    }

    [Fact]
    public async Task Finalization_ShowsProcessingUntilTranscriptionFinishes()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Transcription.CompleteGate = completion;

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        Task stopping = controller.StopAsync();
        await WaitForStateAsync(
            controller,
            state => state.SessionState == DictationSessionState.TranscribingFinalAudio);

        Assert.Empty(controller.State.TranscriptPreview);

        Assert.Equal(DictationSessionState.TranscribingFinalAudio, controller.State.SessionState);
        Assert.Equal("Transcribing final audio", controller.State.StatusText);

        completion.SetResult();
        await stopping;
    }

    [Fact]
    public async Task CompletedTranscript_UpdatesPreviewBeforeInsertionCompletes()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();
        var insertionCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.TextInsertion.InsertCompletion = insertionCompletion;

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        Task stopping = controller.StopAsync();
        await WaitForStateAsync(
            controller,
            state => state.SessionState == DictationSessionState.InsertingText &&
                services.TextInsertion.InsertCount == 1);

        Assert.Equal("hello from the Shruti mock dictation loop", controller.State.TranscriptPreview);
        Assert.Equal(controller.State.TranscriptPreview, services.TextInsertion.LastInsertedText);

        insertionCompletion.SetResult();
        await stopping;
    }

    [Fact]
    public async Task PreviewFirst_StopLeavesTranscriptWithoutInsertion()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();

        Assert.Equal(DictationRunOutcome.PreviewRequired, controller.LastResult?.Outcome);
        Assert.Equal("hello from the Shruti mock dictation loop", controller.State.TranscriptPreview);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);

        bool copied = await controller.CopyTranscriptAsync();

        Assert.True(copied);
        Assert.Equal(controller.State.TranscriptPreview, services.Clipboard.LastCopiedText);
    }

    [Fact]
    public async Task CopyPreviewTextAsync_CopiesTheEditedDraft()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();
        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();

        Assert.True(await controller.CopyPreviewTextAsync("Edited before copying."));
        Assert.Equal("Edited before copying.", services.Clipboard.LastCopiedText);
        Assert.Equal("Edited before copying.", controller.State.TranscriptPreview);
    }

    [Fact]
    public async Task CopyTranscriptAsync_WhenClipboardWriteFailsLeavesRecoverableState()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        services.Clipboard.CopyException = new InvalidOperationException("Clipboard is busy.");

        bool copied = await controller.CopyTranscriptAsync();

        Assert.False(copied);
        Assert.Equal("Copy failed", controller.State.StatusText);
        Assert.Equal("Clipboard is busy.", controller.State.ErrorText);
        Assert.True(controller.State.CanCopy);
        Assert.Null(services.Clipboard.LastCopiedText);
    }

    [Fact]
    public async Task PreviewFirst_InsertPreviewInsertsEditedTranscript()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();

        Assert.True(controller.State.CanInsertPreview);

        await controller.InsertPreviewAsync("edited preview text", allowReplacingSelection: true);

        Assert.Equal(DictationRunOutcome.Inserted, controller.LastResult?.Outcome);
        Assert.Equal("edited preview text", controller.State.TranscriptPreview);
        Assert.Equal("edited preview text", services.TextInsertion.LastInsertedText);
        Assert.True(services.TextInsertion.LastOptions?.AllowReplacingSelection);
        Assert.False(controller.State.CanInsertPreview);
    }

    [Fact]
    public async Task SubmittedClipboardPaste_DoesNotEnableDuplicatePreviewInsertion()
    {
        var services = MockDictationAppServices.Create();
        services.TextInsertion.Capability = new TextInsertionCapability(
            TextInsertionCapabilityOutcome.ClipboardFallbackOnly,
            TextInsertionMethod.ClipboardPaste,
            "Clipboard paste is required for this target.");
        services.TextInsertion.Result = new TextInsertionResult(
            Inserted: false,
            TextInsertionMethod.ClipboardPaste,
            "Clipboard paste was submitted but cannot be confirmed.",
            Submitted: true);
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await controller.StopAsync();

        Assert.Equal(DictationRunOutcome.PreviewRequired, controller.LastResult?.Outcome);
        Assert.True(controller.LastResult?.InsertionResult?.Submitted);
        Assert.False(controller.State.CanInsertPreview);

        await controller.InsertPreviewAsync("edited preview text", allowReplacingSelection: true);

        Assert.Equal(1, services.TextInsertion.InsertCount);
        Assert.Equal("No transcript is ready for insertion.", controller.State.UserMessage);
    }

    [Fact]
    public async Task PreviewFirst_EmptyPreviewIsNotInserted()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        await controller.InsertPreviewAsync("   ", allowReplacingSelection: false);

        Assert.Equal(DictationRunOutcome.PreviewRequired, controller.LastResult?.Outcome);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.True(controller.State.CanInsertPreview);
        Assert.Equal("Transcript is empty", controller.State.StatusText);
    }

    [Fact]
    public async Task PreviewFirst_InsertPreviewDoesNotEnableCancellationWithoutAnActiveRun()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();
        var insertionCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.TextInsertion.InsertCompletion = insertionCompletion;

        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        Task insertion = controller.InsertPreviewAsync("edited preview text", allowReplacingSelection: false);
        await WaitForStateAsync(
            controller,
            state => state.SessionState == DictationSessionState.InsertingText);

        Assert.False(controller.State.CanCancel);

        insertionCompletion.SetResult();
        await insertion;
    }

    [Fact]
    public async Task CopyOnly_StopCopiesTranscriptWithoutInsertion()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        await controller.StopAsync();

        Assert.Equal(DictationRunOutcome.CopyOnly, controller.LastResult?.Outcome);
        Assert.Equal("hello from the Shruti mock dictation loop", services.Clipboard.LastCopiedText);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.Equal(0, services.TargetFocus.RestoreCount);
        Assert.True(controller.State.CanCopy);
    }

    [Fact]
    public async Task CopyOnly_WhenClipboardIsBusySavesHistoryAndAllowsRecovery()
    {
        var services = MockDictationAppServices.Create();
        DictationRunResult? saved = null;
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture, services.Clipboard,
            saveHistory: result => { saved = result; return Task.CompletedTask; });
        services.Clipboard.CopyException = new InvalidOperationException("Clipboard is busy.");
        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        await controller.StopAsync();
        Assert.Equal(DictationRunOutcome.Failed, controller.State.LastOutcome);
        Assert.True(controller.State.CanCopy);
        Assert.Equal(saved!.Transcript!.Text, controller.State.TranscriptPreview);
        services.Clipboard.CopyException = null;
        Assert.True(await controller.CopyTranscriptAsync());
        Assert.Equal(DictationRunOutcome.CopyOnly, controller.State.LastOutcome);
        Assert.Null(controller.State.ErrorText);
    }

    [Fact]
    public async Task Cancel_DoesNotInsertOrCopyTranscript()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await controller.CancelAsync();

        Assert.Equal(DictationRunOutcome.Cancelled, controller.LastResult?.Outcome);
        Assert.Equal(DictationSessionState.Cancelled, controller.State.SessionState);
        Assert.Equal(string.Empty, controller.State.TranscriptPreview);
        Assert.Null(services.Clipboard.LastCopiedText);
        Assert.Equal(0, services.TextInsertion.InsertCount);
        Assert.False(controller.State.IsRunning);
    }

    [Fact]
    public async Task ConcurrentCancellationAndNaturalCompletion_DoNotRaceTheActiveRunLifetime()
    {
        var services = MockDictationAppServices.Create();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.Transcription.CompleteGate = completion;
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        Task stopping = controller.StopAsync();
        await WaitForStateAsync(
            controller,
            state => state.SessionState == DictationSessionState.TranscribingFinalAudio);

        Task[] cancellations = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(controller.CancelAsync))
            .ToArray();
        completion.TrySetResult();

        await Task.WhenAll(cancellations.Append(stopping));

        Assert.False(controller.State.IsRunning);
        Assert.True(controller.State.CanStart);
    }

    [Fact]
    public async Task Retry_StartsAnotherMockRunWithSelectedMode()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        controller.SetInsertionMode(DictationInsertionMode.PreviewFirst);
        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        await controller.RetryAsync();
        await controller.StopAsync();

        Assert.Equal(2, services.AudioCapture.StartCount);
        Assert.Equal(DictationInsertionMode.PreviewFirst, controller.State.InsertionMode);
        Assert.Equal(0, services.TextInsertion.InsertCount);
    }

    [Fact]
    public async Task Pause_TogglesMockRecordingStateAndStillCompletes()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await WaitForStateAsync(controller, state => state.SessionState == DictationSessionState.Recording);

        await controller.PauseAsync();

        Assert.Equal(DictationSessionState.Paused, controller.State.SessionState);
        Assert.True(controller.State.IsPaused);
        Assert.True(controller.State.CanPause);
        Assert.Equal(1, services.AudioCapture.PauseCount);

        await controller.PauseAsync();

        Assert.Equal(DictationSessionState.Recording, controller.State.SessionState);
        Assert.False(controller.State.IsPaused);
        Assert.True(controller.State.CanPause);
        Assert.Equal(1, services.AudioCapture.ResumeCount);

        await controller.StopAsync();

        Assert.Equal(DictationRunOutcome.Inserted, controller.LastResult?.Outcome);
        Assert.Equal("hello from the Shruti mock dictation loop", services.TextInsertion.LastInsertedText);
    }

    [Fact]
    public async Task SetInsertionMode_WhileRunningKeepsActiveRunMode()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        controller.SetInsertionMode(DictationInsertionMode.AutoInsert);
        await controller.StopAsync();

        Assert.Equal(DictationInsertionMode.CopyOnly, controller.State.InsertionMode);
        Assert.Equal(DictationRunOutcome.CopyOnly, controller.LastResult?.Outcome);
        Assert.Equal(0, services.TextInsertion.InsertCount);
    }

    [Fact]
    public async Task SetAudioInputDevice_UsesSelectedMicrophoneForTheNextRun()
    {
        var services = MockDictationAppServices.Create();
        var controller = services.CreateShellController();

        controller.SetAudioInputDevice("mock-external");
        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await controller.StopAsync();

        Assert.Equal("mock-external", services.AudioCapture.LastOptions?.DeviceId);
    }

    private static async Task WaitForStateAsync(
        DictationShellController controller,
        Func<DictationShellState, bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);

        while (!predicate(controller.State))
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"Timed out waiting for state. Last state was {controller.State.SessionState}.");
            }

            await Task.Delay(25);
        }
    }
}
