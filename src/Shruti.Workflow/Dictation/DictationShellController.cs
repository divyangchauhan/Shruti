using Shruti.Core;
using Shruti.Core.Audio;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;
using Shruti.Transcription.Abstractions;

namespace Shruti.Workflow.Dictation;

public sealed class DictationShellController
{
    private readonly DictationCoordinator _coordinator;
    private readonly IAudioCaptureControl _audioCaptureControl;
    private readonly ITranscriptClipboard _clipboard;
    private readonly Func<CancellationToken, Task<TranscriptionSessionOptions>> _transcriptionOptionsFactory;
    private readonly Func<CancellationToken, Task<TranscriptQualitySettings>> _qualitySettingsFactory;
    private readonly Func<DictationRunResult, Task>? _saveHistory;
    private readonly Func<Guid, ReadOnlyMemory<byte>, AudioFormat, string>? _saveRecording;
    private readonly object _stateSync = new();
    private readonly object _runSync = new();

    private CancellationTokenSource? _levelMonitorCancellation;
    private ActiveDictationRun? _activeRun;
    private Task? _levelMonitorTask;
    private AudioCaptureOptions _audioOptions = new();
    private DictationShellState _state = DictationShellState.Initial;

    public DictationShellController(
        DictationCoordinator coordinator,
        IAudioCaptureControl audioCaptureControl,
        ITranscriptClipboard clipboard,
        Func<CancellationToken, Task<TranscriptionSessionOptions>>? transcriptionOptionsFactory = null,
        Func<CancellationToken, Task<TranscriptQualitySettings>>? qualitySettingsFactory = null,
        Func<DictationRunResult, Task>? saveHistory = null,
        Func<Guid, ReadOnlyMemory<byte>, AudioFormat, string>? saveRecording = null,
        PostHogAnalytics? analytics = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _audioCaptureControl = audioCaptureControl ?? throw new ArgumentNullException(nameof(audioCaptureControl));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _transcriptionOptionsFactory = transcriptionOptionsFactory ?? MockDictationAppServices.CreateTranscriptionOptionsAsync;
        _qualitySettingsFactory = qualitySettingsFactory ?? (_ => Task.FromResult(new TranscriptQualitySettings()));
        _saveHistory = saveHistory;
        _saveRecording = saveRecording;
        Analytics = analytics;
        State = DictationShellState.Initial;
    }

    public event EventHandler? StateChanged;

    public event EventHandler<AudioLevelFrame>? AudioLevelChanged;

    public DictationShellState State
    {
        get
        {
            lock (_stateSync)
            {
                return _state;
            }
        }
        private set
        {
            lock (_stateSync)
            {
                _state = value;
            }
        }
    }

    public DictationRunResult? LastResult { get; private set; }

    public bool KeepRecordings { get; set; }

    public PostHogAnalytics? Analytics { get; }

    public DictationInsertionMode PreferredInsertionMode { get; private set; } = DictationInsertionMode.AutoInsert;

    public AudioCaptureOptions AudioOptions => _audioOptions;

    public Task StartAsync(DictationInsertionMode insertionMode) => StartAsync(insertionMode, false);

    public Task StartTrainingSampleAsync() => StartAsync(DictationInsertionMode.PreviewFirst, true);

