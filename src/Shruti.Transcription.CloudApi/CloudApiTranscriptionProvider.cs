using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi;

public sealed class CloudApiTranscriptionProvider : ITranscriptionProvider
{
    public const string ProviderId = "cloud-api";

    private readonly CloudTranscriptionAdapterRegistry _registry;
    private readonly ICloudApiKeyStore _keyStore;
    private readonly Func<string, CloudProviderEndpointConfig?> _endpointConfigResolver;
    private readonly HttpClient _httpClient;

    public CloudApiTranscriptionProvider(
        CloudTranscriptionAdapterRegistry registry,
        ICloudApiKeyStore keyStore,
        Func<string, CloudProviderEndpointConfig?>? endpointConfigResolver = null,
        HttpClient? httpClient = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _endpointConfigResolver = endpointConfigResolver ?? (_ => null);
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    }

    public string Id => ProviderId;

    public string DisplayName => "Cloud API";

    public Task<IReadOnlyList<EngineCapability>> ProbeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<EngineCapability> capabilities =
        [
            new EngineCapability(
                Id,
                DisplayName,
                ComputeBackend.Cloud,
                "External speech-to-text API",
                SupportsTimestamps: false,
                SupportsLanguageDetection: true,
                Warnings: [])
        ];
        return Task.FromResult(capabilities);
    }

    public Task<bool> CanRunModelAsync(
        TranscriptionModelDescriptor model,
        ComputeBackend requestedBackend,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(model.ProviderId, Id, StringComparison.Ordinal))
        {
            return Task.FromResult(false);
        }

        if (requestedBackend is not (ComputeBackend.Auto or ComputeBackend.Cloud))
        {
            return Task.FromResult(false);
        }

        if (!_registry.TryResolveModel(model.Id, out ICloudTranscriptionAdapter adapter, out _))
        {
            return Task.FromResult(false);
        }

        CloudProviderDefinition provider = adapter.Definition;
        if (provider.RequiresApiKey && !_keyStore.HasApiKey(provider.Id))
        {
            return Task.FromResult(false);
        }

        string effectiveBaseUrl = ResolveBaseUrl(provider);
        if (!Uri.TryCreate(effectiveBaseUrl, UriKind.Absolute, out Uri? parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(true);
    }

    public async Task<ITranscriptionSession> CreateSessionAsync(
        TranscriptionSessionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!await CanRunModelAsync(options.Model, options.Backend, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Cloud API model '{options.Model.DisplayName}' is not configured. Add its API key in Models first.");
        }

        if (!_registry.TryResolveModel(options.Model.Id, out ICloudTranscriptionAdapter adapter, out CloudModelDefinition model))
        {
            throw new InvalidOperationException($"No Cloud API adapter is registered for '{options.Model.Id}'.");
        }

        CloudProviderDefinition provider = adapter.Definition;
        string effectiveBaseUrl = ResolveBaseUrl(provider);
        string effectiveModelId = ResolveModelId(provider, model);
        string? apiKey = _keyStore.GetApiKey(provider.Id);

        return new CloudApiTranscriptionSession(
            adapter,
            model,
            effectiveBaseUrl,
            effectiveModelId,
            apiKey,
            options,
            _httpClient);
    }

    public string ResolveBaseUrl(CloudProviderDefinition provider)
    {
        CloudProviderEndpointConfig? config = _endpointConfigResolver(provider.Id);
        return provider.SupportsCustomBaseUrl && !string.IsNullOrWhiteSpace(config?.BaseUrlOverride)
            ? config.BaseUrlOverride.Trim()
            : provider.DefaultBaseUrl;
    }

    public string ResolveModelId(CloudProviderDefinition provider, CloudModelDefinition model)
    {
        CloudProviderEndpointConfig? config = _endpointConfigResolver(provider.Id);
        return provider.SupportsCustomModelId && !string.IsNullOrWhiteSpace(config?.CustomModelId)
            ? config.CustomModelId.Trim()
            : model.RemoteModelId;
    }

    private sealed class CloudApiTranscriptionSession : ITranscriptionSession
    {
        private readonly ICloudTranscriptionAdapter _adapter;
        private readonly CloudModelDefinition _model;
        private readonly string _effectiveBaseUrl;
        private readonly string _effectiveModelId;
        private readonly string? _apiKey;
        private readonly TranscriptionSessionOptions _options;
        private readonly HttpClient _httpClient;
        private readonly int _maximumAudioBytes;
        private readonly object _sync = new();
        private bool _completed;
        private bool _cancelled;

        public CloudApiTranscriptionSession(
            ICloudTranscriptionAdapter adapter,
            CloudModelDefinition model,
            string effectiveBaseUrl,
            string effectiveModelId,
            string? apiKey,
            TranscriptionSessionOptions options,
            HttpClient httpClient)
        {
            _adapter = adapter;
            _model = model;
            _effectiveBaseUrl = effectiveBaseUrl;
            _effectiveModelId = effectiveModelId;
            _apiKey = apiKey;
            _options = options;
            _httpClient = httpClient;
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
                    throw new InvalidOperationException("Cloud API cannot transcribe an empty audio buffer.");
                }

                if (pcmAudio.Length > _maximumAudioBytes)
                {
                    throw new InvalidOperationException(
                        $"Audio buffer exceeds maximum allowed duration ({_options.EffectiveMaximumAudioDuration}).");
                }

                wavAudio = CloudPcm16WavEncoder.Encode(pcmAudio.Span, RequiredInputFormat);
                int sampleCount = pcmAudio.Length / (RequiredInputFormat.ChannelCount * sizeof(short));
                duration = TimeSpan.FromSeconds((double)sampleCount / RequiredInputFormat.SampleRateHz);
                _completed = true;
            }

            var request = new CloudTranscriptionRequest(
                _adapter.Definition,
                _model,
                _effectiveBaseUrl,
                _effectiveModelId,
                _apiKey,
                _options.Language,
                wavAudio,
                duration,
                _options.RecognitionHints);
            return await _adapter.TranscribeAsync(request, _httpClient, cancellationToken).ConfigureAwait(false);
        }

        public Task CancelAsync()
        {
            lock (_sync)
            {
                _cancelled = true;
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => new(CancelAsync());

        private void ThrowIfUnavailable()
        {
            if (_cancelled)
            {
                throw new OperationCanceledException("The Cloud API transcription session was cancelled.");
            }

            if (_completed)
            {
                throw new InvalidOperationException("The Cloud API transcription session is already complete.");
            }
        }
    }
}
