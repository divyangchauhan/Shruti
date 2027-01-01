using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CrispAsr;

public sealed class CrispAsrTranscriptionProvider : ITranscriptionProvider, IAsyncDisposable
{
    public const string ProviderId = "crispasr";

    private readonly ISpeechActivityDetector? _detector;
    private readonly ICrispAsrProcessRunner _runner;
    private readonly Func<string, bool> _fileExists;

    public CrispAsrTranscriptionProvider(
        ICrispAsrProcessRunner? runner = null,
        Func<string, bool>? fileExists = null,
        ISpeechActivityDetector? speechDetector = null)
    {
        _detector = speechDetector;
        _runner = runner ?? new CrispAsrProcessRunner(speechDetector: speechDetector);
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
        return new CrispAsrTranscriptionSession(_runner, resolved, _detector);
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

    private sealed class CrispAsrTranscriptionSession(ICrispAsrProcessRunner runner, TranscriptionSessionOptions options,
        ISpeechActivityDetector? detector) : PcmTranscriptionSession(options, detector)
    {
        protected override async Task<TranscriptResult> DecodeStreamAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> frames,
            CancellationToken token)
        {
            if (CrispAsrBackendResolver.Resolve(Options.Model).BackendName is "qwen3" or "qwen3-1.7b")
                return await runner.TranscribeQwenAsync(Options, frames, token).ConfigureAwait(false);

            await runner.PrepareAsync(Options.Model, Options.Backend, token).ConfigureAwait(false);
            return await base.DecodeStreamAsync(frames, token).ConfigureAwait(false);
        }

        protected override Task<TranscriptResult> DecodeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken token)
        {
            if (pcmAudio.IsEmpty)
                throw new InvalidOperationException("CrispASR cannot transcribe an empty audio buffer.");
            if (pcmAudio.Length > MaximumBytes)
                throw new InvalidOperationException(
                    $"Audio buffer exceeds maximum allowed duration ({Options.EffectiveMaximumAudioDuration}).");

            byte[] wav = Pcm16WavEncoder.Encode(pcmAudio.Span, RequiredInputFormat);
            int sampleCount = pcmAudio.Length / (RequiredInputFormat.ChannelCount * sizeof(short));
            var request = new CrispAsrTranscriptionRequest(Options.Model, Options.Backend, Options.Language, wav,
                TimeSpan.FromSeconds((double)sampleCount / RequiredInputFormat.SampleRateHz), Options.RecognitionHints);
            return runner.TranscribeAsync(request, token);
        }
    }
}
