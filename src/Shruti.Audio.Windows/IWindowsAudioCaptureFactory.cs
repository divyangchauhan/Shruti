namespace Shruti.Audio.Windows;

public interface IWindowsAudioCaptureFactory
{
    IWindowsAudioCaptureSource? TryOpenEndpoint(string? deviceId) => null;

    IWindowsAudioCaptureSource Create(WindowsAudioCaptureDevice device);
}
