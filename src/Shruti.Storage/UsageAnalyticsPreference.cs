namespace Shruti.Storage;

// Only the analytics switch writes this file. A concurrent save of unrelated
// settings cannot restore consent after the user has withdrawn it.
public sealed class UsageAnalyticsPreference(AppDataPaths paths)
{
    private readonly string _consentFile = Path.Combine(paths.SettingsDirectory, "share-dictation-outcomes");

    public bool IsEnabled => File.Exists(_consentFile);

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            Directory.CreateDirectory(paths.SettingsDirectory);
            using var marker = File.Create(_consentFile);
        }
        else
        {
            try { File.Delete(_consentFile); }
            catch (DirectoryNotFoundException) { }
        }
    }
}
