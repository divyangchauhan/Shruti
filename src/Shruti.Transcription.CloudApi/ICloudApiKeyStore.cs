using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Shruti.Transcription.CloudApi;

public interface ICloudApiKeyStore
{
    string? GetApiKey(string providerId);

    bool HasApiKey(string providerId);

    void SetApiKey(string providerId, string apiKey);

    bool DeleteApiKey(string providerId);
}

public sealed class InMemoryCloudApiKeyStore : ICloudApiKeyStore
{
    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);

    public string? GetApiKey(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return _keys.TryGetValue(providerId, out string? key) ? key : null;
    }

    public bool HasApiKey(string providerId) => !string.IsNullOrWhiteSpace(GetApiKey(providerId));

    public void SetApiKey(string providerId, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _keys.Remove(providerId);
            return;
        }

        _keys[providerId] = apiKey.Trim();
    }

    public bool DeleteApiKey(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return _keys.Remove(providerId);
    }
}

/// <summary>
/// Stores Cloud API keys encrypted at rest using Windows DPAPI (CurrentUser scope).
/// Keys are never written to settings.json or application logs.
/// </summary>
public sealed class DpapiCloudApiKeyStore : ICloudApiKeyStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Shruti.CloudApiKeyStore.v1");

    private readonly string _storePath;
    private readonly object _sync = new();

    public DpapiCloudApiKeyStore(string storePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        _storePath = Path.GetFullPath(storePath);
    }

    public string? GetApiKey(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        lock (_sync)
        {
            Dictionary<string, string> map = LoadAllUnlocked();
            return map.TryGetValue(providerId, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : null;
        }
    }

    public bool HasApiKey(string providerId) => !string.IsNullOrWhiteSpace(GetApiKey(providerId));

    public void SetApiKey(string providerId, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        lock (_sync)
        {
            Dictionary<string, string> map = LoadAllUnlocked();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                map.Remove(providerId);
            }
            else
            {
                map[providerId] = apiKey.Trim();
            }

            SaveAllUnlocked(map);
        }
    }

    public bool DeleteApiKey(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        lock (_sync)
        {
            Dictionary<string, string> map = LoadAllUnlocked();
            bool removed = map.Remove(providerId);
            if (removed)
            {
                SaveAllUnlocked(map);
            }

            return removed;
        }
    }

    private Dictionary<string, string> LoadAllUnlocked()
    {
        if (!File.Exists(_storePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        byte[] encrypted = File.ReadAllBytes(_storePath);
        if (encrypted.Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        byte[] plaintext = Unprotect(encrypted);
        Dictionary<string, string>? parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext);
        return parsed is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
    }

    private void SaveAllUnlocked(Dictionary<string, string> map)
    {
        string? directory = Path.GetDirectoryName(_storePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(map);
        byte[] encrypted = Protect(plaintext);
        string tempPath = _storePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, _storePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static byte[] Protect(byte[] plaintext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI key protection requires Windows.");
        }

        DataBlob inputBlob = CreateBlob(plaintext);
        DataBlob entropyBlob = CreateBlob(Entropy);
        DataBlob outputBlob = default;
        try
        {
            if (!CryptProtectData(ref inputBlob, "Shruti Cloud API Keys", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob))
            {
                throw new InvalidOperationException($"DPAPI encryption failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            byte[] result = new byte[outputBlob.Size];
            Marshal.Copy(outputBlob.Data, result, 0, outputBlob.Size);
            return result;
        }
        finally
        {
            FreeInputBlob(inputBlob);
            FreeInputBlob(entropyBlob);
            if (outputBlob.Data != IntPtr.Zero)
            {
                LocalFree(outputBlob.Data);
            }
        }
    }

    private static byte[] Unprotect(byte[] encrypted)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI key protection requires Windows.");
        }

        DataBlob inputBlob = CreateBlob(encrypted);
        DataBlob entropyBlob = CreateBlob(Entropy);
        DataBlob outputBlob = default;
        try
        {
            if (!CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outputBlob))
            {
                throw new InvalidOperationException($"DPAPI decryption failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            byte[] result = new byte[outputBlob.Size];
            Marshal.Copy(outputBlob.Data, result, 0, outputBlob.Size);
            return result;
        }
        finally
        {
            FreeInputBlob(inputBlob);
            FreeInputBlob(entropyBlob);
            if (outputBlob.Data != IntPtr.Zero)
            {
                LocalFree(outputBlob.Data);
            }
        }
    }

    private static DataBlob CreateBlob(byte[] bytes)
    {
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        return new DataBlob { Size = bytes.Length, Data = buffer };
    }

    private static void FreeInputBlob(DataBlob blob)
    {
        if (blob.Data != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.Data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? dataDescription,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr dataDescription,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
