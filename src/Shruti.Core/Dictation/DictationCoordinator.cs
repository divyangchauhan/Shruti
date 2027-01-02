using Shruti.Core.Audio;
using Shruti.Core.Platform;
using Shruti.Transcription.Abstractions;
using Shruti.Core.TranscriptQuality;

namespace Shruti.Core.Dictation;

public sealed class DictationCoordinator
{
    private readonly ITargetFocusService _targetFocusService;
    private readonly IAudioCaptureService _audioCaptureService;
    private readonly ITextInsertionService _textInsertionService;
    private readonly ITranscriptionProvider _transcriptionProvider;
    private readonly ITranscriptQualityPipeline? _transcriptQualityPipeline;
    private readonly ISpeechActivityDetector? _speechActivityDetector;

    public DictationCoordinator(
        ITargetFocusService targetFocusService,
        IAudioCaptureService audioCaptureService,
        ITextInsertionService textInsertionService,
        ITranscriptionProvider transcriptionProvider,
        ITranscriptQualityPipeline? transcriptQualityPipeline = null,
        ISpeechActivityDetector? speechActivityDetector = null)
    {
        _targetFocusService = targetFocusService ?? throw new ArgumentNullException(nameof(targetFocusService));
        _audioCaptureService = audioCaptureService ?? throw new ArgumentNullException(nameof(audioCaptureService));
        _textInsertionService = textInsertionService ?? throw new ArgumentNullException(nameof(textInsertionService));
        _transcriptionProvider = transcriptionProvider ?? throw new ArgumentNullException(nameof(transcriptionProvider));
        _transcriptQualityPipeline = transcriptQualityPipeline;
        _speechActivityDetector = speechActivityDetector;
    }

    public Task<DictationRunResult> RunOnceAsync(
        DictationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return RunOnceAsync(request.AudioOptions, request.StatusProgress, request.CaptureSessionStarted,
            _ => Task.FromResult(request), cancellationToken);
    }

