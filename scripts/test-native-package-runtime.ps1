param([Parameter(Mandatory)][string]$NativeDirectory)
$ErrorActionPreference = 'Stop'
$nativePath = Join-Path (Resolve-Path -LiteralPath $NativeDirectory).Path 'shruti_whisper.dll'
# Restrict dependency lookup to the package directory plus Windows KnownDLLs.
# CFGMGR32 is an OS component used by the Vulkan loader, not a redistributable.
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PackagedNativeProbe {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet=CharSet.Ansi, SetLastError=true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int IntegerQuery();
    public static void ProbeTinyAsr(string path) {
        // Include System32 for Windows APIs used by the Rust standard library.
        var module = LoadLibraryExW(path, IntPtr.Zero, 0x900);
        if (module == IntPtr.Zero)
            throw new InvalidOperationException("Packaged TinyASR failed to load. Win32 error: " + Marshal.GetLastWin32Error());
        var entry = GetProcAddress(module, "tinyasr_version");
        if (entry == IntPtr.Zero || ((IntegerQuery)Marshal.GetDelegateForFunctionPointer(entry, typeof(IntegerQuery)))() != 10)
            throw new InvalidOperationException("Expected TinyASR C API version 10.");
    }
    public static int Probe(string path) {
        if (LoadLibraryExW(System.IO.Path.Combine(Environment.SystemDirectory, "cfgmgr32.dll"), IntPtr.Zero, 0x800) == IntPtr.Zero)
            throw new InvalidOperationException("Could not load Windows configuration manager.");
        var module = LoadLibraryExW(path, IntPtr.Zero, 0x100);
        if (module == IntPtr.Zero)
            throw new InvalidOperationException("Packaged speech runtime cannot load without machine-installed dependencies. Win32 error: " + Marshal.GetLastWin32Error());
        var entry = GetProcAddress(module, "shruti_whisper_available_backends");
        if (entry == IntPtr.Zero) throw new InvalidOperationException("Backend capability export is missing.");
        if (GetProcAddress(module, "shruti_whisper_transcribe_with_prompt") == IntPtr.Zero)
            throw new InvalidOperationException("Managed recognition-hint ABI export is missing.");
        if (GetProcAddress(module, "shruti_whisper_detect_speech") == IntPtr.Zero)
            throw new InvalidOperationException("Local speech-detection ABI export is missing.");
        return ((IntegerQuery)Marshal.GetDelegateForFunctionPointer(entry, typeof(IntegerQuery)))();
    }
}
'@
$previousDrivers = $env:VK_DRIVER_FILES
$previousLayers = $env:VK_LOADER_LAYERS_DISABLE
try {
    # A nonexistent driver manifest makes this a CPU-only hardware test.
    $env:VK_DRIVER_FILES = Join-Path ([IO.Path]::GetTempPath()) ('shruti-no-driver-' + [guid]::NewGuid().ToString('N') + '.json')
    $env:VK_LOADER_LAYERS_DISABLE = '*'
    $flags = [PackagedNativeProbe]::Probe($nativePath)
    [PackagedNativeProbe]::ProbeTinyAsr((Join-Path (Split-Path $nativePath -Parent) 'tinyasr.dll'))
    Write-Output 'PASS: packaged TinyASR C API version 10 loads with isolated DLL lookup.'
    if (($flags -band 1) -eq 0) { throw "Provider 'whisper.cpp' did not report a usable CPU backend." }
    if (($flags -band 2) -ne 0) { throw 'CPU-only test unexpectedly discovered a GPU.' }
    Write-Output 'PASS: packaged native runtime exposes CPU with isolated DLL lookup and no Vulkan driver.'
} finally {
    $env:VK_DRIVER_FILES = $previousDrivers
    $env:VK_LOADER_LAYERS_DISABLE = $previousLayers
}
