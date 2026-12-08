namespace Shruti.Models;

public enum LocalCleanupProtocol { QwenJson, Utter, WhisperNow }

public sealed class LocalCleanupModel
{
    public static LocalCleanupModel Qwen { get; } = new(
        "Qwen3.5-2B", "1.3 GB · English", "qwen3.5-2b-q4_k_m.gguf",
        "zanish-labs/qwen3.5-2b-q4_k_m-gguf", "56c1090cf58b925e3bf23eb8731781e4d9c9029c",
        "92b61f139fbae199718c0c283df25cb619b1cc57e71faaae5a9a6b06a1842dda", "LICENSE", "Qwen-LICENSE.txt");

    public static LocalCleanupModel Utter { get; } = new(
        "Utter Mini 1B", "720 MB · English", "utter-mini-v1-q4_0.gguf",
        "ductai199x/utter", "5c5b6e0e9d3d1eeca81e5f19908d640b1dbb2212",
        "8cd6850731222133a727ef163f1ad9bb8e7e1d4e8949ac84b829ac6eedbb8dc4", "LICENSE.md", "Utter-LICENSE.txt",
        LocalCleanupProtocol.Utter);

    public static LocalCleanupModel UtterQuality { get; } = new(
        "Utter Quality v2 Q4", "5.15 GB · English", "utter-quality-v2-q4_0.gguf",
        "ductai199x/utter", "5c5b6e0e9d3d1eeca81e5f19908d640b1dbb2212",
        "3e7629c1d3b1a7124388ea3afb5210378ce429fc623e9330b994c351f17d2d58", "LICENSE.md", "Utter-Quality-LICENSE.txt",
        LocalCleanupProtocol.Utter, minimumRefinementSeconds: 30);

    public static LocalCleanupModel WhisperNow { get; } = new(
        "WhisperNow Qwen3.5-4B Q8", "4.48 GB · English", "whispernow-qwen3.5-4b-q8_0.gguf",
        "category271/whispernow-qwen3.5-4b", "918713b9369a3cc12ea4f2e86468ecdb7e6a5411",
        "1abff662c684473823b5e042c2aa806fdfc5b00981fcb5cae818e2ec7d58d963", "LICENSE", "WhisperNow-LICENSE.txt",
        LocalCleanupProtocol.WhisperNow, minimumRefinementSeconds: 30, downloadFileName: "model-Q8_0.gguf");

    public static IReadOnlyList<LocalCleanupModel> All { get; } = [Qwen, Utter, UtterQuality, WhisperNow];

    public string Name { get; }
    public string Details { get; }
    public string FileName { get; }
    public Uri DownloadUri { get; }
    public Uri LicenseUri { get; }
    public LocalCleanupProtocol Protocol { get; }
    private TimeSpan MinimumRefinementTimeout { get; }
    internal string Sha256 { get; }
    internal string LicenseFileName { get; }

    private LocalCleanupModel(string name, string details, string fileName, string repository, string revision,
        string sha256, string license, string licenseFileName, LocalCleanupProtocol protocol = LocalCleanupProtocol.QwenJson,
        int minimumRefinementSeconds = 0, string? downloadFileName = null)
    {
        Name = name;
        Details = details;
        FileName = fileName;
        Sha256 = sha256;
        LicenseFileName = licenseFileName;
        Protocol = protocol;
        MinimumRefinementTimeout = TimeSpan.FromSeconds(minimumRefinementSeconds);
        DownloadUri = new($"https://huggingface.co/{repository}/resolve/{revision}/{downloadFileName ?? fileName}");
        LicenseUri = new($"https://huggingface.co/{repository}/raw/{revision}/{license}");
    }

    public TimeSpan GetRefinementTimeout(TimeSpan configuredTimeout) =>
        configuredTimeout < MinimumRefinementTimeout ? MinimumRefinementTimeout : configuredTimeout;

    // Existing installations store a path. Keep the original Qwen protocol for legacy filenames.
    public static LocalCleanupModel FromPath(string? path)
    {
        string? fileName = Path.GetFileName(path);
        return All.FirstOrDefault(model => string.Equals(fileName, model.FileName, StringComparison.OrdinalIgnoreCase)) ?? Qwen;
    }
}
