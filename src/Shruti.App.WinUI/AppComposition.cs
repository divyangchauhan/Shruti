using Shruti.Workflow.Dictation;
using System.Reflection;
using Shruti.Audio.Windows;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;
using Shruti.Models;
using Shruti.Platform.Windows;
using Shruti.Storage;
using Shruti.Storage.Analytics;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.WhisperCpp;
using Shruti.Transcription.OpenVino;
using Shruti.Transcription.CrispAsr;
using Shruti.Transcription.TinyAsr;
using Shruti.Transcription.CloudApi;
using Shruti.TranscriptQuality;

namespace Shruti.App.WinUI;

public sealed class AppComposition
{
    // Cloud API transcription support is deferred for now; set to true when ready to re-enable.
    private static readonly bool EnableCloudApiProviders = false;

    private readonly WindowsAudioCaptureService audioCaptureService = new();
    private readonly WindowsTranscriptClipboard transcriptClipboard = new();
    private readonly WindowsPlatformModule platformModule = new();
    private readonly ISettingsRepository settingsRepository = new StorageModule().CreateSettingsRepository();
    private readonly AppDataPaths appDataPaths = AppDataPaths.CreateDefault();
    private readonly CloudTranscriptionAdapterRegistry cloudAdapterRegistry = CloudTranscriptionAdapterRegistry.CreateDefault();
    private readonly ICloudApiKeyStore cloudApiKeyStore;
    private readonly ModelCatalog modelCatalog;
    private readonly HttpClient modelHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient cloudApiHttpClient = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly IModelManager modelManager;
    private readonly ModelCatalogEntry defaultModel;
    private readonly WhisperCppTranscriptionProvider whisperCppProvider;
    private readonly OpenVinoTranscriptionProvider openVinoProvider;
    private readonly ISpeechActivityDetector speechDetector = new WhisperCppSpeechActivityDetector(
        Path.Combine(AppContext.BaseDirectory, "SpeechDetection", "ggml-silero-v6.2.0.bin"));
    private readonly CrispAsrTranscriptionProvider crispAsrProvider;
    private readonly TinyAsrTranscriptionProvider tinyAsrProvider = new();
    private readonly ITranscriptionProviderRegistry transcriptionProviderRegistry;
    private readonly CloudApiTranscriptionProvider cloudApiProvider;
    private readonly TranscriptionOptionsProvider transcriptionOptionsProvider;
    private readonly WindowsTargetFocusService targetFocusService;
    private readonly ITextInsertionService textInsertionService;

    public AppComposition()
    {
        whisperCppProvider = new WhisperCppTranscriptionProvider(
            new WhisperCppTranscriptionEngine(new WhisperCppNativeApi()), speechDetector);
        openVinoProvider = new OpenVinoTranscriptionProvider(speechDetector);
        crispAsrProvider = new CrispAsrTranscriptionProvider(speechDetector: speechDetector);
        cloudApiKeyStore = new DpapiCloudApiKeyStore(appDataPaths.CloudApiKeyStorePath);
        ModelCatalog localCatalog = RecommendedModelCatalog.Create();
        modelCatalog = EnableCloudApiProviders
            ? new ModelCatalog(
                localCatalog.SchemaVersion,
                localCatalog.Revision,
                [.. localCatalog.Models, .. cloudAdapterRegistry.CreateModelCatalogEntries()])
            : localCatalog;
        defaultModel = modelCatalog.GetRequiredModel(ShrutiSettings.DefaultModelId);
        modelManager = new ModelManager(
            appDataPaths.ModelsDirectory,
            new HttpModelDownloadClient(modelHttpClient),
            new ModelIntegrityVerifier());
        targetFocusService = platformModule.CreateTargetFocusService();
        textInsertionService = platformModule.CreateTextInsertionService();
        cloudApiProvider = new CloudApiTranscriptionProvider(
            cloudAdapterRegistry,
            cloudApiKeyStore,
            providerId => transcriptionOptionsProvider?.GetCloudProviderEndpointConfig(providerId),
            cloudApiHttpClient);
        ITranscriptionProvider[] activeProviders = EnableCloudApiProviders
            ? [whisperCppProvider, openVinoProvider, crispAsrProvider, tinyAsrProvider, cloudApiProvider]
            : [whisperCppProvider, openVinoProvider, crispAsrProvider, tinyAsrProvider];
        transcriptionProviderRegistry = new TranscriptionProviderRegistry(activeProviders);
        transcriptionOptionsProvider = new TranscriptionOptionsProvider(
            modelCatalog,
            defaultModel,
            appDataPaths,
            new TranscriptionReadinessService(transcriptionProviderRegistry),
            transcriptionProviderRegistry);
    }

