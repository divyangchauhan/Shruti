using System.Net;
using System.Text;
using Shruti.Models;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.CloudApi;
using Shruti.Transcription.CloudApi.Adapters;
using Xunit;

namespace Shruti.Tests;

public sealed class CloudApiTranscriptionProviderTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "Shruti.CloudApiTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DefaultRegistry_IncludesElevenLabsOpenAiDeepgramAssemblyAiAndCustom()
    {
        CloudTranscriptionAdapterRegistry registry = CloudTranscriptionAdapterRegistry.CreateDefault();

        Assert.NotNull(registry.FindByProviderId(ElevenLabsTranscriptionAdapter.ProviderId));
        Assert.NotNull(registry.FindByProviderId(OpenAiCompatibleTranscriptionAdapter.OpenAiProviderId));
        Assert.NotNull(registry.FindByProviderId(DeepgramTranscriptionAdapter.ProviderId));
        Assert.NotNull(registry.FindByProviderId(AssemblyAiTranscriptionAdapter.ProviderId));
        Assert.NotNull(registry.FindByProviderId(OpenAiCompatibleTranscriptionAdapter.CustomOpenAiCompatibleProviderId));

        IReadOnlyList<ModelCatalogEntry> entries = registry.CreateModelCatalogEntries();
        Assert.Contains(entries, entry => entry.Id == "cloud-elevenlabs-scribe-v2" && entry.IsRemoteApi);
        Assert.All(entries, entry =>
        {
            Assert.Equal(CloudApiTranscriptionProvider.ProviderId, entry.ProviderId);
            Assert.Equal(ModelFileFormat.RemoteApi, entry.FileFormat);
            Assert.Contains(ComputeBackend.Cloud, entry.SupportedBackends);
        });
    }

    [Fact]
    public async Task CustomAdapter_CanBeRegisteredAndRoutedWithoutModifyingProvider()
    {
        var customAdapter = new CustomTestAdapter();
        var registry = new CloudTranscriptionAdapterRegistry([customAdapter]);
        var keyStore = new InMemoryCloudApiKeyStore();
        keyStore.SetApiKey("custom-soniox", "test-secret");
        var provider = new CloudApiTranscriptionProvider(registry, keyStore);

        ModelCatalogEntry entry = Assert.Single(registry.CreateModelCatalogEntries());
        var descriptor = new TranscriptionModelDescriptor(
            entry.Id,
            entry.DisplayName,
            entry.ProviderId,
            entry.LocalFileName,
            entry.LanguageHint,
            entry.SizeBytes,
            entry.SupportedBackends.ToHashSet());

        Assert.True(await provider.CanRunModelAsync(descriptor, ComputeBackend.Auto, CancellationToken.None));

        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(descriptor, ComputeBackend.Cloud, "en", TranscriptionMode.Balanced),
            CancellationToken.None);
        TranscriptResult result = await session.TranscribeAsync(new byte[3200], CancellationToken.None);

        Assert.Equal("custom-adapter-transcript", result.Text);
    }

    [Fact]
    public async Task ElevenLabsAdapter_SendsXiApiKeyHeaderMultipartWavAndParsesTranscript()
    {
        HttpRequestMessage? captured = null;
        string? capturedBody = null;
        var handler = new RecordingHttpHandler(async request =>
        {
            captured = request;
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"text":"Hello from ElevenLabs Scribe."}""", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        CloudTranscriptionAdapterRegistry registry = CloudTranscriptionAdapterRegistry.CreateDefault();
        var keyStore = new InMemoryCloudApiKeyStore();
        keyStore.SetApiKey(ElevenLabsTranscriptionAdapter.ProviderId, "el_test_key_123");
        var provider = new CloudApiTranscriptionProvider(
            registry,
            keyStore,
            providerId => providerId == ElevenLabsTranscriptionAdapter.ProviderId
                ? new CloudProviderEndpointConfig(CustomModelId: "scribe_v3")
                : null,
            httpClient);

        TranscriptionModelDescriptor descriptor = CreateDescriptor("cloud-elevenlabs-scribe-v2");
        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(descriptor, ComputeBackend.Cloud, "en", TranscriptionMode.Balanced),
            CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[3200], CancellationToken.None);

        Assert.Equal("Hello from ElevenLabs Scribe.", result.Text);
        Assert.NotNull(captured);
        Assert.Equal("https://api.elevenlabs.io/v1/speech-to-text", captured!.RequestUri?.ToString());
        Assert.True(captured.Headers.TryGetValues("xi-api-key", out IEnumerable<string>? values));
        Assert.Equal("el_test_key_123", Assert.Single(values!));
        Assert.Contains("scribe_v3", capturedBody, StringComparison.Ordinal);
        Assert.Contains("language_code", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenAiCompatibleAdapter_SupportsCustomBaseUrlBearerTokenAndPrompt()
    {
        HttpRequestMessage? captured = null;
        string? capturedBody = null;
        var handler = new RecordingHttpHandler(async request =>
        {
            captured = request;
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"text":"Hello from Groq compatible."}""", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        CloudTranscriptionAdapterRegistry registry = CloudTranscriptionAdapterRegistry.CreateDefault();
        var keyStore = new InMemoryCloudApiKeyStore();
        keyStore.SetApiKey(OpenAiCompatibleTranscriptionAdapter.CustomOpenAiCompatibleProviderId, "gsk_123");
        var provider = new CloudApiTranscriptionProvider(
            registry,
            keyStore,
            _ => new CloudProviderEndpointConfig(
                BaseUrlOverride: "https://api.groq.com/openai/v1",
                CustomModelId: "whisper-large-v3-turbo"),
            httpClient);

        TranscriptionModelDescriptor descriptor = CreateDescriptor("cloud-openai-compatible-custom");
        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(
                descriptor,
                ComputeBackend.Cloud,
                "en",
                TranscriptionMode.Balanced,
                RecognitionHints: new RecognitionHints(["Shruti"], "Shruti dictation")),
            CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[3200], CancellationToken.None);

        Assert.Equal("Hello from Groq compatible.", result.Text);
        Assert.Equal("https://api.groq.com/openai/v1/audio/transcriptions", captured?.RequestUri?.ToString());
        Assert.Equal("Bearer", captured?.Headers.Authorization?.Scheme);
        Assert.Equal("gsk_123", captured?.Headers.Authorization?.Parameter);
        Assert.Contains("Shruti dictation", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeepgramAdapter_SendsTokenHeaderAndParsesNestedTranscript()
    {
        HttpRequestMessage? captured = null;
        var handler = new RecordingHttpHandler(_ =>
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"results":{"channels":[{"alternatives":[{"transcript":"Hello from Deepgram."}]}]}}""",
                    Encoding.UTF8,
                    "application/json")
            });
        }, request => captured = request);

        using var httpClient = new HttpClient(handler);
        CloudTranscriptionAdapterRegistry registry = CloudTranscriptionAdapterRegistry.CreateDefault();
        var keyStore = new InMemoryCloudApiKeyStore();
        keyStore.SetApiKey(DeepgramTranscriptionAdapter.ProviderId, "dg_key");
        var provider = new CloudApiTranscriptionProvider(registry, keyStore, httpClient: httpClient);

        TranscriptionModelDescriptor descriptor = CreateDescriptor("cloud-deepgram-nova-3");
        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(descriptor, ComputeBackend.Cloud, "en", TranscriptionMode.Balanced),
            CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[3200], CancellationToken.None);

        Assert.Equal("Hello from Deepgram.", result.Text);
        Assert.Equal("Token", captured?.Headers.Authorization?.Scheme);
        Assert.Equal("dg_key", captured?.Headers.Authorization?.Parameter);
        Assert.Contains("model=nova-3", captured?.RequestUri?.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssemblyAiAdapter_UploadsSubmitsAndPollsToCompletion()
    {
        int callCount = 0;
        var handler = new RecordingHttpHandler(request =>
        {
            callCount++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/v2/upload", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"upload_url":"https://cdn.assemblyai.com/audio/123"}""", Encoding.UTF8, "application/json")
                });
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/v2/transcript", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"job-42"}""", Encoding.UTF8, "application/json")
                });
            }

            string statusJson = callCount == 3
                ? """{"id":"job-42","status":"processing"}"""
                : """{"id":"job-42","status":"completed","text":"Hello from AssemblyAI."}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(statusJson, Encoding.UTF8, "application/json")
            });
        });

        using var httpClient = new HttpClient(handler);
        var registry = new CloudTranscriptionAdapterRegistry([new AssemblyAiTranscriptionAdapter(TimeSpan.Zero)]);
        var keyStore = new InMemoryCloudApiKeyStore();
        keyStore.SetApiKey(AssemblyAiTranscriptionAdapter.ProviderId, "aai_secret");
        var provider = new CloudApiTranscriptionProvider(registry, keyStore, httpClient: httpClient);

        TranscriptionModelDescriptor descriptor = CreateDescriptor("cloud-assemblyai-universal");
        await using ITranscriptionSession session = await provider.CreateSessionAsync(
            new TranscriptionSessionOptions(
                descriptor,
                ComputeBackend.Cloud,
                "en",
                TranscriptionMode.Balanced,
                RecognitionHints: new RecognitionHints(["Shruti", "AssemblyAI"], null)),
            CancellationToken.None);

        TranscriptResult result = await session.TranscribeAsync(new byte[3200], CancellationToken.None);

        Assert.Equal("Hello from AssemblyAI.", result.Text);
        Assert.Equal(4, callCount);
    }

    [Fact]
    public async Task Provider_ReportsUnavailableWhenRequiredApiKeyIsMissing()
    {
        CloudTranscriptionAdapterRegistry registry = CloudTranscriptionAdapterRegistry.CreateDefault();
        var keyStore = new InMemoryCloudApiKeyStore();
        var provider = new CloudApiTranscriptionProvider(registry, keyStore);

        TranscriptionModelDescriptor descriptor = CreateDescriptor("cloud-elevenlabs-scribe-v2");

        Assert.False(await provider.CanRunModelAsync(descriptor, ComputeBackend.Cloud, CancellationToken.None));
        Assert.False(await provider.CanRunModelAsync(descriptor, ComputeBackend.Auto, CancellationToken.None));
    }

    [Fact]
    public void DpapiKeyStore_EncryptsKeysOnDiskAndRoundTrips()
    {
        string storePath = Path.Combine(_tempRoot, "keys.dat");
        var store = new DpapiCloudApiKeyStore(storePath);

        store.SetApiKey("elevenlabs", "el_super_secret_token");

        Assert.True(File.Exists(storePath));
        string rawFileText = Encoding.UTF8.GetString(File.ReadAllBytes(storePath));
        Assert.DoesNotContain("el_super_secret_token", rawFileText, StringComparison.Ordinal);

        var reloaded = new DpapiCloudApiKeyStore(storePath);
        Assert.Equal("el_super_secret_token", reloaded.GetApiKey("elevenlabs"));
        Assert.True(reloaded.DeleteApiKey("elevenlabs"));
        Assert.Null(reloaded.GetApiKey("elevenlabs"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static TranscriptionModelDescriptor CreateDescriptor(string catalogId) => new(
        catalogId,
        catalogId,
        CloudApiTranscriptionProvider.ProviderId,
        $"{catalogId}.cloud",
        "en",
        0,
        new HashSet<ComputeBackend> { ComputeBackend.Cloud });

    private sealed class CustomTestAdapter : ICloudTranscriptionAdapter
    {
        public CloudProviderDefinition Definition { get; } = new(
            Id: "custom-soniox",
            DisplayName: "Soniox",
            DefaultBaseUrl: "https://api.soniox.com",
            RequiresApiKey: true,
            SupportsCustomBaseUrl: true,
            SupportsCustomModelId: true,
            Models:
            [
                new CloudModelDefinition("cloud-soniox-v6", "stt-async-preview", "Soniox v6 (API)")
            ]);

        public Task<TranscriptResult> TranscribeAsync(
            CloudTranscriptionRequest request,
            HttpClient httpClient,
            CancellationToken cancellationToken) =>
            Task.FromResult(new TranscriptResult(
                "custom-adapter-transcript",
                [new TranscriptSegment(0, TimeSpan.Zero, request.AudioDuration, "custom-adapter-transcript")]));
    }

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;
        private readonly Action<HttpRequestMessage>? _observer;

        public RecordingHttpHandler(
            Func<HttpRequestMessage, Task<HttpResponseMessage>> responder,
            Action<HttpRequestMessage>? observer = null)
        {
            _responder = responder;
            _observer = observer;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _observer?.Invoke(request);
            return _responder(request);
        }
    }
}
