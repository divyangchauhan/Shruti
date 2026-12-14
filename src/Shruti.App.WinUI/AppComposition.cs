using Shruti.Workflow.Dictation;
using System.Reflection;
using Shruti.Audio.Windows;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;
using Shruti.Models;
using Shruti.Platform.Windows;
using Shruti.Storage;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.WhisperCpp;
using Shruti.Transcription.OpenVino;
using Shruti.Transcription.CrispAsr;
using Shruti.TranscriptQuality;

namespace Shruti.App.WinUI;

public sealed class AppComposition
{
    private readonly WindowsAudioCaptureService audioCaptureService = new();
    private readonly WindowsTranscriptClipboard transcriptClipboard = new();
    private readonly WindowsPlatformModule platformModule = new();
    private readonly ISettingsRepository settingsRepository = new StorageModule().CreateSettingsRepository();
    private readonly AppDataPaths appDataPaths = AppDataPaths.CreateDefault();
    private readonly ModelCatalog modelCatalog = RecommendedModelCatalog.Create();
    private readonly HttpClient modelHttpClient = new();
    private readonly IModelManager modelManager;
    private readonly ModelCatalogEntry defaultModel;
    private readonly WhisperCppTranscriptionProvider whisperCppProvider = new(
        new WhisperCppTranscriptionEngine(new WhisperCppNativeApi()));
    private readonly OpenVinoTranscriptionProvider openVinoProvider = new();
    private readonly CrispAsrTranscriptionProvider crispAsrProvider = new();
    private readonly TranscriptionOptionsProvider transcriptionOptionsProvider;
    private readonly WindowsTargetFocusService targetFocusService;
    private readonly ITextInsertionService textInsertionService;

    public AppComposition()
    {
        defaultModel = modelCatalog.GetRequiredModel(ShrutiSettings.DefaultModelId);
        modelManager = new ModelManager(
            appDataPaths.ModelsDirectory,
            new HttpModelDownloadClient(modelHttpClient),
            new ModelIntegrityVerifier());
        targetFocusService = platformModule.CreateTargetFocusService();
        textInsertionService = platformModule.CreateTextInsertionService();
        ITranscriptionProviderRegistry transcriptionProviderRegistry = new TranscriptionProviderRegistry(
            [whisperCppProvider, openVinoProvider, crispAsrProvider]);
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
            new RoutingTranscriptionProvider(
                new TranscriptionProviderRegistry([whisperCppProvider, openVinoProvider, crispAsrProvider])),
            qualityPipeline,
            new WhisperCppSpeechActivityDetector(Path.Combine(AppContext.BaseDirectory, "SpeechDetection", "ggml-silero-v6.2.0.bin")));
        var assembly = typeof(AppComposition).Assembly;
        var token = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "PostHogProjectToken")?.Value;
        var analyticsClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(5) };
        var analytics = new PostHogAnalytics(analyticsClient, token, assembly.GetName().Version!);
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
            platformModule.CreateWindowVisibility());
        window.Closed += (_, _) =>
        {
            analytics.SetEnabled(false);
            analyticsClient.Dispose();
            qualityPipeline.Dispose();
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
