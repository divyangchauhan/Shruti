using Shruti.Core.Dictation;
using Shruti.Core.TranscriptQuality;
using Shruti.Storage;
using Shruti.TranscriptQuality;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class TranscriptLibraryTests : IDisposable
{
    private readonly AppDataPaths _paths = new(Path.Combine(Path.GetTempPath(), "shruti-library-tests", Guid.NewGuid().ToString("N")));
    public void Dispose() { if (Directory.Exists(_paths.RootPath)) Directory.Delete(_paths.RootPath, true); }

    [Fact]
    public async Task History_PersistsSearchesUpdatesAndDeletesWithoutCountingSilence()
    {
        var repository = new TranscriptHistoryRepository(_paths);
        var raw = TranscriptResult.FromText("hello um world");
        var result = new DictationRunResult(DictationRunOutcome.CopyOnly, [], null, TranscriptResult.FromText("Hello world"))
        { RefinedTranscript = new(raw, "Hello world", [new("filler", 6, 3, "")], false), AudioDuration = TimeSpan.FromSeconds(2) };
        await repository.SaveAsync(result);
        await repository.SaveAsync(result);
        await repository.SaveAsync(result with { Id = Guid.NewGuid(), Outcome = DictationRunOutcome.NoSpeech });
        await repository.SaveAsync(result with { Id = Guid.NewGuid(), Transcript = TranscriptResult.FromText(" ") });
        var rows = await new TranscriptHistoryRepository(_paths).ListAsync("WORLD");
        Assert.Single(rows); Assert.Equal(raw.Text, rows[0].RawText); Assert.Equal(2, rows[0].Words);
        Assert.Empty(await repository.ListAsync("%"));
        var stats = await repository.GetInsightsAsync();
        Assert.Equal(1, stats.Dictations); Assert.Equal(2, stats.Words); Assert.Equal(2, stats.AudioSeconds); Assert.Single(stats.Activity);
        await repository.SaveAsync(result with { Transcript = TranscriptResult.FromText("Edited preview text") });
        Assert.Equal(3, (await repository.GetInsightsAsync()).Words);
        Assert.Equal(raw.Text, (await repository.ListAsync())[0].RawText);
        await repository.DeleteAsync(result.Id);
        Assert.Equal(0, (await repository.GetInsightsAsync()).Dictations);
        await repository.SaveAsync(result);
        await repository.DeleteAsync(null);
        Assert.Empty(await repository.ListAsync());
    }

    [Fact]
    public async Task ExistingHistoryNeedsAnExplicitRecordingLinkAndKeepsItsWavOnDelete()
    {
        _paths.EnsureCreated();
        var id = Guid.NewGuid();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_paths.DatabaseFilePath};Pooling=False"))
        {
            await db.OpenAsync();
            using var old = db.CreateCommand();
            old.CommandText = """
                CREATE TABLE transcript_history (id TEXT PRIMARY KEY, created_at_utc TEXT NOT NULL, text TEXT NOT NULL,
                    raw_text TEXT NOT NULL, process_name TEXT NULL, audio_seconds REAL NULL, words INTEGER NOT NULL, edits INTEGER NOT NULL);
                INSERT INTO transcript_history VALUES ($id,'2026-01-01T00:00:00Z','Hello','hello',NULL,1,1,0);
                """;
            old.Parameters.AddWithValue("$id", id.ToString("D"));
            await old.ExecuteNonQueryAsync();
        }
        var repo = new TranscriptHistoryRepository(_paths);
        string legacy = $"Dictation-20260101-000000-{Guid.NewGuid():N}.wav";
        string path = Path.Combine(_paths.RecordingsDirectory, legacy);
        await File.WriteAllBytesAsync(path, [1]);
        Assert.Null(Assert.Single(await repo.ListAsync()).RecordingFileName);
        Assert.Equal(legacy, Assert.Single(repo.ListLegacyRecordings()));
        await repo.SetLegacyRecordingAsync(id, legacy);
        Assert.Equal(legacy, Assert.Single(await repo.ListAsync()).RecordingFileName);
        Assert.Equal(path, repo.ResolveRecording(id, legacy));
        Assert.Null(repo.ResolveRecording(id, "../" + legacy));
        var other = new DictationRunResult(DictationRunOutcome.CopyOnly, [], null, TranscriptResult.FromText("other"));
        await repo.SaveAsync(other);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => repo.SetLegacyRecordingAsync(other.Id, legacy));
        await repo.SetLegacyRecordingAsync(id, null);
        await repo.SetLegacyRecordingAsync(other.Id, legacy);
        await repo.DeleteAsync(other.Id);
        Assert.True(File.Exists(path));
        await repo.SetLegacyRecordingAsync(id, legacy);
        File.Delete(path);
        Assert.Null(repo.ResolveRecording(id, legacy));
    }

    [Fact]
    public async Task TrainingRetriesReuseTheReceiptOnlyForTheSameReviewedPair()
    {
        var repo = new TranscriptHistoryRepository(_paths);
        var result = new DictationRunResult(DictationRunOutcome.PreviewRequired, [], null, TranscriptResult.FromText("raw"));
        await repo.SaveAsync(result);
        var receipt = await repo.GetOrCreateTrainingReceiptAsync(result.Id, [1, 2], "reviewed");
        var reopened = new TranscriptHistoryRepository(_paths);
        Assert.Equal(receipt, await reopened.GetOrCreateTrainingReceiptAsync(result.Id, [1, 2], "reviewed"));
        Assert.NotEqual(receipt, await reopened.GetOrCreateTrainingReceiptAsync(result.Id, [1, 2], "changed"));
        Assert.NotEqual(receipt, await reopened.GetOrCreateTrainingReceiptAsync(result.Id, [2, 1], "reviewed"));
        await repo.DeleteAsync(result.Id);
        await repo.SaveAsync(result);
        Assert.NotEqual(receipt, await repo.GetOrCreateTrainingReceiptAsync(result.Id, [1, 2], "reviewed"));
    }

    [Fact]
    public async Task AutomaticRecordingLinkSurvivesPreviewEditsAndCannotBeReassigned()
    {
        var repo = new TranscriptHistoryRepository(_paths);
        var result = new DictationRunResult(DictationRunOutcome.PreviewRequired, [], null, TranscriptResult.FromText("test"));
        string name = $"Dictation-{result.Id:N}.wav";
        await repo.SaveAsync(result with { RecordingFileName = name });
        await repo.SaveAsync(result with { Outcome = DictationRunOutcome.Inserted, Transcript = TranscriptResult.FromText("edited") });
        var row = Assert.Single(await repo.ListAsync());
        Assert.Equal(name, row.RecordingFileName);
        Assert.Equal("edited", row.Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SetLegacyRecordingAsync(result.Id, null));
    }

    [Theory]
    [InlineData("Send it to Shruti.", true)]
    [InlineData("Send it to Shruti!", false)]
    [InlineData("Send it to Shurti.", false)]
    [InlineData("Send it to Shru2.", false)]
    [InlineData("Send it to the team.", false)]
    public void ExternalEditOnlySuggestsOneChangedWord(string edited, bool expected)
    {
        var result = PreviewCorrectionSuggestion.Create("Send it to Shurti.", edited, requireSingleWordEdit: true);
        Assert.Equal(expected ? new PreviewCorrectionSuggestion("Shurti", "Shruti") : null, result);
    }

    [Fact]
    public async Task Dictionary_EditKeepsIdentity()
    {
        var repository = new SqliteVocabularyRepository(_paths);
        var entry = new VocabularyEntry(Guid.NewGuid(), "en", "Shruti", DateTimeOffset.UtcNow);
        await repository.SaveVocabularyAsync(entry, default);
        await repository.SaveVocabularyAsync(entry with { Term = "OpenVINO" }, default);
        Assert.Equal("OpenVINO", Assert.Single(await repository.ListVocabularyAsync("en", default)).Term);
        var rule = new CorrectionRule(Guid.NewGuid(), "en", "cloud", "Claude", DateTimeOffset.UtcNow);
        await repository.SaveCorrectionAsync(rule, default);
        await repository.SaveCorrectionAsync(rule with { HeardText = "clawed" }, default);
        Assert.Equal("clawed", Assert.Single(await repository.ListCorrectionsAsync("en", default)).HeardText);
    }

    [Fact]
    public async Task Snippets_PersistEditAndEnforceUniqueNormalizedTriggers()
    {
        var repository = new SqliteSnippetRepository(_paths);
        var snippet = new TranscriptSnippet(Guid.NewGuid(), "en", "my link", "https://example.com/Exact_Case\nsecond line");
        await repository.SaveAsync(snippet, default);
        Assert.Equal(snippet, Assert.Single(await new SqliteSnippetRepository(_paths).ListAsync("en", default)));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => repository.SaveAsync(snippet with { Id = Guid.NewGuid(), Phrase = "MY   LINK" }, default));
        await repository.SaveAsync(snippet with { Phrase = "my website" }, default);
        Assert.Equal("my website", Assert.Single(await repository.ListAsync("en", default)).Phrase);
        Assert.Empty(await repository.ListAsync("fr", default));
        await repository.DeleteAsync(snippet.Id, default);
        Assert.Empty(await repository.ListAsync("en", default));
    }

    [Theory]
    [InlineData("My EMAIL address.", "Exact.Case@example.com")]
    [InlineData("Send it to my email address please.", "Send it to Exact.Case@example.com please.")]
    [InlineData("my emails address", "My emails address")]
    [InlineData("\"my email address\"", "\"my email address\"")]
    [InlineData("", "")]
    public async Task Snippets_UseWholePhrasesAndPreserveSavedText(string input, string expected)
    {
        var snippets = new SqliteSnippetRepository(_paths);
        await snippets.SaveAsync(new(Guid.NewGuid(), "en", "my email", "wrong short match"), default);
        await snippets.SaveAsync(new(Guid.NewGuid(), "en", "my email address", "Exact.Case@example.com"), default);
        using var pipeline = new TranscriptQualityPipeline(new SqliteVocabularyRepository(_paths), snippets: snippets);
        await using var session = await pipeline.BeginAsync(null, new() { EnableLocalModel = false, CleanupMode = TranscriptCleanupMode.Light }, default);
        var result = await session.RefineAsync(TranscriptResult.FromText(input), default);
        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public async Task Snippets_DoNotRunCleanupOrRecursiveExpansionOnSavedContents()
    {
        var snippets = new SqliteSnippetRepository(_paths);
        const string body = "new line, two actually three\nmy link\nhttps://example.com/Case";
        await snippets.SaveAsync(new(Guid.NewGuid(), "en", "my signature", body), default);
        await snippets.SaveAsync(new(Guid.NewGuid(), "en", "my link", "should not expand"), default);
        using var pipeline = new TranscriptQualityPipeline(new SqliteVocabularyRepository(_paths), snippets: snippets);
        await using var session = await pipeline.BeginAsync(null, new() { EnableLocalModel = false, CleanupMode = TranscriptCleanupMode.Light }, default);
        var result = await session.RefineAsync(TranscriptResult.FromText("my signature."), default);
        Assert.Equal(body, result.Text);
        Assert.Contains(result.Edits, e => e.Rule == "snippet");
    }

    [Fact]
    public async Task Snippets_RejectModelEditsThatChangeAPlaceholder()
    {
        var snippets = new SqliteSnippetRepository(_paths);
        await snippets.SaveAsync(new(Guid.NewGuid(), "en", "my link", "https://example.com/Exact"), default);
        var editor = new PlaceholderChangingEditor();
        using var pipeline = new TranscriptQualityPipeline(new SqliteVocabularyRepository(_paths), null, editor, snippets);
        await using var session = await pipeline.BeginAsync(null, new() { EnableLocalModel = true, CleanupMode = TranscriptCleanupMode.Light }, default);
        var result = await session.RefineAsync(TranscriptResult.FromText("Send my link please."), default);
        Assert.Equal("Send https://example.com/Exact please.", result.Text);
        Assert.Equal(1, editor.Calls);
        Assert.DoesNotContain("shruti_snippet_", result.Text);
    }

    private sealed class PlaceholderChangingEditor : ILocalTranscriptEditor
    {
        public int Calls { get; private set; }
        public Task PrepareAsync(TranscriptQualitySettings settings, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<ProposedTranscriptEdit>> ProposeAsync(string text, IReadOnlyList<string> protectedTerms,
            TranscriptAppCategory category, TranscriptQualitySettings settings, CancellationToken token)
        {
            Calls++;
            var marker = protectedTerms.Single(t => t.StartsWith("shruti_snippet_", StringComparison.Ordinal));
            return Task.FromResult<IReadOnlyList<ProposedTranscriptEdit>>([new(marker, "another link", "grammar")]);
        }
    }
}
