namespace Shruti.Storage;

public sealed class AppDataPaths
{
    public const string DataDirectoryEnvironmentVariable = "SHRUTI_DATA_DIR";
    public const string PersistentDirectoryName = ".shruti";
    public const string LegacyDirectoryName = "Shruti";
    public const string PackageFamilyPrefix = "DivyangChauhan.Shruti_";

    public AppDataPaths(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        RootPath = Path.GetFullPath(rootPath);
        SettingsDirectory = Path.Combine(RootPath, "Settings");
        RecordingsDirectory = Path.Combine(RootPath, "Recordings");
        TranscriptsDirectory = Path.Combine(RootPath, "Transcripts");
        ModelsDirectory = Path.Combine(RootPath, "Models");
        ExportsDirectory = Path.Combine(RootPath, "Exports");
        LogsDirectory = Path.Combine(RootPath, "Logs");
    }

    public string RootPath { get; }

    public string SettingsDirectory { get; }

    public string RecordingsDirectory { get; }

    public string TranscriptsDirectory { get; }

    public string ModelsDirectory { get; }

    public string ExportsDirectory { get; }

    public string LogsDirectory { get; }

    public string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public string AnalyticsStateFilePath => Path.Combine(SettingsDirectory, "analytics.json");

    public string DiagnosticLogFilePath => Path.Combine(LogsDirectory, "diagnostics.jsonl");

    public string DatabaseFilePath => Path.Combine(RootPath, "shruti.db");

    public string CloudApiKeyStorePath => Path.Combine(SettingsDirectory, "cloud-api-keys.dat");

    public static AppDataPaths CreateDefault()
    {
        return CreateDefault(Environment.GetEnvironmentVariable, Environment.GetFolderPath);
    }

    public static AppDataPaths CreateDefault(Func<string, string?> getEnvironmentVariable)
    {
        return CreateDefault(getEnvironmentVariable, Environment.GetFolderPath);
    }

    public static AppDataPaths CreateDefault(
        Func<string, string?> getEnvironmentVariable,
        Func<Environment.SpecialFolder, string> getFolderPath)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(getFolderPath);

        string? overrideRoot = getEnvironmentVariable(DataDirectoryEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return new AppDataPaths(overrideRoot.Trim());
        }

        string userProfile = getFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            throw new InvalidOperationException("Windows user profile directory is unavailable.");
        }

        return new AppDataPaths(Path.Combine(userProfile, PersistentDirectoryName));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(SettingsDirectory);
        Directory.CreateDirectory(RecordingsDirectory);
        Directory.CreateDirectory(TranscriptsDirectory);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(ExportsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
