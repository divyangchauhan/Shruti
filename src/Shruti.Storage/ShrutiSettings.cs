using Shruti.Core.Dictation;
using Shruti.Core.TranscriptQuality;
using Shruti.Core.Triggers;
using Shruti.Transcription.Abstractions;

namespace Shruti.Storage;

public sealed record ShrutiSettings
{
    public const string DefaultModelId = "whisper-tiny-en";
    public const int DefaultCorrectionWindowSeconds = 5;
    public const int MaxCorrectionWindowSeconds = 120;

    public bool SuggestDictionaryCorrections { get; init; }
    public int CorrectionWindowSeconds { get; init; } = DefaultCorrectionWindowSeconds;

    public static ShrutiSettings Default { get; } = new();

    public TranscriptQualitySettings TranscriptQuality { get; init; } = new();

    public string? AudioInputDeviceId { get; init; }

    public string SelectedModelId { get; init; } = DefaultModelId;

    public DictationInsertionMode InsertionMode { get; init; } = DictationInsertionMode.AutoInsert;

    public AppThemePreference ThemePreference { get; init; } = AppThemePreference.System;

    public AudioRetentionPolicy AudioRetentionPolicy { get; init; } = AudioRetentionPolicy.DeleteAfterTranscription;

    public ComputeBackend BackendPreference { get; init; } = ComputeBackend.Auto;

    public bool HasCompletedOnboarding { get; init; }

    public bool DictateOnTrayLeftClick { get; init; }

    public bool ShowFloatingBar { get; init; } = true;

    public bool AnalyticsEnabled { get; init; } = true;

    public bool ShowFloatingBarOnAllMonitors { get; init; }

    public string? FloatingBarMonitorId { get; init; }

    public CloudProviderPreferenceMap CloudApiProviders { get; init; } = new();

    public TriggerConfiguration TriggerConfiguration { get; init; } = new(
        EnableGlobalHotkey: false,
        EnablePushToTalk: true,
        EnableFloatingButton: true,
        EnableTrayMenu: true,
        HotkeyGesture: "Ctrl+Win+Space",
        PushToTalkKey: "Ctrl+Win+Space",
        EnableFloatingWindowShortcut: false,
        FloatingWindowShortcut: null);
}
