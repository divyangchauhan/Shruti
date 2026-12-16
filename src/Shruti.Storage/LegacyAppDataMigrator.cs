using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Shruti.Storage;

public sealed class LegacyAppDataMigrator
{
    private const string LedgerFileName = ".migrated-sources.json";

    private static readonly string[] ImmutableSubdirectories =
    [
        "Models",
        "Recordings",
        "Transcripts",
        "Exports"
    ];

    private static readonly string[] OptionalSettingsFiles =
    [
        "cloud-api-keys.dat",
        "share-dictation-outcomes"
    ];

    private static readonly JsonSerializerOptions LedgerSerializerOptions = new()
    {
        WriteIndented = true
    };

    public static void MigrateDefaultIfNeeded()
    {
        MigrateDefaultIfNeeded(Environment.GetEnvironmentVariable, Environment.GetFolderPath);
    }

    public static void MigrateDefaultIfNeeded(
        Func<string, string?> getEnvironmentVariable,
        Func<Environment.SpecialFolder, string> getFolderPath)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(getFolderPath);

        // Keep isolated SHRUTI_DATA_DIR runs completely independent of real user data.
        if (!string.IsNullOrWhiteSpace(getEnvironmentVariable(AppDataPaths.DataDirectoryEnvironmentVariable)))
        {
            return;
        }

        AppDataPaths targetPaths = AppDataPaths.CreateDefault(getEnvironmentVariable, getFolderPath);
        string localApplicationData = getFolderPath(Environment.SpecialFolder.LocalApplicationData);
        IReadOnlyList<string> legacyRoots = DiscoverLegacyRoots(localApplicationData, targetPaths.RootPath);
        if (legacyRoots.Count == 0)
        {
            return;
        }