    private async Task StartAsync(DictationInsertionMode insertionMode, bool saveThisRecording)
    {
        if (State.IsRunning)
        {
            return;
        }

        ActiveDictationRun? activeRun = TryCreateActiveRun(saveThisRecording);
        if (activeRun is null)
        {
            return;
        }

        var analyticsConsent = Analytics?.BeginDictation() ?? default;
        LastResult = null;

        SetState(new DictationShellState(
            DictationSessionState.RequestingMicrophone,
            insertionMode,
            "Starting dictation",
            "Starting the microphone.",
            string.Empty,
            "Target pending",
            IsRunning: true,
            CanStart: false,
            CanStop: true,
            CanCancel: true,
            CanPause: false,
            IsPaused: false,
            CanRetry: false,
            CanCopy: false));

        Task runTask = RunOnceAsync(insertionMode, activeRun, analyticsConsent);
        activeRun.SetCompletion(runTask);

        Task readyOrComplete = await Task.WhenAny(activeRun.CaptureStarted.Task, runTask).ConfigureAwait(false);
        await readyOrComplete.ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        ActiveDictationRun? activeRun = GetActiveRun();
        if (activeRun is null)
        {
            SetIdleMessage("No active dictation to stop.");
            return;
        }

        UpdateState(state => state with
        {
            StatusText = "Stopping recording",
            UserMessage = "Finalizing captured audio.",
            CanStop = false,
            CanPause = false,
            IsPaused = false
        });

        // A release during device startup belongs to this run, even if no session exists yet.
        var session = await activeRun.CaptureStarted.Task.ConfigureAwait(false);
        if (session is not null)
            await session.StopAsync(CancellationToken.None).ConfigureAwait(false);
        await activeRun.WaitForCompletionAsync().ConfigureAwait(false);
    }

    public async Task CancelAsync()
    {
        ActiveDictationRun? activeRun = GetActiveRun();
        if (activeRun is null || !activeRun.TryCancel())
        {
            SetIdleMessage("No active dictation to cancel.");
            return;
        }

        UpdateState(state => state with
        {
            StatusText = "Cancelling dictation",
            UserMessage = "No text will be inserted.",
            CanStop = false,
            CanCancel = false,
            CanPause = false,
            IsPaused = false
        });

        await _audioCaptureControl.StopActiveCaptureAsync().ConfigureAwait(false);
        await activeRun.WaitForCompletionAsync().ConfigureAwait(false);
    }

    public async Task PauseAsync(CancellationToken cancellationToken = default)
    {
        if (!State.IsRunning)
        {
            SetIdleMessage("No active dictation to pause.");
            return;
        }

        if (State.SessionState == DictationSessionState.Paused)
        {
            await _audioCaptureControl.ResumeActiveCaptureAsync(cancellationToken).ConfigureAwait(false);
            UpdateState(state => state with
            {
                SessionState = DictationSessionState.Recording,
                StatusText = "Recording",
                UserMessage = "Recording audio.",
                CanStop = true,
                CanCancel = true,
                CanPause = true,
                IsPaused = false
            });
            return;
        }

        if (State.SessionState != DictationSessionState.Recording)
        {
            UpdateState(state => state with
            {
                StatusText = "Pause unavailable",
                UserMessage = "Pause is available only while recording is active."
            });
            return;
        }

        await _audioCaptureControl.PauseActiveCaptureAsync(cancellationToken).ConfigureAwait(false);
        UpdateState(state => state with
        {
            SessionState = DictationSessionState.Paused,
            StatusText = "Paused",
            UserMessage = "Recording is paused.",
            CanStop = true,
            CanCancel = true,
            CanPause = true,
            IsPaused = true
        });
    }

    public Task RetryAsync()
    {
        if (State.IsRunning)
        {
            return Task.CompletedTask;
        }

        return StartAsync(State.InsertionMode);
    }

    public void SetInsertionMode(DictationInsertionMode insertionMode)
    {
        if (State.IsRunning)
        {
            return;
        }

        PreferredInsertionMode = insertionMode;
        UpdateState(state => state with
        {
            InsertionMode = insertionMode,
            StatusText = "Ready",
            UserMessage = DescribeInsertionMode(insertionMode)
        });
    }

    public void SetAudioInputDevice(string? deviceId)
    {
        if (State.IsRunning)
        {
            return;
        }

        _audioOptions = _audioOptions with { DeviceId = deviceId };
    }

    public void UseRawTranscript()
    {
        if (State.IsRunning || !State.CanUseRawTranscript) return;
        UpdateState(state => state with
        {
            TranscriptPreview = state.RawTranscript,
            CanUseRawTranscript = false,
            AppliedEdits = [],
            StatusText = "Original transcript",
            UserMessage = state.LastOutcome == DictationRunOutcome.Inserted
                ? "Original transcript is ready to copy. The inserted text has not been replaced."
                : "Original transcript is ready to insert or copy."
        });
    }

