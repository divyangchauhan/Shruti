namespace Shruti.Transcription.CrispAsr;

public static class CrispAsrRuntimePaths
{
    public const string RuntimeFolderName = "CrispAsrRuntime";
    public const string ExecutableName = "crispasr.exe";

    public static string? ResolveExecutablePath(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string full = Path.GetFullPath(configuredPath);
            return File.Exists(full) ? full : null;
        }

        string packagedPath = Path.Combine(AppContext.BaseDirectory, RuntimeFolderName, ExecutableName);
        if (File.Exists(packagedPath))
        {
            return packagedPath;
        }

        return null;
    }
}