    public async Task<DictationRunResult> RunOnceAsync(
        AudioCaptureOptions audioOptions,
        IProgress<DictationStatus>? statusProgress,
        Action<IAudioCaptureSession>? captureSessionStarted,
        Func<CancellationToken, Task<DictationRequest>> createRequest,
        CancellationToken cancellationToken)
    {
        var statusHistory = new List<DictationStatus>();
        FocusTarget? target = null;
        ITranscriptionSession? transcriptionSession = null;
        IAudioCaptureSession? audioCaptureSession = null;
        ITranscriptQualitySession? qualitySession = null;
        bool qualityStartFailed = false;
        var maximumAudioDurationReached = false;
        using var speechAudio = new MemoryStream();

        void Transition(DictationSessionState state, string message)
        {
            var status = new DictationStatus(state, message);
            statusHistory.Add(status);
            statusProgress?.Report(status);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Windows dictation providers consume the same PCM format. The capture session queues
            // frames while focus lookup, model readiness and provider initialization run.
            AudioFormat inputFormat = AudioFormat.Speech16KhzMono;
            Transition(DictationSessionState.RequestingMicrophone, "Starting microphone capture");
            audioCaptureSession = await _audioCaptureService
                .StartAsync(audioOptions, inputFormat, cancellationToken)
                .ConfigureAwait(false);
            Transition(DictationSessionState.Recording, "Recording");
            captureSessionStarted?.Invoke(audioCaptureSession);

            target = await _targetFocusService.CaptureCurrentTargetAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var request = await createRequest(cancellationToken).ConfigureAwait(false);
            if (_transcriptQualityPipeline is not null)
            {
                try
                {
                    qualitySession = await _transcriptQualityPipeline.BeginAsync(target, request.QualitySettings,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    qualityStartFailed = true;
                    System.Diagnostics.Trace.TraceWarning("Transcript quality session unavailable; using raw output.");
                }
            }

            var options = request.TranscriptionOptions with
            {
                RecognitionHints = qualitySession?.RecognitionHints ?? request.TranscriptionOptions.RecognitionHints
            };
            transcriptionSession = await _transcriptionProvider.CreateSessionAsync(options, cancellationToken)
                .ConfigureAwait(false);

            if (transcriptionSession.RequiredInputFormat != inputFormat)
                throw new NotSupportedException("The transcription provider requires a different audio format.");

            await using var live = transcriptionSession is IStreamingTranscriptionSession streaming
                ? new StreamingRecognition(streaming, cancellationToken)
                : null;
            int maximumAudioBytes = options.GetMaximumPcm16Bytes(inputFormat);
            await foreach (var frame in audioCaptureSession.Frames.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                int accepted = Math.Min(frame.PcmAudio.Length, maximumAudioBytes - (int)speechAudio.Length);
                int offset = (int)speechAudio.Length;
                speechAudio.Write(frame.PcmAudio.Span[..accepted]);
                // Append-only. A resize leaves the old byte array valid for the decoder.
                if (accepted > 0) live?.Append(speechAudio.GetBuffer().AsMemory(offset, accepted));

                if (speechAudio.Length == maximumAudioBytes)
                {
                    maximumAudioDurationReached = true;
                    break;
                }
            }

            await audioCaptureSession.StopAsync(cancellationToken).ConfigureAwait(false);

            ReadOnlyMemory<byte> capturedAudio = speechAudio.GetBuffer().AsMemory(0, checked((int)speechAudio.Length));
            if (capturedAudio.IsEmpty || !Pcm16Signal.HasSignal(capturedAudio.Span) ||
                (_speechActivityDetector is not null &&
                    !await _speechActivityDetector.ContainsSpeechAsync(capturedAudio, cancellationToken).ConfigureAwait(false)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await transcriptionSession.CancelAsync().ConfigureAwait(false);
                return CompleteWithoutSpeech(target, statusHistory, Transition);
            }

            Transition(
                DictationSessionState.TranscribingFinalAudio,
                maximumAudioDurationReached
                    ? "Recording limit reached; finalizing captured audio"
                    : "Transcribing final audio");
            TranscriptResult? transcript = null;
            if (live is not null)
            {
                transcript = await live.FinishAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // Silence and cancellation have already returned. A completed
                // stream with no usable words needs the same retry as a failed one.
                if (TranscriptText.IsEmptyOrNonSpeech(transcript?.Text))
                {
                    transcript = null;
                    await transcriptionSession.DisposeAsync().ConfigureAwait(false);
                    transcriptionSession = null;
                    transcriptionSession = await _transcriptionProvider.CreateSessionAsync(options, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            transcript ??= await transcriptionSession.TranscribeAsync(capturedAudio, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            bool hasTranscript = !TranscriptText.IsEmptyOrNonSpeech(transcript.Text);
            if (!hasTranscript && live is not null && _speechActivityDetector is not null)
                throw new InvalidDataException("Speech was detected, but recognition returned no text. Nothing was inserted.");

            if (hasTranscript)
            {
                request.FinalTranscriptProgress?.Report(transcript.Text);
            }

            RefinedTranscript refined = RefinedTranscript.Unchanged(transcript, qualityStartFailed);
            if (qualitySession is not null && hasTranscript)
            {
                Transition(DictationSessionState.RefiningTranscript, "Refining transcript");
                using var refinementCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                refinementCancellation.CancelAfter(request.QualitySettings.RefinementTimeout);
                try
                {
                    refined = await qualitySession.RefineAsync(transcript, refinementCancellation.Token)
                        .WaitAsync(refinementCancellation.Token).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    refined = RefinedTranscript.Unchanged(transcript, fallback: true);
                    System.Diagnostics.Trace.TraceWarning("Transcript refinement failed; using raw output.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var result = await CompleteAsync(
                request,
                target,
                TranscriptResult.FromText(refined.Text),
                statusHistory,
                Transition,
                cancellationToken).ConfigureAwait(false);

            if (request.SaveRecording is not null && !TranscriptText.IsEmptyOrNonSpeech(result.Transcript?.Text))
            {
                try
                {
                    result = result with { RecordingFileName = request.SaveRecording(result.Id, capturedAudio, inputFormat) };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result = result with { RecordingSaveFailed = true };
                }
            }

            return result with
            {
                RefinedTranscript = refined,
                Language = request.TranscriptionOptions.Language,
                AudioDuration = TimeSpan.FromSeconds((double)speechAudio.Length / (inputFormat.SampleRateHz * inputFormat.ChannelCount * sizeof(short)))
            };
        }
        catch (OperationCanceledException)
        {
            await CancelSessionAsync(audioCaptureSession, transcriptionSession).ConfigureAwait(false);

            Transition(DictationSessionState.Cancelled, "Cancelled");
            return new DictationRunResult(
                DictationRunOutcome.Cancelled,
                statusHistory,
                target,
                Transcript: null,
                Message: "Dictation was cancelled.");
        }
        catch (Exception ex)
        {
            Transition(DictationSessionState.Failed, "Failed");
            return new DictationRunResult(
                DictationRunOutcome.Failed,
                statusHistory,
                target,
                Transcript: null,
                Message: ex.Message,
                Error: ex);
        }
        finally
        {
            if (qualitySession is not null)
            {
                try { await qualitySession.DisposeAsync().ConfigureAwait(false); }
                catch { System.Diagnostics.Trace.TraceWarning("Transcript quality session disposal failed."); }
            }
            if (audioCaptureSession is not null)
            {
                await audioCaptureSession.DisposeAsync().ConfigureAwait(false);
            }

            if (transcriptionSession is not null)
            {
                await transcriptionSession.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public Task<DictationRunResult> InsertFinalizedTextAsync(
        FocusTarget target, string text, TextInsertionOptions? insertionOptions,
        IProgress<DictationStatus>? statusProgress, CancellationToken cancellationToken)
        => InsertFinalizedTranscriptAsync(target, TranscriptResult.FromText(text), insertionOptions, statusProgress, cancellationToken);

    public async Task<DictationRunResult> InsertFinalizedTranscriptAsync(
        FocusTarget target,
        TranscriptResult transcript,
        TextInsertionOptions? insertionOptions,
        IProgress<DictationStatus>? statusProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(transcript);

        var statusHistory = new List<DictationStatus>();

        void Transition(DictationSessionState state, string message)
        {
            var status = new DictationStatus(state, message);
            statusHistory.Add(status);
            statusProgress?.Report(status);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await InsertFinalizedTranscriptCoreAsync(
                    target,
                    transcript,
                    insertionOptions ?? new TextInsertionOptions(),
                    statusHistory,
                    Transition,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Transition(DictationSessionState.Cancelled, "Cancelled");
            return new DictationRunResult(
                DictationRunOutcome.Cancelled,
                statusHistory,
                target,
                transcript,
                Message: "Transcript insertion was cancelled.");
        }
        catch (Exception ex)
        {
            Transition(DictationSessionState.Failed, "Failed");
            return new DictationRunResult(
                DictationRunOutcome.Failed,
                statusHistory,
                target,
                transcript,
                Message: ex.Message,
                Error: ex);
        }
    }

    private async Task<DictationRunResult> CompleteAsync(
        DictationRequest request,
        FocusTarget? target,
        TranscriptResult transcript,
        IReadOnlyList<DictationStatus> statusHistory,
        Action<DictationSessionState, string> transition,
        CancellationToken cancellationToken)
    {
        if (TranscriptText.IsEmptyOrNonSpeech(transcript.Text))
            return CompleteWithoutSpeech(target, statusHistory, transition);

        if (request.InsertionMode == DictationInsertionMode.PreviewFirst)
        {
            transition(DictationSessionState.Complete, "Preview required");
            return new DictationRunResult(
                DictationRunOutcome.PreviewRequired,
                statusHistory,
                target,
                transcript,
                Message: "Preview before insertion is enabled.");
        }

        if (request.InsertionMode == DictationInsertionMode.CopyOnly)
        {
            transition(DictationSessionState.Complete, "Copy only");
            return new DictationRunResult(
                DictationRunOutcome.CopyOnly,
                statusHistory,
                target,
                transcript,
                Message: "Copy-only mode is enabled.");
        }

        return await InsertFinalizedTranscriptCoreAsync(
                target,
                transcript,
                request.InsertionOptions,
                statusHistory,
                transition,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<DictationRunResult> InsertFinalizedTranscriptCoreAsync(
        FocusTarget? target,
        TranscriptResult transcript,
        TextInsertionOptions insertionOptions,
        IReadOnlyList<DictationStatus> statusHistory,
        Action<DictationSessionState, string> transition,
        CancellationToken cancellationToken)
    {
        if (TranscriptText.IsEmptyOrNonSpeech(transcript.Text))
            return CompleteWithoutSpeech(target, statusHistory, transition);

        if (target is null)
        {
            transition(DictationSessionState.Complete, "Preview required");
            return new DictationRunResult(
                DictationRunOutcome.PreviewRequired,
                statusHistory,
                target,
                transcript,
                Message: "No target was available for insertion.");
        }

        var capability = await _textInsertionService.InspectAsync(target, cancellationToken).ConfigureAwait(false);
        if (!CanAutoInsert(capability, insertionOptions))
        {
            transition(DictationSessionState.Complete, "Preview required");
            return new DictationRunResult(
                DictationRunOutcome.PreviewRequired,
                statusHistory,
                target,
                transcript,
                InsertionCapability: capability,
                Message: capability.Message ?? "Target requires preview before insertion.");
        }

        transition(DictationSessionState.InsertingText, "Inserting text");

        var focusRestoreResult = await _targetFocusService.RestoreAsync(target, cancellationToken).ConfigureAwait(false);
        if (!focusRestoreResult.Restored)
        {
            transition(DictationSessionState.Complete, "Preview required");
            return new DictationRunResult(
                DictationRunOutcome.PreviewRequired,
                statusHistory,
                target,
                transcript,
                InsertionCapability: capability,
                FocusRestoreResult: focusRestoreResult,
                Message: focusRestoreResult.Message ?? "Target focus could not be restored.");
        }

        var insertionResult = await _textInsertionService
            .InsertAsync(target, transcript.Text, insertionOptions, cancellationToken)
            .ConfigureAwait(false);

        transition(DictationSessionState.Complete, insertionResult.Succeeded ? "Complete" : "Preview required");

        if (insertionResult.Succeeded)
        {
            return new DictationRunResult(
                DictationRunOutcome.Inserted,
                statusHistory,
                target,
                transcript,
                InsertionCapability: capability,
                FocusRestoreResult: focusRestoreResult,
                InsertionResult: insertionResult,
                Message: insertionResult.Message);
        }

        return new DictationRunResult(
            DictationRunOutcome.PreviewRequired,
            statusHistory,
            target,
            transcript,
            InsertionCapability: capability,
            FocusRestoreResult: focusRestoreResult,
            InsertionResult: insertionResult,
            Message: insertionResult.Message ?? "Text insertion did not complete.");
    }

    private static DictationRunResult CompleteWithoutSpeech(
        FocusTarget? target,
        IReadOnlyList<DictationStatus> statusHistory,
        Action<DictationSessionState, string> transition)
    {
        transition(DictationSessionState.Complete, "No speech detected");
        return new DictationRunResult(DictationRunOutcome.NoSpeech, statusHistory, target,
            TranscriptResult.FromText(string.Empty), Message: "No speech detected. Nothing was inserted.");
    }

    private static bool CanAutoInsert(
        TextInsertionCapability capability,
        TextInsertionOptions options)
    {
        return capability.Outcome switch
        {
            TextInsertionCapabilityOutcome.DirectInputAvailable => capability.PreferredMethod != TextInsertionMethod.None,
            TextInsertionCapabilityOutcome.ClipboardFallbackOnly => options.AllowClipboardFallback &&
                capability.PreferredMethod == TextInsertionMethod.ClipboardPaste,
            _ => false
        };
    }

    private static async Task CancelSessionAsync(
        IAudioCaptureSession? audioCaptureSession,
        ITranscriptionSession? transcriptionSession)
    {
        if (audioCaptureSession is not null)
        {
            try
            {
                await audioCaptureSession.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup after cancellation.
            }
        }

        if (transcriptionSession is not null)
        {
            try
            {
                await transcriptionSession.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup after cancellation.
            }
        }
    }
}
