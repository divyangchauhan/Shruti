using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public sealed class CrispAsrTranscriptionProvider : ITranscriptionProvider, IAsyncDisposable
{
    public const string ProviderId = "crispasr";

    private readonly ICrispAsrProcessRunner _runner;
    private readonly Func<string, bool> _fileExists;

    public CrispAsrTranscriptionProvider(
        ICrispAsrProcessRunner? runner = null,
        Func<string, bool>? fileExists = null)
    {
        _runner = runner ?? new CrispAsrProcessRunner();
        _fileExists = fileExists ?? File.Exists;
    }

    public string Id => ProviderId;

    public string DisplayName => "CrispASR";

    public async Task<IReadOnlyList<EngineCapability>> ProbeAsync(CancellationToken cancellationToken)
    {
        CrispAsrHardwareCapabilities capabilities = await _runner.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!capabilities.IsAvailable)
        {
            return [];
        }

        var result = new List<EngineCapability>();
        if (capabilities.SupportsGpu)
        {
            result.Add(new EngineCapability(
                Id,
                DisplayName,
                ComputeBackend.Gpu,
                string.IsNullOrWhiteSpace(capabilities.GpuDeviceName)
                    ? "CrispASR Vulkan GPU"
                    : capabilities.GpuDeviceName,
                SupportsTimestamps: true,
                SupportsLanguageDetection: true,
                Warnings: []));
        }

        if (capabilities.SupportsCpu)
        {
            result.Add(new EngineCapability(
                Id,
                DisplayName,
                ComputeBackend.Cpu,
                string.IsNullOrWhiteSpace(capabilities.CpuDeviceName)
                    ? "CrispASR CPU"
                    : capabilities.CpuDeviceName,
                SupportsTimestamps: true,
                SupportsLanguageDetection: true,
                Warnings: []));
        }

        return result;
    }

    public async Task<bool> CanRunModelAsync(
        TranscriptionModelDescriptor model,
        ComputeBackend requestedBackend,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!string.Equals(model.ProviderId, Id, StringComparison.Ordinal) ||
            !_fileExists(model.LocalPath))
        {
            return false;
        }

        CrispAsrHardwareCapabilities capabilities = await _runner.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!capabilities.IsAvailable)
        {
            return false;
        }

        return SupportsRequestedBackend(model, capabilities, requestedBackend);
    }

    public async Task<ITranscriptionSession> CreateSessionAsync(
        TranscriptionSessionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        CrispAsrHardwareCapabilities capabilities = await _runner.ProbeAsync(cancellationToken).ConfigureAwait(false);
        ComputeBackend resolvedBackend = ResolveBackend(options.Model, capabilities, options.Backend);

        if (!await CanRunModelAsync(options.Model, resolvedBackend, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "The selected CrispASR model is unavailable or the requested backend is unsupported.");
        }

        var resolved = options with { Backend = resolvedBackend };
        return CrispAsrBackendResolver.Resolve(options.Model).BackendName is "qwen3" or "qwen3-1.7b"
            ? new QwenSession(_runner, resolved)
            : new CrispAsrTranscriptionSession(_runner, resolved);
    }

    public ValueTask DisposeAsync() => _runner.DisposeAsync();

    private static bool SupportsRequestedBackend(
        TranscriptionModelDescriptor model,
        CrispAsrHardwareCapabilities capabilities,
        ComputeBackend requestedBackend)
    {
        return requestedBackend switch
        {
            ComputeBackend.Auto =>
                (model.SupportedBackends.Contains(ComputeBackend.Gpu) && capabilities.SupportsGpu) ||
                (model.SupportedBackends.Contains(ComputeBackend.Cpu) && capabilities.SupportsCpu),
            ComputeBackend.Gpu =>
                model.SupportedBackends.Contains(ComputeBackend.Gpu) && capabilities.SupportsGpu,
            ComputeBackend.Cpu =>
                model.SupportedBackends.Contains(ComputeBackend.Cpu) && capabilities.SupportsCpu,
            _ => false
        };
    }

    private static ComputeBackend ResolveBackend(
        TranscriptionModelDescriptor model,
        CrispAsrHardwareCapabilities capabilities,
        ComputeBackend requestedBackend)
    {
        if (requestedBackend != ComputeBackend.Auto)
        {
            return requestedBackend;
        }

        if (model.SupportedBackends.Contains(ComputeBackend.Gpu) && capabilities.SupportsGpu)
        {
            return ComputeBackend.Gpu;
        }

        return ComputeBackend.Cpu;
    }

    private sealed class QwenSession(ICrispAsrProcessRunner runner, TranscriptionSessionOptions options)
        : CrispAsrTranscriptionSession(runner, options), IStreamingTranscriptionSession
    {
        public async Task<TranscriptResult> TranscribeStreamingAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
            CancellationToken cancellationToken)
        {
            using var linked = BeginStreaming(cancellationToken);
            return await Runner.TranscribeQwenAsync(Options, frames, linked.Token).ConfigureAwait(false);
        }
    }

    private class CrispAsrTranscriptionSession : ITranscriptionSession
    {
        protected ICrispAsrProcessRunner Runner { get; }
        protected TranscriptionSessionOptions Options { get; }
        private readonly int _maximumAudioBytes;
        private readonly object _sync = new();
        private bool _completed;
        private readonly CancellationTokenSource _stop = new();

        public CrispAsrTranscriptionSession(
            ICrispAsrProcessRunner runner,
            TranscriptionSessionOptions options)
        {
            Runner = runner;
            Options = options;
            _maximumAudioBytes = options.GetMaximumPcm16Bytes(RequiredInputFormat);
        }

        public AudioFormat RequiredInputFormat => AudioFormat.Speech16KhzMono;

        public async Task<TranscriptResult> TranscribeAsync(
            ReadOnlyMemory<byte> pcmAudio,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] wavAudio;
            TimeSpan duration;
            lock (_sync)
            {
                ThrowIfUnavailable();
                if (pcmAudio.IsEmpty)
                {
                    throw new InvalidOperationException("CrispASR cannot transcribe an empty audio buffer.");
                }

                if (pcmAudio.Length > _maximumAudioBytes)
                {
                    throw new InvalidOperationException(
                        $"Audio buffer exceeds maximum allowed duration ({Options.EffectiveMaximumAudioDuration}).");
                }

                wavAudio = Pcm16WavEncoder.Encode(pcmAudio.Span, RequiredInputFormat);
                int sampleCount = pcmAudio.Length / (RequiredInputFormat.ChannelCount * sizeof(short));
                duration = TimeSpan.FromSeconds((double)sampleCount / RequiredInputFormat.SampleRateHz);
                _completed = true;
            }

            var request = new CrispAsrTranscriptionRequest(
                Options.Model,
                Options.Backend,
                Options.Language,
                wavAudio,
                duration,
                Options.RecognitionHints);
            return await Runner.TranscribeAsync(request, cancellationToken).ConfigureAwait(false);
        }

        protected CancellationTokenSource BeginStreaming(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                ThrowIfUnavailable();
                _completed = true;
                return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
            }
        }

        public Task CancelAsync()
        {
            lock (_sync)
            {
                if (!_stop.IsCancellationRequested) _stop.Cancel();
            }
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            await CancelAsync().ConfigureAwait(false);
            _stop.Dispose();
        }

        private void ThrowIfUnavailable()
        {
            if (_stop.IsCancellationRequested)
            {
                throw new OperationCanceledException("The CrispASR transcription session was cancelled.");
            }

            if (_completed)
            {
                throw new InvalidOperationException("The CrispASR transcription session is already complete.");
            }
        }
    }
}
