using Shruti.Core.Platform;
using Shruti.Transcription.Abstractions;
using Shruti.Core.TranscriptQuality;

namespace Shruti.Core.Dictation;

public sealed record DictationRunResult(
    DictationRunOutcome Outcome,
    IReadOnlyList<DictationStatus> StatusHistory,
    FocusTarget? Target,
    TranscriptResult? Transcript,
    TextInsertionCapability? InsertionCapability = null,
    FocusRestoreResult? FocusRestoreResult = null,
    TextInsertionResult? InsertionResult = null,
    string? Message = null,
    Exception? Error = null)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public string? RecordingFileName { get; init; }
    public bool RecordingSaveFailed { get; init; }
    public string? Language { get; init; }
    public TimeSpan? AudioDuration { get; init; }
    public RefinedTranscript? RefinedTranscript { get; init; }
    public bool Inserted => Outcome == DictationRunOutcome.Inserted && InsertionResult?.Succeeded == true;

    public bool RequiresPreview => Outcome == DictationRunOutcome.PreviewRequired;

    public bool ShouldCopyToClipboard => Outcome == DictationRunOutcome.CopyOnly;

    public bool IsCancelled => Outcome == DictationRunOutcome.Cancelled;
}
