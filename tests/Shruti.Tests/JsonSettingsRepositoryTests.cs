using System.Text.Json;
using Shruti.Core.Dictation;
using Shruti.Core.Triggers;
using Shruti.Storage;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class JsonSettingsRepositoryTests : IDisposable
{
    [Fact]
    public async Task AnalyticsDefaultsOffForNewAndExistingInstallsAndPersistsConsentChanges()
    {
        var paths = new AppDataPaths(_rootPath);
        var repo = new JsonSettingsRepository(paths);
        var preference = new UsageAnalyticsPreference(paths);
        Assert.False(preference.IsEnabled);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, """{"hasCompletedOnboarding":true}""");
        var settings = await repo.LoadAsync(default);
        Assert.False(preference.IsEnabled);
        preference.SetEnabled(true);
        Assert.True(new UsageAnalyticsPreference(paths).IsEnabled);
        preference.SetEnabled(false);
        await repo.SaveAsync(settings, default);
        Assert.False(new UsageAnalyticsPreference(paths).IsEnabled);
    }

    [Fact]
    public async Task AnalyticsEnabled_DefaultsOnPersistsOptOutAndDefaultsForLegacySettings()
    {
        var paths = new AppDataPaths(_rootPath);
        var repository = new JsonSettingsRepository(paths);

        Assert.True((await repository.LoadAsync(CancellationToken.None)).AnalyticsEnabled);

        await repository.SaveAsync(ShrutiSettings.Default with { AnalyticsEnabled = false }, CancellationToken.None);
        Assert.False((await repository.LoadAsync(CancellationToken.None)).AnalyticsEnabled);

        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"selectedModelId\":\"whisper-tiny-en\"}");
        Assert.True((await repository.LoadAsync(CancellationToken.None)).AnalyticsEnabled);
    }

    [Fact]
    public async Task CorrectionObservationUpgradesOffAndPersistsTheConfiguredWindow()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{}");
        var repo = new JsonSettingsRepository(paths);
        var settings = await repo.LoadAsync(default);
        Assert.False(settings.SuggestDictionaryCorrections);
        Assert.Equal(5, settings.CorrectionWindowSeconds);
        await repo.SaveAsync(settings with { SuggestDictionaryCorrections = true, CorrectionWindowSeconds = 17 }, default);
        var updated = await repo.LoadAsync(default);
        Assert.True(updated.SuggestDictionaryCorrections);
        Assert.Equal(17, updated.CorrectionWindowSeconds);
    }

    [Fact]
    public async Task FloatingBarMonitors_PersistSelectionAcrossModeChangesAndOtherSettingsUpdates()
    {
        var paths = new AppDataPaths(_rootPath);
        var repository = new JsonSettingsRepository(paths);
        await repository.SaveAsync(ShrutiSettings.Default with
        {
            ShowFloatingBarOnAllMonitors = true,
            FloatingBarMonitorId = @"\\?\DISPLAY#external-monitor"
        }, default);
        var loaded = await new JsonSettingsRepository(paths).LoadAsync(default);
        Assert.True(loaded.ShowFloatingBarOnAllMonitors);
        Assert.Equal(@"\\?\DISPLAY#external-monitor", loaded.FloatingBarMonitorId);
        await repository.SaveAsync(loaded with { ShowFloatingBarOnAllMonitors = false, ThemePreference = AppThemePreference.Dark }, default);
        loaded = await new JsonSettingsRepository(paths).LoadAsync(default);
        Assert.False(loaded.ShowFloatingBarOnAllMonitors);
        Assert.Equal(@"\\?\DISPLAY#external-monitor", loaded.FloatingBarMonitorId);
    }

    [Fact]
    public async Task FloatingBarMonitors_OlderSettingsUseOnePrimaryMonitor()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"showFloatingBar\":true}");
        var loaded = await new JsonSettingsRepository(paths).LoadAsync(default);
        Assert.True(loaded.ShowFloatingBar);
        Assert.False(loaded.ShowFloatingBarOnAllMonitors);
        Assert.Null(loaded.FloatingBarMonitorId);
    }

    [Fact]
    public async Task QualityPreferences_RoundTripAndClampPromptAndTimeout()
    {
        var repository = new JsonSettingsRepository(new AppDataPaths(_rootPath));
        await repository.SaveAsync(ShrutiSettings.Default with
        {
            TranscriptQuality = new()
            {
                EnableLocalModel = true,
                LocalModelPath = "model.gguf",
                LocalRuntimePath = "llama-server.exe",
                MaximumPromptTokens = 9999,
                RefinementTimeout = TimeSpan.FromHours(1)
            }
        }, default);
        var quality = (await repository.LoadAsync(default)).TranscriptQuality;
        Assert.True(quality.EnableLocalModel);
        Assert.Equal("model.gguf", quality.LocalModelPath);
        Assert.Equal("llama-server.exe", quality.LocalRuntimePath);
        Assert.Equal(224, quality.MaximumPromptTokens);
        Assert.Equal(TimeSpan.FromSeconds(10), quality.RefinementTimeout);
    }
    [Fact]
    public async Task FloatingBarVisibility_DefaultsOnAndPersistsOptOut()
    {
        var repository = new JsonSettingsRepository(new AppDataPaths(_rootPath));
        Assert.True((await repository.LoadAsync(CancellationToken.None)).ShowFloatingBar);
        await repository.SaveAsync(ShrutiSettings.Default with { ShowFloatingBar = false }, CancellationToken.None);
        Assert.False((await repository.LoadAsync(CancellationToken.None)).ShowFloatingBar);
    }

    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "Shruti.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DefaultTriggerConfiguration_UsesTheHoldToDictateExperience()
    {
        TriggerConfiguration configuration = ShrutiSettings.Default.TriggerConfiguration;

        Assert.False(configuration.EnableGlobalHotkey);
        Assert.True(configuration.EnablePushToTalk);
        Assert.True(configuration.EnableFloatingButton);
        Assert.False(configuration.EnableFloatingWindowShortcut);
        Assert.Equal("Ctrl+Win+Space", configuration.PushToTalkKey);
        Assert.Null(configuration.FloatingWindowShortcut);
    }

    [Fact]
    public async Task LoadAsync_CreatesTheLocalDataLayoutAndReturnsDefaults()
    {
        var paths = new AppDataPaths(_rootPath);
        var repository = new JsonSettingsRepository(paths);

        ShrutiSettings settings = await repository.LoadAsync(CancellationToken.None);

        Assert.Equal(ShrutiSettings.Default, settings);
        Assert.Equal("tinyasr-en", settings.SelectedModelId);
        Assert.True(Directory.Exists(paths.SettingsDirectory));
        Assert.True(Directory.Exists(paths.RecordingsDirectory));
        Assert.True(Directory.Exists(paths.TranscriptsDirectory));
        Assert.True(Directory.Exists(paths.ModelsDirectory));
        Assert.True(Directory.Exists(paths.ExportsDirectory));
        Assert.True(Directory.Exists(paths.LogsDirectory));
        Assert.False(File.Exists(paths.SettingsFilePath));
    }

    [Fact]
    public async Task SaveAsync_PersistsSettingsAcrossRepositoryInstances()
    {
        var paths = new AppDataPaths(_rootPath);
        var settings = new ShrutiSettings
        {
            AudioInputDeviceId = "usb-microphone",
            SelectedModelId = "whisper-base-en",
            InsertionMode = DictationInsertionMode.PreviewFirst,
            ThemePreference = AppThemePreference.Dark,
            DictateOnTrayLeftClick = true,
            AudioRetentionPolicy = AudioRetentionPolicy.Keep,
            BackendPreference = ComputeBackend.Cpu,
            HasCompletedOnboarding = true,
            TriggerConfiguration = new TriggerConfiguration(
                EnableGlobalHotkey: true,
                EnablePushToTalk: false,
                EnableFloatingButton: false,
                EnableTrayMenu: true,
                HotkeyGesture: "Ctrl+Shift+D",
                PushToTalkKey: "RightAlt")
        };

        await new JsonSettingsRepository(paths).SaveAsync(settings, CancellationToken.None);
        ShrutiSettings loaded = await new JsonSettingsRepository(paths).LoadAsync(CancellationToken.None);

        Assert.Equal(settings, loaded);
        Assert.Contains("usb-microphone", await File.ReadAllTextAsync(paths.SettingsFilePath), StringComparison.Ordinal);
        Assert.Contains("whisper-base-en", await File.ReadAllTextAsync(paths.SettingsFilePath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacySlowTranscriptionPreference_IsDiscardedWhenSettingsAreSaved(bool allowSlowTranscription)
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, JsonSerializer.Serialize(new
        {
            audioInputDeviceId = "usb-microphone",
            allowSlowTranscription
        }));
        var repository = new JsonSettingsRepository(paths);

        ShrutiSettings settings = await repository.LoadAsync(CancellationToken.None);
        await repository.SaveAsync(settings, CancellationToken.None);

        Assert.Equal("usb-microphone", settings.AudioInputDeviceId);
        Assert.DoesNotContain("allowSlowTranscription", await File.ReadAllTextAsync(paths.SettingsFilePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_ThrowsForMalformedSettingsFile()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{ not valid json }");
        var repository = new JsonSettingsRepository(paths);

        await Assert.ThrowsAsync<JsonException>(() => repository.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoadAsync_NormalizesIncompleteSettingsFile()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"triggerConfiguration\":null,\"themePreference\":99}");
        var repository = new JsonSettingsRepository(paths);

        ShrutiSettings settings = await repository.LoadAsync(CancellationToken.None);

        Assert.Equal(ShrutiSettings.Default.ThemePreference, settings.ThemePreference);
        Assert.False(settings.DictateOnTrayLeftClick);
        Assert.Equal(ShrutiSettings.Default.SelectedModelId, settings.SelectedModelId);
        Assert.Equal(ShrutiSettings.Default.BackendPreference, settings.BackendPreference);
        Assert.Equal(ShrutiSettings.Default.TriggerConfiguration, settings.TriggerConfiguration);
    }

    [Fact]
    public async Task LoadAsync_NormalizesBlankSelectedModel()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"selectedModelId\":\"\"}");

        ShrutiSettings settings = await new JsonSettingsRepository(paths).LoadAsync(CancellationToken.None);

        Assert.Equal(ShrutiSettings.Default.SelectedModelId, settings.SelectedModelId);
    }

    [Fact]
    public async Task LoadAsync_NormalizesInvalidBackendPreference()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{\"backendPreference\":99}");

        ShrutiSettings settings = await new JsonSettingsRepository(paths).LoadAsync(CancellationToken.None);

        Assert.Equal(ShrutiSettings.Default.BackendPreference, settings.BackendPreference);
    }

    [Fact]
    public async Task LoadAsync_PreservesFloatingWindowForExistingSettings()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(
            paths.SettingsFilePath,
            """
            {
              "triggerConfiguration": {
                "enableGlobalHotkey": false,
                "enablePushToTalk": true,
                "enableFloatingButton": true,
                "enableTrayMenu": true,
                "hotkeyGesture": "Ctrl+Win+Space",
                "pushToTalkKey": "Ctrl+Win+Space"
              }
            }
            """);

        ShrutiSettings settings = await new JsonSettingsRepository(paths).LoadAsync(CancellationToken.None);

        Assert.True(settings.TriggerConfiguration.EnableFloatingButton);
        Assert.False(settings.TriggerConfiguration.EnableFloatingWindowShortcut);
        Assert.Null(settings.TriggerConfiguration.FloatingWindowShortcut);
    }

    [Fact]
    public async Task SaveAsync_HonorsCancellationBeforeWriting()
    {
        var paths = new AppDataPaths(_rootPath);
        var repository = new JsonSettingsRepository(paths);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repository.SaveAsync(ShrutiSettings.Default, cancellation.Token));

        Assert.False(File.Exists(paths.SettingsFilePath));
    }

    [Fact]
    public void CreateDefault_UsesDataDirectoryEnvironmentVariableWhenProvided()
    {
        AppDataPaths paths = AppDataPaths.CreateDefault(
            name => name == AppDataPaths.DataDirectoryEnvironmentVariable ? _rootPath : null);

        Assert.Equal(Path.GetFullPath(_rootPath), paths.RootPath);
        Assert.Equal(Path.Combine(Path.GetFullPath(_rootPath), "Settings", "settings.json"), paths.SettingsFilePath);
    }

    [Fact]
    public void CreateDefault_FallsBackToUserProfileWhenOverrideIsBlank()
    {
        AppDataPaths paths = AppDataPaths.CreateDefault(_ => "   ");

        string expectedRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            AppDataPaths.PersistentDirectoryName);
        Assert.Equal(Path.GetFullPath(expectedRoot), paths.RootPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