        Migrate(targetPaths, legacyRoots);
    }

    public static IReadOnlyList<string> DiscoverLegacyRoots(string? localApplicationData, string targetRootPath)
    {
        if (string.IsNullOrWhiteSpace(localApplicationData))
        {
            return [];
        }

        string normalizedTarget = NormalizePath(targetRootPath);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedTarget };
        var candidates = new List<string>();

        void TryAddCandidate(string candidatePath)
        {
            if (!Directory.Exists(candidatePath))
            {
                return;
            }

            string normalized = NormalizePath(candidatePath);
            if (seen.Add(normalized))
            {
                candidates.Add(normalized);
            }
        }

        TryAddCandidate(Path.Combine(localApplicationData, AppDataPaths.LegacyDirectoryName));

        string packagesDirectory = Path.Combine(localApplicationData, "Packages");
        if (Directory.Exists(packagesDirectory))
        {
            try
            {
                foreach (string packageDirectory in Directory.EnumerateDirectories(
                    packagesDirectory,
                    $"{AppDataPaths.PackageFamilyPrefix}*"))
                {
                    TryAddCandidate(Path.Combine(
                        packageDirectory,
                        "LocalCache",
                        "Local",
                        AppDataPaths.LegacyDirectoryName));
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return candidates
            .OrderByDescending(GetSourceRecencyUtc)
            .ToArray();
    }

    public static void Migrate(AppDataPaths targetPaths, IEnumerable<string> legacyRoots)
    {
        ArgumentNullException.ThrowIfNull(targetPaths);
        ArgumentNullException.ThrowIfNull(legacyRoots);

        targetPaths.EnsureCreated();
        string normalizedTarget = NormalizePath(targetPaths.RootPath);
        string ledgerPath = Path.Combine(targetPaths.RootPath, LedgerFileName);
        Dictionary<string, MigratedSourceState> ledger = LoadLedger(ledgerPath);
        bool ledgerChanged = false;

        foreach (string rawSource in legacyRoots)
        {
            if (string.IsNullOrWhiteSpace(rawSource) || !Directory.Exists(rawSource))
            {
                continue;
            }

            string sourceRoot = NormalizePath(rawSource);
            if (string.Equals(sourceRoot, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var sourcePaths = new AppDataPaths(sourceRoot);
            (long? dbLength, DateTime? dbLastWriteUtc) = GetDatabaseFingerprint(sourcePaths.DatabaseFilePath);

            if (ledger.TryGetValue(sourceRoot, out MigratedSourceState? existing) &&
                existing.DatabaseLength == dbLength &&
                existing.DatabaseLastWriteUtc == dbLastWriteUtc)
            {
                continue;
            }

            try
            {
                if (File.Exists(sourcePaths.DatabaseFilePath))
                {
                    MergeDatabase(targetPaths, sourcePaths.DatabaseFilePath);
                }

                MigrateSettingsFile(sourcePaths, targetPaths);
                MigrateOptionalSettingsFiles(sourcePaths, targetPaths);
                MigrateImmutableDirectories(sourcePaths, targetPaths);

                ledger[sourceRoot] = new MigratedSourceState(dbLength, dbLastWriteUtc, DateTime.UtcNow);
                ledgerChanged = true;
            }
            catch (Exception)
            {
                // Best-effort per legacy source: never block app startup if a legacy file is locked or unreadable.
            }
        }

        if (ledgerChanged)
        {
            SaveLedger(ledgerPath, ledger);
        }
    }

    private static void MergeDatabase(AppDataPaths targetPaths, string sourceDatabasePath)
    {
        Directory.CreateDirectory(targetPaths.RootPath);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = targetPaths.DatabaseFilePath,
            Pooling = false,
            ForeignKeys = true
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        EnsureTargetSchema(connection);

        using (SqliteCommand attach = connection.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $source AS legacy;";
            attach.Parameters.AddWithValue("$source", sourceDatabasePath);
            attach.ExecuteNonQuery();
        }

        try
        {
            HashSet<string> legacyTables = GetLegacyTableNames(connection);
            using SqliteTransaction transaction = connection.BeginTransaction();

            if (legacyTables.Contains("transcript_history"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.transcript_history (
                        id, created_at_utc, text, raw_text, process_name, audio_seconds, words, edits)
                    SELECT id, created_at_utc, text, raw_text, process_name, audio_seconds, words, edits
                    FROM legacy.transcript_history;
                    """);
            }

            if (legacyTables.Contains("transcript_recordings"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.transcript_recordings (transcript_id, file_name)
                    SELECT r.transcript_id, r.file_name
                    FROM legacy.transcript_recordings r
                    WHERE EXISTS (SELECT 1 FROM main.transcript_history h WHERE h.id = r.transcript_id);
                    """);
            }

            if (legacyTables.Contains("training_receipts"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.training_receipts (transcript_id, sample_hash, receipt)
                    SELECT t.transcript_id, t.sample_hash, t.receipt
                    FROM legacy.training_receipts t
                    WHERE EXISTS (SELECT 1 FROM main.transcript_history h WHERE h.id = t.transcript_id);
                    """);
            }

            if (legacyTables.Contains("vocabulary_entries"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.vocabulary_entries (
                        id, language, term, normalized_term, created_at_utc)
                    SELECT id, language, term, normalized_term, created_at_utc
                    FROM legacy.vocabulary_entries;
                    """);
            }

            if (legacyTables.Contains("correction_rules"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.correction_rules (
                        id, language, heard_text, normalized_heard_text, replacement_text, created_at_utc)
                    SELECT id, language, heard_text, normalized_heard_text, replacement_text, created_at_utc
                    FROM legacy.correction_rules;
                    """);
            }

            if (legacyTables.Contains("snippets"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.snippets (
                        id, language, phrase, normalized_phrase, text)
                    SELECT id, language, phrase, normalized_phrase, text
                    FROM legacy.snippets;
                    """);
            }

            if (legacyTables.Contains("dictation_sessions"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.dictation_sessions (
                        id, started_at_utc, ended_at_utc, source_trigger, target_process_name,
                        target_window_title, model_id, provider_id, backend, language, status)
                    SELECT id, started_at_utc, ended_at_utc, source_trigger, target_process_name,
                        target_window_title, model_id, provider_id, backend, language, status
                    FROM legacy.dictation_sessions;
                    """);
            }

            if (legacyTables.Contains("transcript_segments"))
            {
                ExecuteMerge(connection, transaction, """
                    INSERT OR IGNORE INTO main.transcript_segments (
                        session_id, segment_index, start_ticks, end_ticks, text, confidence)
                    SELECT s.session_id, s.segment_index, s.start_ticks, s.end_ticks, s.text, s.confidence
                    FROM legacy.transcript_segments s
                    WHERE EXISTS (SELECT 1 FROM main.dictation_sessions d WHERE d.id = s.session_id);
                    """);
            }

            transaction.Commit();
        }
        finally
        {
            using SqliteCommand detach = connection.CreateCommand();
            detach.CommandText = "DETACH DATABASE legacy;";
            detach.ExecuteNonQuery();
        }
    }

    private static void EnsureTargetSchema(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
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
            CREATE TABLE IF NOT EXISTS vocabulary_entries (
                id TEXT PRIMARY KEY, language TEXT NOT NULL, term TEXT NOT NULL,
                normalized_term TEXT NOT NULL, created_at_utc TEXT NOT NULL,
                UNIQUE(language, normalized_term));
            CREATE TABLE IF NOT EXISTS correction_rules (
                id TEXT PRIMARY KEY, language TEXT NOT NULL, heard_text TEXT NOT NULL,
                normalized_heard_text TEXT NOT NULL, replacement_text TEXT NOT NULL,
                created_at_utc TEXT NOT NULL, UNIQUE(language, normalized_heard_text));
            CREATE TABLE IF NOT EXISTS snippets (
                id TEXT PRIMARY KEY, language TEXT NOT NULL, phrase TEXT NOT NULL,
                normalized_phrase TEXT NOT NULL, text TEXT NOT NULL,
                UNIQUE(language, normalized_phrase));
            CREATE TABLE IF NOT EXISTS dictation_sessions (
                id TEXT PRIMARY KEY NOT NULL,
                started_at_utc TEXT NOT NULL,
                ended_at_utc TEXT NULL,
                source_trigger TEXT NOT NULL,
                target_process_name TEXT NULL,
                target_window_title TEXT NULL,
                model_id TEXT NULL,
                provider_id TEXT NULL,
                backend TEXT NULL,
                language TEXT NOT NULL,
                status TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS transcript_segments (
                session_id TEXT NOT NULL,
                segment_index INTEGER NOT NULL,
                start_ticks INTEGER NOT NULL,
                end_ticks INTEGER NOT NULL,
                text TEXT NOT NULL,
                confidence REAL NULL,
                PRIMARY KEY (session_id, segment_index),
                FOREIGN KEY (session_id) REFERENCES dictation_sessions(id) ON DELETE CASCADE);
            """;
        command.ExecuteNonQuery();
    }

    private static HashSet<string> GetLegacyTableNames(SqliteConnection connection)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM legacy.sqlite_master WHERE type = 'table';";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static void ExecuteMerge(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void MigrateSettingsFile(AppDataPaths sourcePaths, AppDataPaths targetPaths)
    {
        if (File.Exists(targetPaths.SettingsFilePath) || !File.Exists(sourcePaths.SettingsFilePath))
        {
            return;
        }

        Directory.CreateDirectory(targetPaths.SettingsDirectory);
        string rawJson = File.ReadAllText(sourcePaths.SettingsFilePath);
        string rewrittenJson = RewriteLegacyModelPathsInSettings(rawJson, sourcePaths.RootPath, targetPaths.RootPath);

        string tempPath = $"{targetPaths.SettingsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, rewrittenJson);
            File.Move(tempPath, targetPaths.SettingsFilePath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string RewriteLegacyModelPathsInSettings(string rawJson, string legacyRoot, string targetRoot)
    {
        try
        {
            JsonNode? root = JsonNode.Parse(rawJson);
            if (root is not JsonObject rootObj ||
                rootObj["transcriptQuality"] is not JsonObject qualityObj ||
                qualityObj["localModelPath"]?.GetValue<string>() is not { Length: > 0 } localModelPath)
            {
                return rawJson;
            }

            string normalizedLegacyRoot = NormalizePath(legacyRoot);
            string normalizedModelPath = Path.GetFullPath(localModelPath);
            string? relativePath = null;

            if (normalizedModelPath.StartsWith(normalizedLegacyRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                relativePath = Path.GetRelativePath(normalizedLegacyRoot, normalizedModelPath);
            }
            else
            {
                string legacyMarker = $"{Path.DirectorySeparatorChar}{AppDataPaths.LegacyDirectoryName}{Path.DirectorySeparatorChar}Models{Path.DirectorySeparatorChar}";
                int markerIndex = normalizedModelPath.IndexOf(legacyMarker, StringComparison.OrdinalIgnoreCase);
                if (markerIndex >= 0)
                {
                    relativePath = normalizedModelPath[(markerIndex + AppDataPaths.LegacyDirectoryName.Length + 2)..];
                }
            }

            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return rawJson;
            }

            qualityObj["localModelPath"] = Path.Combine(targetRoot, relativePath);
            return rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException)
        {
            return rawJson;
        }
    }

    private static void MigrateOptionalSettingsFiles(AppDataPaths sourcePaths, AppDataPaths targetPaths)
    {
        foreach (string fileName in OptionalSettingsFiles)
        {
            string sourceFile = Path.Combine(sourcePaths.SettingsDirectory, fileName);
            string targetFile = Path.Combine(targetPaths.SettingsDirectory, fileName);
            if (!File.Exists(sourceFile) || File.Exists(targetFile))
            {
                continue;
            }

            Directory.CreateDirectory(targetPaths.SettingsDirectory);
            File.Copy(sourceFile, targetFile, overwrite: false);
        }
    }

    private static void MigrateImmutableDirectories(AppDataPaths sourcePaths, AppDataPaths targetPaths)
    {
        foreach (string subdirectory in ImmutableSubdirectories)
        {
            string sourceDir = Path.Combine(sourcePaths.RootPath, subdirectory);
            if (!Directory.Exists(sourceDir))
            {
                continue;
            }

            string targetDir = Path.Combine(targetPaths.RootPath, subdirectory);
            foreach (string sourceFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                if (IsTemporaryDownloadFile(sourceFile))
                {
                    continue;
                }

                string relativePath = Path.GetRelativePath(sourceDir, sourceFile);
                string targetFile = Path.Combine(targetDir, relativePath);
                if (File.Exists(targetFile))
                {
                    continue;
                }

                string? targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetParent))
                {
                    Directory.CreateDirectory(targetParent);
                }

                LinkOrCopyFile(sourceFile, targetFile);
            }
        }
    }

    private static bool IsTemporaryDownloadFile(string path)
    {
        return path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".download", StringComparison.OrdinalIgnoreCase);
    }

    private static void LinkOrCopyFile(string sourceFile, string targetFile)
    {
        if (OperatingSystem.IsWindows() && CreateHardLink(targetFile, sourceFile, IntPtr.Zero))
        {
            return;
        }

        File.Copy(sourceFile, targetFile, overwrite: false);
    }

    private static DateTime GetSourceRecencyUtc(string sourceRoot)
    {
        DateTime latest = DateTime.MinValue;
        var paths = new AppDataPaths(sourceRoot);
        foreach (string file in new[] { paths.DatabaseFilePath, paths.SettingsFilePath })
        {
            if (File.Exists(file))
            {
                DateTime writeTime = File.GetLastWriteTimeUtc(file);
                if (writeTime > latest)
                {
                    latest = writeTime;
                }
            }
        }

        return latest == DateTime.MinValue ? Directory.GetLastWriteTimeUtc(sourceRoot) : latest;
    }

    private static (long? Length, DateTime? LastWriteUtc) GetDatabaseFingerprint(string databasePath)
    {
        if (!File.Exists(databasePath))
        {
            return (null, null);
        }

        var info = new FileInfo(databasePath);
        return (info.Length, info.LastWriteTimeUtc);
    }

    private static Dictionary<string, MigratedSourceState> LoadLedger(string ledgerPath)
    {
        if (!File.Exists(ledgerPath))
        {
            return new Dictionary<string, MigratedSourceState>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            string json = File.ReadAllText(ledgerPath);
            Dictionary<string, MigratedSourceState>? parsed =
                JsonSerializer.Deserialize<Dictionary<string, MigratedSourceState>>(json, LedgerSerializerOptions);
            return parsed is null
                ? new Dictionary<string, MigratedSourceState>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, MigratedSourceState>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return new Dictionary<string, MigratedSourceState>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveLedger(string ledgerPath, Dictionary<string, MigratedSourceState> ledger)
    {
        string tempPath = $"{ledgerPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string json = JsonSerializer.Serialize(ledger, LedgerSerializerOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ledgerPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    private sealed record MigratedSourceState(long? DatabaseLength, DateTime? DatabaseLastWriteUtc, DateTime MigratedAtUtc);
}