    public MainWindow CreateMainWindow()
    {
        appDataPaths.EnsureCreated();
        var qualityPipeline = new TranscriptQualityPipeline(new SqliteVocabularyRepository(appDataPaths), new WindowsTextContextReader(), new SqliteSnippetRepository(appDataPaths));
        var coordinator = new DictationCoordinator(
            targetFocusService,
            audioCaptureService,
            textInsertionService,
            new RoutingTranscriptionProvider(transcriptionProviderRegistry),
            qualityPipeline,
            speechDetector);
        var assembly = typeof(AppComposition).Assembly;
#if DEBUG
        const bool allowRuntimeAnalyticsEnvironment = true;
#else
        const bool allowRuntimeAnalyticsEnvironment = false;
#endif
        AnalyticsEndpointConfig? analyticsEndpoint = AnalyticsEndpointConfig.ResolveFromAssembly(
            assembly,
            allowRuntimeAnalyticsEnvironment);
        var analyticsClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = PostHogAnalyticsClient.DefaultTimeout };
        var analytics = new PostHogAnalytics(
            analyticsClient,
            analyticsEndpoint?.Token,
            assembly.GetName().Version!,
            analyticsEndpoint?.Host);
        var dailyAnalyticsClient = new PostHogAnalyticsClient(analyticsClient);
        var analyticsStateStore = new AnalyticsStateStore(appDataPaths.AnalyticsStateFilePath);
        var controller = new DictationShellController(
            coordinator,
            audioCaptureService,
            transcriptClipboard,
            transcriptionOptionsProvider.CreateAsync,
            LoadCleanupSettingsAsync,
            new TranscriptHistoryRepository(appDataPaths).SaveAsync,
            new DictationRecordingWriter(appDataPaths.RecordingsDirectory).Save,
            analytics);
        var triggerRouter = new DictationTriggerRouter(controller);
        var window = new MainWindow(
            controller,
            audioCaptureService,
            settingsRepository,
            transcriptionOptionsProvider,
            modelCatalog,
            modelManager,
            triggerRouter,
            targetFocusService,
            platformModule.CreateGlobalTriggerService(),
            platformModule.CreateTrayIconService(targetFocusService),
            platformModule.CreateWindowVisibility(),
            EnableCloudApiProviders ? cloudAdapterRegistry : null,
            EnableCloudApiProviders ? cloudApiKeyStore : null,
            analyticsEndpoint,
            analyticsStateStore,
            dailyAnalyticsClient);
        window.Closed += (_, _) =>
        {
            analytics.SetEnabled(false);
            dailyAnalyticsClient.Dispose();
            analyticsClient.Dispose();
            cloudApiHttpClient.Dispose();
            qualityPipeline.Dispose();
            tinyAsrProvider.Dispose();
            crispAsrProvider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        };
        return window;
    }

    private async Task<TranscriptQualitySettings> LoadCleanupSettingsAsync(CancellationToken cancellationToken)
    {
        var quality = (await settingsRepository.LoadAsync(cancellationToken).ConfigureAwait(false)).TranscriptQuality;
        if (quality.EnableLocalModel && quality.CleanupMode == TranscriptCleanupMode.Light)
            quality = quality with { RefinementTimeout = LocalCleanupModel.FromPath(quality.LocalModelPath).GetRefinementTimeout(quality.RefinementTimeout) };
        return quality with { LocalRuntimePath = Path.Combine(AppContext.BaseDirectory, "CleanupRuntime", "llama-server.exe") };
    }
}
