using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Shruti.Core.Dictation;

namespace Shruti.Storage;

public sealed record TranscriptHistoryEntry(Guid Id, DateTimeOffset CreatedAtUtc, string Text, string RawText,
    string? ProcessName, double? AudioSeconds, int Words, int Edits, string? RecordingFileName = null);
public sealed record HistoryActivity(DateOnly Date, int Dictations, int Words);
public sealed record HistoryAppUsage(string Name, int Dictations);
public sealed record TranscriptInsights(int Dictations, int Words, double AudioSeconds, int Edits,
    IReadOnlyList<HistoryActivity> Activity, IReadOnlyList<HistoryAppUsage> Apps);

public sealed class TranscriptHistoryRepository(AppDataPaths paths)
{
    private async Task<SqliteConnection> OpenAsync()
    {
        Directory.CreateDirectory(paths.RootPath);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = paths.DatabaseFilePath, Pooling = false, ForeignKeys = true }.ToString());
        try
        {
            await connection.OpenAsync().ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA secure_delete=ON;
                CREATE TABLE IF NOT EXISTS transcript_history (
                    id TEXT PRIMARY KEY, created_at_utc TEXT NOT NULL, text TEXT NOT NULL, raw_text TEXT NOT NULL,
                    process_name TEXT NULL, audio_seconds REAL NULL, words INTEGER NOT NULL, edits INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_history_date ON transcript_history(created_at_utc DESC);
                CREATE TABLE IF NOT EXISTS transcript_recordings (
                    transcript_id TEXT PRIMARY KEY REFERENCES transcript_history(id) ON DELETE CASCADE,
                    file_name TEXT NOT NULL COLLATE NOCASE UNIQUE);
                CREATE TABLE IF NOT EXISTS training_receipts (
                    transcript_id TEXT NOT NULL REFERENCES transcript_history(id) ON DELETE CASCADE,
                    sample_hash BLOB NOT NULL, receipt TEXT NOT NULL,
                    PRIMARY KEY (transcript_id, sample_hash));
                """;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            return connection;
        }
        catch { await connection.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task SaveAsync(DictationRunResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Transcript?.Text) || result.Outcome is
            DictationRunOutcome.NoSpeech or DictationRunOutcome.Failed or DictationRunOutcome.Cancelled) return;
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO transcript_history VALUES ($id,$date,$text,$raw,$process,$seconds,$words,$edits)
            ON CONFLICT(id) DO UPDATE SET text=excluded.text, words=excluded.words;
            """;
        command.Parameters.AddWithValue("$id", result.Id.ToString("D"));
        command.Parameters.AddWithValue("$date", result.CreatedAtUtc.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$text", result.Transcript.Text);
        command.Parameters.AddWithValue("$raw", result.RefinedTranscript?.Raw.Text ?? result.Transcript.Text);
        command.Parameters.AddWithValue("$process", result.Target?.ProcessName ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$seconds", result.AudioDuration?.TotalSeconds ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$words", Regex.Matches(result.Transcript.Text, @"[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*").Count);
        command.Parameters.AddWithValue("$edits", result.RefinedTranscript?.Edits.Count ?? 0);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        if (result.RecordingFileName is { } name)
        {
            if (name != $"Dictation-{result.Id:N}.wav") throw new InvalidDataException("Unexpected recording name.");
            command.CommandText = "INSERT INTO transcript_recordings VALUES ($id,$name) ON CONFLICT(transcript_id) DO NOTHING";
            command.Parameters.AddWithValue("$name", name);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        transaction.Commit();
    }

    public async Task<IReadOnlyList<TranscriptHistoryEntry>> ListAsync(string search = "", int limit = 100, int offset = 0)
    {
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, created_at_utc, text, raw_text, process_name, audio_seconds, words, edits, file_name
            FROM transcript_history LEFT JOIN transcript_recordings ON transcript_id=id
            WHERE instr(lower(text),lower($search)) > 0 OR $search=''
            ORDER BY created_at_utc DESC, id DESC LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$search", search);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        command.Parameters.AddWithValue("$offset", Math.Max(offset, 0));
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        var rows = new List<TranscriptHistoryEntry>();
        while (await reader.ReadAsync().ConfigureAwait(false))
            rows.Add(new(Guid.Parse(reader.GetString(0)), DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5), reader.GetInt32(6), reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        return rows;
    }

    public async Task<Guid> GetOrCreateTrainingReceiptAsync(Guid transcriptId, byte[] wav, string reviewedText)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(wav);
        hash.AppendData(Encoding.UTF8.GetBytes(reviewedText));
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO training_receipts (transcript_id, sample_hash, receipt) VALUES ($id, $hash, $receipt)
            ON CONFLICT(transcript_id, sample_hash) DO UPDATE SET receipt=training_receipts.receipt
            RETURNING receipt;
            """;
        command.Parameters.AddWithValue("$id", transcriptId.ToString("D"));
        command.Parameters.AddWithValue("$hash", hash.GetHashAndReset());
        command.Parameters.AddWithValue("$receipt", Guid.NewGuid().ToString("D"));
        return Guid.Parse((string)(await command.ExecuteScalarAsync().ConfigureAwait(false))!);
    }

    private static bool IsLegacyRecording(string name) => Regex.IsMatch(name,
        @"\ADictation-[0-9]{8}-[0-9]{6}-[0-9a-fA-F]{32}\.wav\z", RegexOptions.CultureInvariant);

    public string? ResolveRecording(Guid id, string? name)
    {
        if (name is null || (name != $"Dictation-{id:N}.wav" && !IsLegacyRecording(name))) return null;
        string path = Path.Combine(paths.RecordingsDirectory, name);
        return File.Exists(path) ? path : null;
    }

    public IReadOnlyList<string> ListLegacyRecordings() => Directory.Exists(paths.RecordingsDirectory)
        ? Directory.EnumerateFiles(paths.RecordingsDirectory, "Dictation-*.wav")
            .Select(path => Path.GetFileName(path)).Where(IsLegacyRecording).OrderDescending(StringComparer.Ordinal).ToArray()
        : [];

    public async Task SetLegacyRecordingAsync(Guid id, string? name)
    {
        if (name is not null && (!IsLegacyRecording(name) || ResolveRecording(id, name) is null))
            throw new FileNotFoundException("The selected recording is unavailable.");
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        // The WHERE clauses preserve an automatic link if another instance has created one.
        command.CommandText = name is null
            ? "DELETE FROM transcript_recordings WHERE transcript_id=$id AND file_name<>$automatic"
            : """
              INSERT INTO transcript_recordings VALUES ($id,$name)
              ON CONFLICT(transcript_id) DO UPDATE SET file_name=excluded.file_name WHERE file_name<>$automatic
              """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$automatic", $"Dictation-{id:N}.wav");
        if (name is not null) command.Parameters.AddWithValue("$name", name);
        if (await command.ExecuteNonQueryAsync().ConfigureAwait(false) != 1)
            throw new InvalidOperationException("The saved recording link has changed.");
    }

    public async Task<TranscriptInsights> GetInsightsAsync()
    {
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        // Read metadata only. Local date grouping follows the current Windows time zone.
        command.CommandText = "SELECT created_at_utc, process_name, audio_seconds, words, edits FROM transcript_history";
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        int count = 0, words = 0, edits = 0;
        double seconds = 0;
        var days = new Dictionary<DateOnly, (int Count, int Words)>();
        var apps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var date = DateOnly.FromDateTime(DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture).LocalDateTime);
            int rowWords = reader.GetInt32(3);
            count++; words += rowWords; edits += reader.GetInt32(4);
            seconds += reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
            var day = days.GetValueOrDefault(date);
            days[date] = (day.Count + 1, day.Words + rowWords);
            if (!reader.IsDBNull(1))
            {
                string app = reader.GetString(1);
                apps[app] = apps.GetValueOrDefault(app) + 1;
            }
        }
        return new(count, words, seconds, edits,
            days.OrderBy(d => d.Key).Select(d => new HistoryActivity(d.Key, d.Value.Count, d.Value.Words)).ToArray(),
            apps.OrderByDescending(a => a.Value).Select(a => new HistoryAppUsage(a.Key, a.Value)).ToArray());
    }

    public async Task DeleteAsync(Guid? id)
    {
        await using var connection = await OpenAsync().ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = id is null ? "DELETE FROM transcript_history" : "DELETE FROM transcript_history WHERE id=$id";
        if (id is not null) command.Parameters.AddWithValue("$id", id.Value.ToString("D"));
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
