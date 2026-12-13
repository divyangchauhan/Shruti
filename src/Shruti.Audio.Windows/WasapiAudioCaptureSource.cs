using NAudio.CoreAudioApi;
using NAudio.Dmo;
using NAudio.Wave;
using Shruti.Transcription.Abstractions;

namespace Shruti.Audio.Windows;

public sealed class WasapiAudioCaptureSource : IWindowsAudioCaptureSource
{
    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private bool _isDisposed;

    public WasapiAudioCaptureSource(MMDevice device)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        // Read each device event instead of polling at half the default 100 ms buffer.
        _capture = new WasapiCapture(_device, useEventSync: true, audioBufferMillisecondsLength: 30);
        StreamFormat = CreateStreamFormat(_capture.WaveFormat);
        _capture.DataAvailable += Capture_DataAvailable;
        _capture.RecordingStopped += Capture_RecordingStopped;
    }

    public WindowsAudioStreamFormat StreamFormat { get; }

    public event EventHandler<WindowsAudioDataAvailableEventArgs>? DataAvailable;

    public event EventHandler<WindowsAudioCaptureStoppedEventArgs>? CaptureStopped;

    public void StartCapture()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        _capture.StartRecording();
    }

    public void StopCapture()
    {
        if (_isDisposed)
        {
            return;
        }

        _capture.StopRecording();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _capture.DataAvailable -= Capture_DataAvailable;
        _capture.RecordingStopped -= Capture_RecordingStopped;
        _capture.Dispose();
        _device.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Capture_DataAvailable(object? sender, WaveInEventArgs e)
    {
        DataAvailable?.Invoke(this, new WindowsAudioDataAvailableEventArgs(e.Buffer, e.BytesRecorded));
    }

    private void Capture_RecordingStopped(object? sender, StoppedEventArgs e)
    {
        CaptureStopped?.Invoke(this, new WindowsAudioCaptureStoppedEventArgs(e.Exception));
    }

    private static WindowsAudioStreamFormat CreateStreamFormat(WaveFormat format)
    {
        AudioSampleFormat sampleFormat = DetermineSampleFormat(
            format.Encoding,
            format is WaveFormatExtensible extensible ? extensible.SubFormat : null);

        return new WindowsAudioStreamFormat(
            format.SampleRate,
            format.Channels,
            sampleFormat,
            format.BitsPerSample);
    }

    internal static AudioSampleFormat DetermineSampleFormat(
        WaveFormatEncoding encoding,
        Guid? extensibleSubFormat)
    {
        bool isIeeeFloat = encoding == WaveFormatEncoding.IeeeFloat ||
            (encoding == WaveFormatEncoding.Extensible &&
             extensibleSubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);

        return isIeeeFloat ? AudioSampleFormat.Float32 : AudioSampleFormat.Int16;
    }
}
