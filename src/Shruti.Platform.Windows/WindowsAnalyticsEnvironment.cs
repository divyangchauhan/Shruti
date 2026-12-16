using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace Shruti.Platform.Windows;

public static class WindowsAnalyticsEnvironment
{
    private const int ErrorInsufficientBuffer = 122;

    public static bool IsPackaged()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result == ErrorInsufficientBuffer;
    }

    public static string DetectChannel()
    {
        bool isPackaged = IsPackaged();
        string? processPath = Environment.ProcessPath;
        string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        bool hasMsiMarker = !isPackaged && HasMsiRegistryMarker();
        return DetectChannel(isPackaged, processPath, localAppData, hasMsiMarker);
    }

    public static string DetectChannel(
        bool isPackaged,
        string? processPath,
        string? localAppDataPath,
        bool hasMsiRegistryMarker)
    {
        if (isPackaged)
        {
            return "store";
        }

        string exeLower = (processPath ?? string.Empty).ToLowerInvariant();
        if (exeLower.Contains("\\scoop\\apps\\", StringComparison.Ordinal))
        {
            return "scoop";
        }

        if (exeLower.Contains("\\microsoft\\winget\\", StringComparison.Ordinal))
        {
            return "winget";
        }

        if (!string.IsNullOrWhiteSpace(localAppDataPath))
        {
            string localMsiDir = $"{localAppDataPath.TrimEnd('\\').ToLowerInvariant()}\\shruti\\";
            if (exeLower.StartsWith(localMsiDir, StringComparison.Ordinal))
            {
                return "msi";
            }
        }

        if (hasMsiRegistryMarker)
        {
            return "msi";
        }

        return "portable";
    }

    public static string DetectOs()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? buildNumber = key?.GetValue("CurrentBuildNumber") as string;
            return DetectOsFromBuildNumber(buildNumber);
        }
        catch
        {
            return "windows";
        }
    }

    public static string DetectOsFromBuildNumber(string? buildNumber)
    {
        if (string.IsNullOrWhiteSpace(buildNumber))
        {
            return "windows";
        }

        if (!int.TryParse(buildNumber.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int build) ||
            build <= 0)
        {
            return "windows";
        }

        return build >= 22_000 ? "win11" : "win10";
    }

    public static string DetectAppVersion(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        if (IsPackaged())
        {
            try
            {
                PackageVersion packageVersion = Package.Current.Id.Version;
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}.{packageVersion.Revision}");
            }
            catch
            {
                // Fall back to assembly version if package metadata cannot be queried.
            }
        }

        string? informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            int plusIndex = informationalVersion.IndexOf('+', StringComparison.Ordinal);
            string normalized = plusIndex >= 0
                ? informationalVersion[..plusIndex]
                : informationalVersion;
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized.Trim();
            }
        }

        return assembly.GetName().Version?.ToString() ?? "0.0.0";
    }

    private static bool HasMsiRegistryMarker()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Shruti");
            object? value = key?.GetValue("InstallFolder");
            return value is int marker && marker == 1;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
