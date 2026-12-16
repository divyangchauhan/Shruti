using Shruti.Core.Dictation;
using Shruti.Core.TranscriptQuality;
using Shruti.Storage;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class LegacyAppDataMigratorTests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(
        Path.GetTempPath(),
        "shruti-migration-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void DiscoverLegacyRoots_FindsLocalAppDataAndMsixPackageContainersOrderedByRecency()
    {
        string localAppData = Path.Combine(_sandboxRoot, "LocalAppData");
        string targetRoot = Path.Combine(_sandboxRoot, "UserProfile", ".shruti");
        string hostLegacy = Path.Combine(localAppData, "Shruti");
        string storePackageLegacy = Path.Combine(
            localAppData,
            "Packages",
            "DivyangChauhan.Shruti_bmr436f27ets6",
            "LocalCache",
            "Local",
            "Shruti");
        string devPackageLegacy = Path.Combine(
            localAppData,
            "Packages",
            "DivyangChauhan.Shruti_6pfhz29khmbx2",
            "LocalCache",
            "Local",
            "Shruti");
        string unrelatedPackage = Path.Combine(
            localAppData,
            "Packages",
            "OtherVendor.App_12345",
            "LocalCache",
            "Local",
            "Shruti");

        Directory.CreateDirectory(hostLegacy);
        Directory.CreateDirectory(storePackageLegacy);
        Directory.CreateDirectory(devPackageLegacy);
        Directory.CreateDirectory(unrelatedPackage);

        string storeDb = Path.Combine(storePackageLegacy, "shruti.db");
        string hostDb = Path.Combine(hostLegacy, "shruti.db");
        File.WriteAllText(storeDb, "store");
        File.WriteAllText(hostDb, "host");
        File.SetLastWriteTimeUtc(storeDb, new DateTime(2026, 12, 14, 17, 20, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(hostDb, new DateTime(2026, 12, 16, 15, 29, 0, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(devPackageLegacy, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc));

        IReadOnlyList<string> discovered = LegacyAppDataMigrator.DiscoverLegacyRoots(localAppData, targetRoot);

        Assert.Equal(3, discovered.Count);
        Assert.Equal(Path.GetFullPath(hostLegacy), discovered[0]);
        Assert.Equal(Path.GetFullPath(storePackageLegacy), discovered[1]);
        Assert.Equal(Path.GetFullPath(devPackageLegacy), discovered[2]);
    }

    [Fact]
    public async Task Migrate_MergesHistoryDictionarySnippetsSettingsAndFilesAcrossMultipleLegacySources()
    {
        string localAppData = Path.Combine(_sandboxRoot, "LocalAppData");
        string userProfile = Path.Combine(_sandboxRoot, "UserProfile");
        string storeRoot = Path.Combine(
            localAppData,
            "Packages",
            "DivyangChauhan.Shruti_bmr436f27ets6",
            "LocalCache",
            "Local",
            "Shruti");
        string hostRoot = Path.Combine(localAppData, "Shruti");

        var storePaths = new AppDataPaths(storeRoot);
        var hostPaths = new AppDataPaths(hostRoot);
        storePaths.EnsureCreated();
        hostPaths.EnsureCreated();

        // Populate Store MSIX legacy data (older, richer history + recording + dictionary + snippet + model).
        var storeHistory = new TranscriptHistoryRepository(storePaths);
        Guid storeTranscriptId = Guid.NewGuid();
        string recordingFileName = $"Dictation-{storeTranscriptId:N}.wav";
        await File.WriteAllBytesAsync(Path.Combine(storePaths.RecordingsDirectory, recordingFileName), [1, 2, 3, 4]);
        await storeHistory.SaveAsync(new DictationRunResult(
            DictationRunOutcome.Inserted,
            [],
            null,
            TranscriptResult.FromText("Store transcript one"))
        {
            Id = storeTranscriptId,
            CreatedAtUtc = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero),
            RecordingFileName = recordingFileName
        });

        var storeVocab = new SqliteVocabularyRepository(storePaths);
        await storeVocab.SaveVocabularyAsync(
            new VocabularyEntry(Guid.NewGuid(), "en", "Shruti", DateTimeOffset.UtcNow),
            CancellationToken.None);
        await storeVocab.SaveCorrectionAsync(
            new CorrectionRule(Guid.NewGuid(), "en", "shruty", "Shruti", DateTimeOffset.UtcNow),
            CancellationToken.None);

        var storeSnippets = new SqliteSnippetRepository(storePaths);
        await storeSnippets.SaveAsync(
            new TranscriptSnippet(Guid.NewGuid(), "en", "my email", "test@example.com"),
            CancellationToken.None);

        string storeModelFile = Path.Combine(storePaths.ModelsDirectory, "ggml-tiny.en.bin");
        await File.WriteAllTextAsync(storeModelFile, "fake-whisper-model");
        await File.WriteAllTextAsync(Path.Combine(storePaths.ModelsDirectory, "partial.download"), "ignore-me");
        new UsageAnalyticsPreference(storePaths).SetEnabled(true);

        // Populate host LocalAppData legacy data (newer transcript + settings referencing legacy cleanup model path).
        var hostHistory = new TranscriptHistoryRepository(hostPaths);
        Guid hostTranscriptId = Guid.NewGuid();
        await hostHistory.SaveAsync(new DictationRunResult(
            DictationRunOutcome.Inserted,
            [],
            null,
            TranscriptResult.FromText("Host transcript two"))
        {
            Id = hostTranscriptId,
            CreatedAtUtc = new DateTimeOffset(2026, 12, 16, 15, 0, 0, TimeSpan.Zero)
        });

        string cleanupModelRelative = Path.Combine("Models", "Cleanup", "utter-quality.gguf");
        string hostCleanupModel = Path.Combine(hostPaths.RootPath, cleanupModelRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(hostCleanupModel)!);
        await File.WriteAllTextAsync(hostCleanupModel, "fake-cleanup-model");

        var hostSettingsRepo = new JsonSettingsRepository(hostPaths);
        await hostSettingsRepo.SaveAsync(
            ShrutiSettings.Default with
            {
                HasCompletedOnboarding = true,
                SelectedModelId = "whisper-small-en",
                TranscriptQuality = new TranscriptQualitySettings
                {
                    EnableLocalModel = true,
                    LocalModelPath = hostCleanupModel
                }
            },
            CancellationToken.None);

        // Ensure host DB appears newer than store DB.
        File.SetLastWriteTimeUtc(storePaths.DatabaseFilePath, new DateTime(2026, 12, 14, 17, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(hostPaths.DatabaseFilePath, new DateTime(2026, 12, 16, 15, 30, 0, DateTimeKind.Utc));

        // Run default migration targeting userProfile\.shruti.
        LegacyAppDataMigrator.MigrateDefaultIfNeeded(
            _ => null,
            folder => folder switch
            {
                Environment.SpecialFolder.UserProfile => userProfile,
                Environment.SpecialFolder.LocalApplicationData => localAppData,
                _ => throw new ArgumentOutOfRangeException(nameof(folder))
            });

        var targetPaths = new AppDataPaths(Path.Combine(userProfile, AppDataPaths.PersistentDirectoryName));

        // Simulate MSIX uninstall wiping out the Store package container completely.
        Directory.Delete(storeRoot, recursive: true);

        // Verify merged transcription history survived uninstall.
        var targetHistory = new TranscriptHistoryRepository(targetPaths);
        IReadOnlyList<TranscriptHistoryEntry> entries = await targetHistory.ListAsync();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, entry => entry.Id == storeTranscriptId && entry.Text == "Store transcript one" && entry.RecordingFileName == recordingFileName);
        Assert.Contains(entries, entry => entry.Id == hostTranscriptId && entry.Text == "Host transcript two");

        // Verify recording and model files survived Store container deletion (hard link or copy).
        Assert.NotNull(targetHistory.ResolveRecording(storeTranscriptId, recordingFileName));
        Assert.True(File.Exists(Path.Combine(targetPaths.ModelsDirectory, "ggml-tiny.en.bin")));
        Assert.False(File.Exists(Path.Combine(targetPaths.ModelsDirectory, "partial.download")));
        Assert.True(File.Exists(Path.Combine(targetPaths.RootPath, cleanupModelRelative)));

        // Verify vocabulary, corrections, snippets, and analytics preference were merged.
        var targetVocab = new SqliteVocabularyRepository(targetPaths);
        Assert.Single(await targetVocab.ListVocabularyAsync("en", CancellationToken.None));
        Assert.Single(await targetVocab.ListCorrectionsAsync("en", CancellationToken.None));
        var targetSnippets = new SqliteSnippetRepository(targetPaths);
        Assert.Single(await targetSnippets.ListAsync("en", CancellationToken.None));
        Assert.True(new UsageAnalyticsPreference(targetPaths).IsEnabled);

        // Verify settings came from the newest source and LocalModelPath was rewritten to target root.
        ShrutiSettings migratedSettings = await new JsonSettingsRepository(targetPaths).LoadAsync(CancellationToken.None);
        Assert.True(migratedSettings.HasCompletedOnboarding);
        Assert.Equal("whisper-small-en", migratedSettings.SelectedModelId);
        Assert.Equal(Path.Combine(targetPaths.RootPath, cleanupModelRelative), migratedSettings.TranscriptQuality.LocalModelPath);

        // Verify idempotency: deleting an entry in target does NOT resurrect it on a second migration run.
        await targetHistory.DeleteAsync(hostTranscriptId);
        LegacyAppDataMigrator.MigrateDefaultIfNeeded(
            _ => null,
            folder => folder switch
            {
                Environment.SpecialFolder.UserProfile => userProfile,
                Environment.SpecialFolder.LocalApplicationData => localAppData,
                _ => throw new ArgumentOutOfRangeException(nameof(folder))
            });

        IReadOnlyList<TranscriptHistoryEntry> entriesAfterSecondRun = await targetHistory.ListAsync();
        Assert.Single(entriesAfterSecondRun);
        Assert.Equal(storeTranscriptId, entriesAfterSecondRun[0].Id);
    }

    [Fact]
    public async Task MigrateDefaultIfNeeded_SkipsMigrationWhenDataDirectoryOverrideIsSet()
    {
        string localAppData = Path.Combine(_sandboxRoot, "LocalAppData");
        string userProfile = Path.Combine(_sandboxRoot, "UserProfile");
        string isolatedRoot = Path.Combine(_sandboxRoot, "Isolated");
        var legacyPaths = new AppDataPaths(Path.Combine(localAppData, "Shruti"));
        legacyPaths.EnsureCreated();

        await new TranscriptHistoryRepository(legacyPaths).SaveAsync(new DictationRunResult(
            DictationRunOutcome.CopyOnly,
            [],
            null,
            TranscriptResult.FromText("Real user transcript")));

        LegacyAppDataMigrator.MigrateDefaultIfNeeded(
            name => name == AppDataPaths.DataDirectoryEnvironmentVariable ? isolatedRoot : null,
            folder => folder switch
            {
                Environment.SpecialFolder.UserProfile => userProfile,
                Environment.SpecialFolder.LocalApplicationData => localAppData,
                _ => throw new ArgumentOutOfRangeException(nameof(folder))
            });

        Assert.False(Directory.Exists(Path.Combine(userProfile, AppDataPaths.PersistentDirectoryName)));
        Assert.False(Directory.Exists(isolatedRoot));
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }
}
