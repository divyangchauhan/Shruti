using NAudio.CoreAudioApi;

namespace Shruti.Audio.Windows;

public sealed class WasapiAudioCaptureFactory : IWindowsAudioCaptureFactory
{
    public IWindowsAudioCaptureSource? TryOpenEndpoint(string? deviceId)
    {
        // Avoid reading every endpoint's properties on the shortcut path.
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        try
        {
            device = string.IsNullOrWhiteSpace(deviceId)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : enumerator.GetDevice(deviceId);
            if (device.DataFlow != DataFlow.Capture || device.State != DeviceState.Active)
            {
                device.Dispose();
                return null;
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Fall back to the catalog for disconnected devices and missing defaults.
            device?.Dispose();
            return null;
        }
        return Open(device);
    }

    public IWindowsAudioCaptureSource Create(WindowsAudioCaptureDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);

        using var enumerator = new MMDeviceEnumerator();
        return Open(enumerator.GetDevice(device.Id));
    }

    private static WasapiAudioCaptureSource Open(MMDevice device)
    {
        try { return new WasapiAudioCaptureSource(device); }
        catch
        {
            device.Dispose();
            throw;
        }
    }
}