    public Task<bool> CopyTranscriptAsync(CancellationToken cancellationToken = default) =>
        CopyPreviewTextAsync(State.TranscriptPreview, cancellationToken);

    public async Task<bool> CopyPreviewTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            UpdateState(state => state with
            {
                StatusText = "Nothing to copy",
                TranscriptPreview = text,
                UserMessage = "Run dictation before copying a transcript."
            });
            return false;
        }

        try
        {
            await _clipboard.CopyTextAsync(text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            UpdateState(state => state with
            {
                StatusText = "Copy failed",
                TranscriptPreview = text,
                UserMessage = "Shruti could not copy the transcript.",
                ErrorText = ex.Message
            });
            return false;
        }

        UpdateState(state => state with
        {
            StatusText = "Copied",
            TranscriptPreview = text,
            UserMessage = "Transcript copied from the preview.",
            LastOutcome = state.LastOutcome == DictationRunOutcome.Failed ? DictationRunOutcome.CopyOnly : state.LastOutcome,
            ErrorText = null
        });

        return true;
    }

    public async Task InsertPreviewAsync(
        string text,
        bool allowReplacingSelection,
        CancellationToken cancellationToken = default)
    {
        if (State.IsRunning)
        {
            return;
        }

        DictationRunResult? previousResult = LastResult;
        if (!State.CanInsertPreview || previousResult?.Target is null || !previousResult.RequiresPreview)
        {
            SetIdleMessage("No transcript is ready for insertion.");
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            UpdateState(state => state with
            {
                StatusText = "Transcript is empty",
                UserMessage = "Enter transcript text before inserting.",
                ErrorText = "Shruti will not insert an empty transcript."
            });
            return;
        }

        UpdateState(state => state with
        {
            SessionState = DictationSessionState.InsertingText,
            StatusText = "Inserting text",
            UserMessage = "Restoring the captured target and inserting the transcript.",
            TranscriptPreview = text,
            IsRunning = true,
            CanStart = false,
            CanStop = false,
            CanCancel = false,
            CanPause = false,
            IsPaused = false,
            CanRetry = false,
            CanCopy = false,
            CanInsertPreview = false,
            ErrorText = null
        });

        var progress = new SynchronousProgress<DictationStatus>(ApplyProgress);
        var options = new TextInsertionOptions(
            AllowReplacingSelection: allowReplacingSelection);
        DictationRunResult result = await Task.Run(() => _coordinator
                .InsertFinalizedTextAsync(
                    previousResult.Target,
                    text,
                    options,
                    progress,
                    cancellationToken))
            .ConfigureAwait(false);

        result = result with
        {
            Id = previousResult.Id,
            Language = previousResult.Language,
            CreatedAtUtc = previousResult.CreatedAtUtc,
            AudioDuration = previousResult.AudioDuration,
            RecordingSaveFailed = previousResult.RecordingSaveFailed,
            RecordingFileName = previousResult.RecordingFileName,
            RefinedTranscript = previousResult.RefinedTranscript is { } refined ? refined with { Text = text } : null
        };
        if (result.Inserted && _saveHistory is not null)
        {
            try { await _saveHistory(result).ConfigureAwait(false); }
            catch { System.Diagnostics.Trace.TraceWarning("Could not update dictation history."); }
        }
        LastResult = result;
        SetState(CreateCompletedState(result, State.InsertionMode));
    }

    private Task RunOnceAsync(
        DictationInsertionMode insertionMode,
        ActiveDictationRun activeRun,
        CancellationToken analyticsConsent)
    {
        // Task.Run keeps the whole run - including target capture and its
        // UI Automation calls - off the caller's thread. Task.Yield would
        // resume on the UI dispatcher when started from a UI event handler.
        return Task.Run(() => RunOnceCoreAsync(insertionMode, activeRun, analyticsConsent));
    }

    private async Task RunOnceCoreAsync(
        DictationInsertionMode insertionMode,
        ActiveDictationRun activeRun,
        CancellationToken analyticsConsent)
    {
        try
        {
            var progress = new SynchronousProgress<DictationStatus>(ApplyProgress);
            var finalTranscriptProgress = new SynchronousProgress<string>(ApplyFinalTranscript);
            var audioOptions = _audioOptions;
            void OnCaptureStarted(IAudioCaptureSession session)
            {
                if (AudioLevelChanged is not null)
                    StartLevelMonitor(session);
                activeRun.CaptureStarted.TrySetResult(session);
            }

            async Task<DictationRequest> CreateRequestAsync(CancellationToken token)
            {
                var options = await _transcriptionOptionsFactory(token).ConfigureAwait(false);
                var quality = await _qualitySettingsFactory(token).ConfigureAwait(false);
                return new DictationRequest(options, insertionMode, audioOptions: audioOptions,
                    qualitySettings: quality with { Language = options.Language },
                    statusProgress: progress, finalTranscriptProgress: finalTranscriptProgress)
                {
                    SaveRecording = activeRun.SaveThisRecording || KeepRecordings ? _saveRecording : null
                };
            }

            var result = await _coordinator
                .RunOnceAsync(audioOptions, progress, OnCaptureStarted, CreateRequestAsync, activeRun.Token)
                .ConfigureAwait(false);

            if (_saveHistory is not null && result.Outcome is not (DictationRunOutcome.Failed or DictationRunOutcome.Cancelled or DictationRunOutcome.NoSpeech))
            {
                try { await _saveHistory(result).ConfigureAwait(false); }
                catch { System.Diagnostics.Trace.TraceWarning("Could not save dictation history."); }
            }
            if (result.ShouldCopyToClipboard && !string.IsNullOrWhiteSpace(result.Transcript?.Text))
            {
                try
                {
                    await _clipboard.CopyTextAsync(result.Transcript.Text, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = result with
                    {
                        Outcome = DictationRunOutcome.Failed,
                        StatusHistory = [.. result.StatusHistory, new DictationStatus(DictationSessionState.Failed, "Copy failed")],
                        Message = "Use Copy transcript to try again.",
                        Error = ex
                    };
                }
            }
            LastResult = result;
            SetState(CreateCompletedState(result, insertionMode));
            _ = Analytics?.ReportAsync(analyticsConsent, result.Outcome, insertionMode);
        }
        catch (Exception ex)
        {
            var result = new DictationRunResult(
                DictationRunOutcome.Failed,
                [new DictationStatus(DictationSessionState.Failed, "Failed")],
                Target: null,
                Transcript: null,
                Message: ex.Message,
                Error: ex);
            LastResult = result;
            SetState(CreateCompletedState(result, insertionMode));
            _ = Analytics?.ReportAsync(analyticsConsent, result.Outcome, insertionMode);
        }
        finally
        {
            activeRun.CaptureStarted.TrySetResult(null);
            await StopLevelMonitorAsync().ConfigureAwait(false);
            CompleteActiveRun(activeRun);
        }
    }

    private void StartLevelMonitor(IAudioCaptureSession session)
    {
        if (_levelMonitorTask is not null)
        {
            throw new InvalidOperationException("An audio-level monitor is already active.");
        }

        var cancellation = new CancellationTokenSource();
        _levelMonitorCancellation = cancellation;
        _levelMonitorTask = MonitorLevelsAsync(session, cancellation.Token);
    }

    private async Task MonitorLevelsAsync(
        IAudioCaptureSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AudioLevelFrame level in session.Levels
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                AudioLevelChanged?.Invoke(this, level);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The completed dictation run disposes its level monitor.
        }
        catch
        {
            // The coordinator reports capture failures through the dictation result.
        }
    }

    private async Task StopLevelMonitorAsync()
    {
        CancellationTokenSource? cancellation = _levelMonitorCancellation;
        Task? monitorTask = _levelMonitorTask;
        _levelMonitorCancellation = null;
        _levelMonitorTask = null;

        cancellation?.Cancel();
        if (monitorTask is not null)
        {
            await monitorTask.ConfigureAwait(false);
        }

        cancellation?.Dispose();
    }

    private void ApplyProgress(DictationStatus status)
    {
        UpdateState(state => state with
        {
            SessionState = status.State,
            StatusText = status.Message,
            UserMessage = DescribeActiveState(status.State),
            // RunOnceCoreAsync publishes the terminal outcome after saving history and handling the clipboard.
            IsRunning = true,
            CanStart = false,
            CanStop = status.State is DictationSessionState.Recording or DictationSessionState.Paused,
            CanCancel = HasActiveRun() && status.State is not DictationSessionState.Complete
                and not DictationSessionState.Cancelled
                and not DictationSessionState.Failed,
            CanPause = status.State is DictationSessionState.Recording or DictationSessionState.Paused,
            IsPaused = status.State == DictationSessionState.Paused
        });
    }

    private void ApplyFinalTranscript(string text)
    {
        UpdateState(state => state with
        {
            TranscriptPreview = text,
            ErrorText = null
        });
    }

    private static DictationShellState CreateCompletedState(
        DictationRunResult result,
        DictationInsertionMode insertionMode)
    {
        string transcript = result.Transcript?.Text ?? string.Empty;
        string target = FormatTarget(result.Target);
        string message = result.Outcome switch
        {
            DictationRunOutcome.Inserted => result.InsertionResult?.Message ?? "Inserted into the target.",
            DictationRunOutcome.PreviewRequired => result.Message ?? "Preview is ready before insertion.",
            DictationRunOutcome.CopyOnly => "Copied transcript for copy-only mode.",
            DictationRunOutcome.Cancelled => "Cancelled. Nothing was inserted.",
            DictationRunOutcome.NoSpeech => "No speech detected. Nothing was inserted.",
            DictationRunOutcome.Failed => result.Message ?? "Dictation failed.",
            _ => result.Message ?? "Dictation finished."
        };

        return new DictationShellState(
            result.StatusHistory.LastOrDefault()?.State ?? DictationSessionState.Complete,
            insertionMode,
            result.Outcome == DictationRunOutcome.Failed ? "Failed" : "Complete",
            message,
            transcript,
            target,
            IsRunning: false,
            CanStart: true,
            CanStop: false,
            CanCancel: false,
            CanPause: false,
            IsPaused: false,
            CanRetry: result.Outcome is not (DictationRunOutcome.Cancelled or DictationRunOutcome.NoSpeech),
            CanCopy: !string.IsNullOrWhiteSpace(transcript),
            LastOutcome: result.Outcome,
            ErrorText: result.Error?.Message,
            CanInsertPreview: result.RequiresPreview &&
                result.Target is not null &&
                !string.IsNullOrWhiteSpace(transcript) &&
                result.InsertionResult?.Submitted is not true)
        {
            FailedOperation = result.Outcome == DictationRunOutcome.Failed
                ? result.StatusHistory.LastOrDefault(status => status.State != DictationSessionState.Failed)?.State
                : null,
            RawTranscript = result.RefinedTranscript?.Raw.Text ?? transcript,
            CanUseRawTranscript = result.RefinedTranscript is { } refined && refined.Raw.Text != transcript,
            AppliedEdits = result.RefinedTranscript?.Edits ?? []
        };
    }

    private static string FormatTarget(FocusTarget? target)
    {
        if (target is null)
        {
            return "No target captured";
        }

        if (string.IsNullOrWhiteSpace(target.WindowTitle))
        {
            return target.ProcessName;
        }

        return $"{target.ProcessName} - {target.WindowTitle}";
    }

    private static string DescribeActiveState(DictationSessionState state)
    {
        return state switch
        {
            DictationSessionState.PreparingTarget => "Capturing the target.",
            DictationSessionState.RequestingMicrophone => "Starting the microphone.",
            DictationSessionState.Recording => "Recording audio.",
            DictationSessionState.Paused => "Recording is paused.",
            DictationSessionState.TranscribingFinalAudio => "Generating the transcript.",
            DictationSessionState.RefiningTranscript => "Cleaning up the transcript.",
            DictationSessionState.InsertingText => "Restoring target and inserting text.",
            DictationSessionState.Complete => "Dictation complete.",
            DictationSessionState.Cancelled => "Dictation cancelled.",
            DictationSessionState.Failed => "Dictation failed.",
            _ => "Ready."
        };
    }

    private static string DescribeInsertionMode(DictationInsertionMode insertionMode)
    {
        return insertionMode switch
        {
            DictationInsertionMode.AutoInsert => "Auto insert will restore the captured target and insert the transcript.",
            DictationInsertionMode.PreviewFirst => "Preview first will stop before insertion.",
            DictationInsertionMode.CopyOnly => "Copy only will copy the transcript after transcription.",
            _ => "Ready."
        };
    }

    private void SetIdleMessage(string message)
    {
        UpdateState(state => state with
        {
            SessionState = DictationSessionState.Idle,
            StatusText = "Ready",
            UserMessage = message,
            IsRunning = false,
            CanStart = true,
            CanStop = false,
            CanCancel = false,
            CanPause = false,
            IsPaused = false
        });
    }

    private void SetState(DictationShellState state)
    {
        UpdateState(_ => state);
    }

    private void UpdateState(Func<DictationShellState, DictationShellState> update)
    {
        EventHandler? stateChanged;
        lock (_stateSync)
        {
            _state = update(_state);
            stateChanged = StateChanged;
        }

        stateChanged?.Invoke(this, EventArgs.Empty);
    }

    private ActiveDictationRun? TryCreateActiveRun(bool saveThisRecording)
    {
        lock (_runSync)
        {
            if (_activeRun is not null)
            {
                return null;
            }

            var activeRun = new ActiveDictationRun { SaveThisRecording = saveThisRecording };
            _activeRun = activeRun;
            return activeRun;
        }
    }

    private ActiveDictationRun? GetActiveRun()
    {
        lock (_runSync)
        {
            return _activeRun;
        }
    }

    private bool HasActiveRun()
    {
        lock (_runSync)
        {
            return _activeRun is not null;
        }
    }

    private void CompleteActiveRun(ActiveDictationRun activeRun)
    {
        lock (_runSync)
        {
            if (ReferenceEquals(_activeRun, activeRun))
            {
                _activeRun = null;
            }
        }

        activeRun.Complete();
    }

    private sealed class ActiveDictationRun
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource<Task> _completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenSource? _cancellation;
        private int _cancellationCalls;
        private bool _isComplete;

        public ActiveDictationRun()
        {
            _cancellation = new CancellationTokenSource();
            Token = _cancellation.Token;
        }

        public CancellationToken Token { get; }
        public bool SaveThisRecording { get; init; }
        public TaskCompletionSource<IAudioCaptureSession?> CaptureStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SetCompletion(Task completion)
        {
            _completion.TrySetResult(completion);
        }

        public async Task WaitForCompletionAsync()
        {
            Task completion = await _completion.Task.ConfigureAwait(false);
            await completion.ConfigureAwait(false);
        }

        public bool TryCancel()
        {
            CancellationTokenSource cancellation;
            lock (_sync)
            {
                if (_isComplete || _cancellation is null)
                {
                    return false;
                }

                _cancellationCalls++;
                cancellation = _cancellation;
            }

            try
            {
                cancellation.Cancel();
                return true;
            }
            finally
            {
                CancellationTokenSource? cancellationToDispose = null;
                lock (_sync)
                {
                    _cancellationCalls--;
                    if (_isComplete && _cancellationCalls == 0)
                    {
                        cancellationToDispose = _cancellation;
                        _cancellation = null;
                    }
                }

                cancellationToDispose?.Dispose();
            }
        }

        public void Complete()
        {
            CancellationTokenSource? cancellationToDispose = null;
            lock (_sync)
            {
                if (_isComplete)
                {
                    return;
                }

                _isComplete = true;
                if (_cancellationCalls == 0)
                {
                    cancellationToDispose = _cancellation;
                    _cancellation = null;
                }
            }

            cancellationToDispose?.Dispose();
        }
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public SynchronousProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value)
        {
            _handler(value);
        }
    }
}
