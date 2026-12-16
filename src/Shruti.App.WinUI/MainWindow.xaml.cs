using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Shruti.Workflow.Dictation;
using Shruti.Core;
using Shruti.Core.Audio;
using Shruti.Core.Diagnostics;
using Shruti.Core.Dictation;
using Shruti.Core.Platform;
using Shruti.Core.Triggers;
using Shruti.Core.TranscriptQuality;
using Shruti.Models;
using Shruti.Platform.Windows;
using Shruti.Storage;
using Shruti.Storage.Analytics;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.CloudApi;
using Shruti.TranscriptQuality;
using Windows.Storage.Pickers;
using WinRT.Interop;
using Windows.Graphics;

namespace Shruti.App.WinUI;

public sealed partial class MainWindow : Window
{
    private const double PreferredWindowWidthDip = 1080;
    private const double PreferredWindowHeightDip = 720;
    private const double DefaultDpi = 96;
    private const double PreferredTitleBarHeightDip = 40;
    private const int WorkAreaMarginPixels = 48;

    private readonly DictationShellController _controller;
    private readonly IAudioCaptureService _audioCaptureService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly UsageAnalyticsPreference _analyticsPreference = new(AppDataPaths.CreateDefault());
    private readonly TranscriptionOptionsProvider _transcriptionOptionsProvider;
    private readonly ModelCatalog _modelCatalog;
    private readonly IModelManager _modelManager;
    private readonly DictationTriggerRouter _triggerRouter;
    private readonly WindowsTargetFocusService _targetFocusService;
    private readonly WindowsGlobalTriggerService _triggerService;
    private readonly WindowsTrayIconService _trayIconService;
    private readonly IWindowsWindowVisibility _windowVisibility;
    private readonly AnalyticsPingScheduler? _dailyAnalyticsScheduler;
    private readonly CloudTranscriptionAdapterRegistry? _cloudAdapterRegistry;
    private readonly ICloudApiKeyStore? _cloudApiKeyStore;
    private readonly WindowsWindowMessageHost _windowMessageHost;
    private readonly DictationTriggerDispatcher _triggerDispatcher;
    private readonly CancellationTokenSource _triggerDispatchCancellation = new();
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private readonly IntPtr _windowHandle;

    private readonly FloatingBarManager _floatingBars;
    private bool _isUpdatingFloatingMonitorControls;
    private Task? _triggerDispatchTask;
    private bool _allowClose;
    private bool _isDisposed;
    private bool _audioDevicesLoaded;
    private bool _settingsLoaded;
    private bool _isApplyingSettings;
    private bool _isEditingShortcut;
    private string _pushToTalkGesture = "Ctrl+Win+Space";
    private string _globalHotkeyGesture = "Ctrl+Win+Space";
    private bool _isApplyingModelSelection;
    private bool _isModelOperationRunning;
    private bool _isOnboardingModelOperation;
    private bool _isModelChooserDialogOpen;
    private int _onboardingStep;
    private OnboardingEnglishProfile _onboardingEnglishProfile = OnboardingEnglishProfile.Native;
    private OnboardingNativeRegion _onboardingNativeRegion = OnboardingNativeRegion.UsCanada;
    private OnboardingNonNativeRegion _onboardingNonNativeRegion = OnboardingNonNativeRegion.SouthAsian;
    private bool _onboardingShowAllModels;
    private ComputeBackend? _resolvedBackend;
    private string _currentPage = "History";
    private string _sidebarModelName = "Whisper tiny.en";
    private IReadOnlyList<InstalledModel> _installedModels = [];
    private IReadOnlyDictionary<string, IReadOnlySet<ComputeBackend>> _availableBackendsByModel =
        new Dictionary<string, IReadOnlySet<ComputeBackend>>(StringComparer.Ordinal);
    private HashSet<string> _readyRemoteModelIds = new(StringComparer.Ordinal);
    private ComputeBackend _modelBackendFilter = ComputeBackend.Auto;
    private ShrutiSettings _settings = ShrutiSettings.Default;
    private Guid? _observedRun;
    private CancellationTokenSource? _observation;

    public MainWindow(
        DictationShellController controller,
        IAudioCaptureService audioCaptureService,
        ISettingsRepository settingsRepository,
        TranscriptionOptionsProvider transcriptionOptionsProvider,
        ModelCatalog modelCatalog,
        IModelManager modelManager,
        DictationTriggerRouter triggerRouter,
        WindowsTargetFocusService targetFocusService,
        WindowsGlobalTriggerService triggerService,
        WindowsTrayIconService trayIconService,
        IWindowsWindowVisibility windowVisibility,
        CloudTranscriptionAdapterRegistry? cloudAdapterRegistry = null,
        ICloudApiKeyStore? cloudApiKeyStore = null,
        AnalyticsEndpointConfig? analyticsEndpoint = null,
        AnalyticsStateStore? analyticsStateStore = null,
        PostHogAnalyticsClient? dailyAnalyticsClient = null)
    {
        InitializeComponent();
        ReplaceSelectionMenuItem.RegisterPropertyChangedCallback(ToggleMenuFlyoutItem.IsCheckedProperty, (_, _) =>
        {
            bool replace = ReplaceSelectionMenuItem.IsChecked;
            ReplaceSelectionMenuItem.Text = replace ? "Disable selection replacement" : "Enable selection replacement";
            InsertPreviewButton.Content = replace ? "Replace selection" : "Insert";
            AutomationProperties.SetName(InsertPreviewButton, replace ? "Replace selected text with preview transcript" : "Insert preview transcript");
        });
        TriggerStatusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            TriggerStatusText.Visibility = string.IsNullOrEmpty(TriggerStatusText.Text) ? Visibility.Collapsed : Visibility.Visible);
        AppIcon.Apply(AppWindow);
        HistoryPage.ModelsRequested += (_, _) => ShowPage("Models");

        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _audioCaptureService = audioCaptureService ?? throw new ArgumentNullException(nameof(audioCaptureService));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _transcriptionOptionsProvider = transcriptionOptionsProvider ?? throw new ArgumentNullException(nameof(transcriptionOptionsProvider));
        _modelCatalog = modelCatalog ?? throw new ArgumentNullException(nameof(modelCatalog));
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _triggerRouter = triggerRouter ?? throw new ArgumentNullException(nameof(triggerRouter));
        _targetFocusService = targetFocusService ?? throw new ArgumentNullException(nameof(targetFocusService));
        _triggerService = triggerService ?? throw new ArgumentNullException(nameof(triggerService));
        _trayIconService = trayIconService ?? throw new ArgumentNullException(nameof(trayIconService));
        _trayIconService.SetDarkTheme(Root.ActualTheme == ElementTheme.Dark);
        _windowVisibility = windowVisibility ?? throw new ArgumentNullException(nameof(windowVisibility));
        if (analyticsStateStore is not null && dailyAnalyticsClient is not null)
        {
            _dailyAnalyticsScheduler = new AnalyticsPingScheduler(
                analyticsEndpoint,
                analyticsStateStore,
                dailyAnalyticsClient,
                isEnabled: () => _settings.AnalyticsEnabled,
                collectMetadata: CollectDailyAnalyticsMetadata);
        }
        _cloudAdapterRegistry = cloudAdapterRegistry;
        _cloudApiKeyStore = cloudApiKeyStore;
        _floatingBars = new FloatingBarManager(_windowVisibility);
        _floatingBars.TriggerRequested += async (_, _) =>
            await RaiseTriggerAsync(DictationTriggerKind.FloatingButton, "floating-pill");
        _floatingBars.ResumeRequested += async (_, _) => { if (_controller.State.IsPaused) await _controller.PauseAsync(); };
        _floatingBars.CancelRequested += async (_, _) => await _controller.CancelAsync();
        _floatingBars.DismissRequested += (_, _) => FloatingBarCheckBox.IsOn = false;
        _floatingBars.SettingsRequested += FloatingBar_SettingsRequested;
        _floatingBars.DisplaysChanged += (_, _) => RefreshFloatingMonitorControls();
        _windowHandle = WindowNative.GetWindowHandle(this);
        _windowMessageHost = new WindowsWindowMessageHost(_windowHandle);
        _triggerDispatcher = new DictationTriggerDispatcher(_triggerService, _triggerRouter);

        HistoryPage.StartTrainingSample = _controller.StartTrainingSampleAsync;
        HistoryPage.DictationRequested += async (_, _) =>
        {
            if (!_controller.State.IsRunning && FindInstalledModel(_settings.SelectedModelId) is null)
                ShowPage("Models");
            else
                await RaiseTriggerAsync(DictationTriggerKind.AppButton, "transcriptions");
        };
        _controller.StateChanged += Controller_StateChanged;
        DictionaryEditor.SuggestionVisibilityChanged += (_, _) =>
        {
            DictionaryNavLabel.Text = DictionaryEditor.HasSuggestion ? "Dictionary (1)" : "Dictionary";
            AutomationProperties.SetName(DictionaryNavButton,
                DictionaryEditor.HasSuggestion ? "Dictionary, one correction to review" : "Dictionary");
        };
        DictionaryEditor.ObservationSettingsChanged += async (_, _) =>
        {
            if (!_settingsLoaded || _isApplyingSettings) return;
            if (!DictionaryEditor.ObserveCorrections)
            {
                _observation?.Cancel();
                DictionaryEditor.ShowObservedCorrection(null, "");
            }
            await PersistSettingsAsync();
        };
        _controller.AudioLevelChanged += Controller_AudioLevelChanged;
        _windowMessageHost.MessageReceived += WindowMessageHost_MessageReceived;
        _trayIconService.CommandInvoked += TrayIconService_CommandInvoked;
        AppWindow.Closing += AppWindow_Closing;
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        Root.ActualThemeChanged += Root_ActualThemeChanged;
        ResizeForCurrentDisplay();
        ConfigureAppTitleBar();

        InsertionModeComboBox.SelectedIndex = 0;
        ThemeComboBox.SelectedIndex = 0;
        BackendPreferenceComboBox.SelectedIndex = 0;
        UpdateDailyAnalyticsDescription();
        PopulateModelSelectionComboBox();
        ShowPage("History");
        ConfigureNativeTriggers();
        StartTriggerDispatch();
        UpdateView();
    }

    public void ShowFromExternalActivation()
    {
        ShowMainWindow();
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 900;
        double width = compact ? 96 : 232;
        SettingsHeader.Padding = compact ? new Thickness(32, 6, 32, 0) : new Thickness(32, 14, 32, 0);
        SettingsSections.Margin = compact ? new Thickness(0, 4, 0, 4) : new Thickness(0, 8, 0, 8);
        SetupNavColumn.Width = new GridLength(compact ? 160 : 232);
        SetupNavRail.Padding = compact ? new Thickness(8, 24, 8, 16) : new Thickness(20, 42, 18, 24);
        SetupBody.Padding = compact ? new Thickness(24, 20, 24, 20) : new Thickness(40, 32, 40, 32);
        if (NavigationColumn.Width.Value == width) return;

        NavigationColumn.Width = new GridLength(width);
        NavLayout.Padding = compact ? new Thickness(4, 8, 4, 8) : new Thickness(12, 16, 12, 16);
        SidebarModel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactModelButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { HistoryNavButton, InsightsNavButton, DictionaryNavButton, SnippetsNavButton, ModelsNavButton, SettingsNavButton })
        {
            var stack = (StackPanel)button.Content;
            stack.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
            stack.Spacing = compact ? 2 : 12;
            ((TextBlock)stack.Children[1]).FontSize = compact ? 12 : 14;
            button.Height = compact ? 48 : 42;
            button.Padding = new Thickness(compact ? 0 : 12, 0, compact ? 0 : 12, 0);
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
    }

    private void SetModelAvailability(bool? installed)
    {
        (BackendSummaryText.Text, CompactModelStatus.Glyph) = installed switch
        {
            true => ("Installed", "\uE73E"),
            false => ("Not installed", "\uE896"),
            null => ("Unavailable", "\uE7BA")
        };
        CompactModelStatus.Visibility = Visibility.Visible;
        CompactInstallStatus.Text = installed == true ? string.Empty : BackendSummaryText.Text;
        CompactInstallStatus.Visibility = installed == true ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSidebarModel()
    {
        ModelSummaryText.Text = _sidebarModelName;
        string processor = ActiveComputeBadgeText.Text == "AUTO" ? "Auto processor" : $"{ActiveComputeBadgeText.Text} processor";
        string description = $"{_sidebarModelName} · {processor} · {BackendSummaryText.Text}";
        SidebarModelHint.Content = CompactModelHint.Content = description;
        AutomationProperties.SetHelpText(CompactModelButton, description);
    }

    private void ResizeForCurrentDisplay()
    {
        uint dpi = GetDpiForWindow(_windowHandle);
        double dpiScale = dpi == 0 ? 1 : dpi / DefaultDpi;
        double desiredWidth = PreferredWindowWidthDip * dpiScale;
        double desiredHeight = PreferredWindowHeightDip * dpiScale;

        DisplayArea displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;
        double availableWidth = Math.Max(1, workArea.Width - WorkAreaMarginPixels);
        double availableHeight = Math.Max(1, workArea.Height - WorkAreaMarginPixels);
        double fitScale = Math.Min(1, Math.Min(availableWidth / desiredWidth, availableHeight / desiredHeight));

        AppWindow.Resize(new SizeInt32(
            checked((int)Math.Round(desiredWidth * fitScale)),
            checked((int)Math.Round(desiredHeight * fitScale))));
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        await _controller.RetryAsync();
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        await _controller.CopyPreviewTextAsync(TranscriptPreviewBox.Text);
    }

    private async void InsertPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        await _controller.InsertPreviewAsync(
            TranscriptPreviewBox.Text,
            ReplaceSelectionMenuItem.IsChecked);
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Settings");
    }

    private void NavigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page })
        {
            ShowPage(page);
        }
    }

    private async void InsertionModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_controller is null)
        {
            return;
        }

        _controller.SetInsertionMode(GetSelectedInsertionMode());
        await PersistSettingsAsync();
    }

    private async void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Root is null)
        {
            return;
        }

        Root.RequestedTheme = GetSelectedTheme();
        UpdateAppTitleBarTheme();
        await PersistSettingsAsync();
    }

    private async void BackendPreferenceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateComputeButtons();
        await PersistSettingsAsync();
    }

    private void CatalogFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioMenuFlyoutItem { Tag: string tag } ||
            !Enum.TryParse(tag, out ComputeBackend backend)) return;
        _modelBackendFilter = backend;
        UpdateComputeButtons();
        RenderModelCatalog();
    }

    private void BackendButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string backend } ||
            !Enum.TryParse(backend, out ComputeBackend selectedBackend))
        {
            return;
        }

        ModelCatalogEntry activeModel = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings);
        if (selectedBackend != ComputeBackend.Auto && !GetAvailableBackends(activeModel).Contains(selectedBackend))
        {
            SelectedModelStatusText.Text =
                $"{activeModel.DisplayName} cannot run on {selectedBackend.ToString().ToUpperInvariant()} on this PC. " +
                "Choose a compatible model first.";
            UpdateComputeButtons();
            return;
        }

        SelectComboBoxItem(BackendPreferenceComboBox, backend);
        UpdateComputeButtons();
    }

    private void ReplayWelcomeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.State.IsRunning)
        {
            TriggerStatusText.Text = "Finish dictation before replaying setup.";
            return;
        }
        _ = ReplayOnboardingAsync();
    }

    private async void HelpMeChooseModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isModelOperationRunning || _isModelChooserDialogOpen)
        {
            return;
        }

        if (_controller.State.IsRunning)
        {
            ModelsStatusText.Text = "Finish dictation before changing your speech model.";
            return;
        }

        _isModelChooserDialogOpen = true;
        try
        {
            ModelCatalogEntry? chosen = await ShowModelChooserDialogAsync();
            if (chosen is null)
            {
                return;
            }

            if (FindInstalledModel(chosen.Id) is null)
            {
                await DownloadModelAsync(chosen);
            }
            else
            {
                await SetSelectedModelAsync(chosen.Id);
            }
        }
        finally
        {
            _isModelChooserDialogOpen = false;
        }
    }

    private void OnboardingNextButton_Click(object sender, RoutedEventArgs e)
    {
        SetOnboardingStep(_onboardingStep + 1);
    }

    private async void OnboardingMicrophoneButton_Click(object sender, RoutedEventArgs e)
    {
        OnboardingMicrophoneButton.IsEnabled = false;
        OnboardingMicrophoneError.IsOpen = false;
        OnboardingMicrophoneButton.Content = "Checking microphone";
        OnboardingMicStatusText.Text = "Checking access. Allow the Windows microphone prompt if it appears.";
        try
        {
            await LoadAudioDevicesAsync();
            if (!_audioDevicesLoaded)
            {
                ShowOnboardingMicrophoneError();
                return;
            }

            // Enumeration alone does not request access or prove that audio can arrive.
            await using IAudioCaptureSession capture = await Task.Run(() => _audioCaptureService.StartAsync(
                _controller.AudioOptions, AudioFormat.Speech16KhzMono, CancellationToken.None));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var frames = capture.Frames.GetAsyncEnumerator(timeout.Token);
            if (!await frames.MoveNextAsync())
            {
                throw new InvalidOperationException("The microphone did not supply audio.");
            }
            await capture.StopAsync(CancellationToken.None);
            SetOnboardingStep(2);
        }
        catch (Exception)
        {
            ShowOnboardingMicrophoneError();
        }
        finally
        {
            OnboardingMicrophoneButton.IsEnabled = true;
        }
    }

    private void ShowOnboardingMicrophoneError()
    {
        OnboardingMicStatusText.Text = string.Empty;
        OnboardingMicrophoneError.IsOpen = true;
        OnboardingMicrophoneButton.Content = "Retry microphone check";
    }

    private async void OnboardingModelActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isOnboardingModelOperation ||
            SetupSpeechModels.SelectedItem is not ListViewItem selectedItem ||
            UnwrapOnboardingModel(selectedItem.Tag) is not ModelCatalogEntry model)
            return;

        if (model.IsRemoteApi)
        {
            SetOnboardingStep(3);
            return;
        }

        _isOnboardingModelOperation = true;
        ModelInstallError.IsOpen = false;
        SetupSpeechModels.IsEnabled = OnboardingModelActionButton.IsEnabled = OnboardingToggleAllModelsButton.IsEnabled = false;
        SetOnboardingChoiceButtonsEnabled(false);
        try
        {
            bool selected;
            if (FindInstalledModel(model.Id) is null)
            {
                OnboardingModelStatusText.Text = $"Downloading {model.DisplayName}.";
                OnboardingModelProgressBar.Value = 0;
                OnboardingModelProgressBar.Visibility = Visibility.Visible;
                selected = await DownloadModelAsync(model);
            }
            else
            {
                selected = await SetSelectedModelAsync(model.Id);
            }
            if (selected) SetOnboardingStep(3);
            else OnboardingModelStatusText.Text = ModelInstallError.IsOpen ? ModelInstallError.Message : ModelsStatusText.Text;
        }
        catch (Exception ex)
        {
            OnboardingModelStatusText.Text = DiagnosticTextRedactor.Redact(ex.Message);
        }
        finally
        {
            _isOnboardingModelOperation = false;
            SetupSpeechModels.IsEnabled = OnboardingToggleAllModelsButton.IsEnabled = true;
            SetOnboardingChoiceButtonsEnabled(true);
            OnboardingModelProgressBar.Visibility = Visibility.Collapsed;
            UpdateOnboardingModelState();
        }
    }

    private void SetupSpeechModels_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        OnboardingModelStatusText.Text = string.Empty;
        UpdateOnboardingModelState();
    }

    private void OnboardingEnglishProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_isOnboardingModelOperation ||
            sender is not Button { Tag: string tag } ||
            !Enum.TryParse(tag, out OnboardingEnglishProfile profile))
        {
            return;
        }

        _onboardingEnglishProfile = profile;
        _onboardingShowAllModels = false;
        OnboardingModelStatusText.Text = string.Empty;
        PopulateSetupSpeechModels();
        UpdateOnboardingModelState();
    }

    private void OnboardingNativeRegion_Click(object sender, RoutedEventArgs e)
    {
        if (_isOnboardingModelOperation ||
            sender is not Button { Tag: string tag } ||
            !Enum.TryParse(tag, out OnboardingNativeRegion region))
        {
            return;
        }

        _onboardingNativeRegion = region;
        _onboardingShowAllModels = false;
        OnboardingModelStatusText.Text = string.Empty;
        PopulateSetupSpeechModels();
        UpdateOnboardingModelState();
    }

    private void OnboardingNonNativeRegion_Click(object sender, RoutedEventArgs e)
    {
        if (_isOnboardingModelOperation ||
            sender is not Button { Tag: string tag } ||
            !Enum.TryParse(tag, out OnboardingNonNativeRegion region))
        {
            return;
        }

        _onboardingNonNativeRegion = region;
        _onboardingShowAllModels = false;
        OnboardingModelStatusText.Text = string.Empty;
        PopulateSetupSpeechModels();
        UpdateOnboardingModelState();
    }

    private void OnboardingToggleAllModels_Click(object sender, RoutedEventArgs e)
    {
        if (_isOnboardingModelOperation) return;
        _onboardingShowAllModels = !_onboardingShowAllModels;
        OnboardingModelStatusText.Text = string.Empty;
        PopulateSetupSpeechModels();
        UpdateOnboardingModelState();
    }

    private void SetupCleanupOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SetupCleanupStatus.Text = string.Empty;
        UpdateSetupCleanupAction();
    }

    private void UpdateSetupCleanupAction()
    {
        SetupCleanupAction.IsEnabled = SetupCleanupOptions.IsEnabled && SetupCleanupOptions.SelectedItem is not null;
        bool download = SetupCleanupOptions.SelectedItem is ListViewItem { Tag: LocalCleanupModel model } &&
            !QualityControl.IsInstalled(model);
        SetupCleanupAction.Content = download ? "Download and use" : "Continue";
    }

    private async void SetupCleanupAction_Click(object sender, RoutedEventArgs e)
    {
        if (!SetupCleanupAction.IsEnabled || SetupCleanupOptions.SelectedItem is not ListViewItem option) return;
        SetupCleanupOptions.IsEnabled = SetupCleanupAction.IsEnabled = false;
        try
        {
            var model = option.Tag as LocalCleanupModel;
            if (model is not null && !QualityControl.IsInstalled(model))
            {
                SetupCleanupStatus.Text = $"Downloading and verifying {model.Name}.";
                SetupCleanupProgress.Visibility = Visibility.Visible;
            }
            string? error = await QualityControl.ApplySetupChoiceAsync(option.Tag is not TranscriptCleanupMode.Off, model);
            if (error is null) SetOnboardingStep(4);
            else SetupCleanupStatus.Text = error;
        }
        finally
        {
            SetupCleanupOptions.IsEnabled = true;
            UpdateSetupCleanupAction();
            SetupCleanupProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnboardingFinishButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShrutiSettings completed = _settings with { HasCompletedOnboarding = true };
            await _settingsRepository.SaveAsync(completed, CancellationToken.None);
            _settings = completed;
            OnboardingLayer.Visibility = Visibility.Collapsed;
            AppNavigation.Visibility = Visibility.Visible;
            AppPages.Visibility = Visibility.Visible;
            ShowPage("History");
            HistoryNavButton.Focus(FocusState.Programmatic);
            UpdateFloatingBar();
        }
        catch (Exception ex)
        {
            OnboardingDoneText.Text = $"Could not save setup: {DiagnosticTextRedactor.Redact(ex.Message)}. Try again.";
        }
    }

    private async void ModelSelectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingModelSelection || _isApplyingSettings)
        {
            return;
        }

        await PersistSettingsAsync();
    }

    private void SettingsSection_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (SupportSection is null) return;
        DictationSection.Visibility = sender.SelectedItem == DictationTab ? Visibility.Visible : Visibility.Collapsed;
        AppearanceSection.Visibility = sender.SelectedItem == AppearanceTab ? Visibility.Visible : Visibility.Collapsed;
        SupportOutcome.Visibility = SupportSection.Visibility = sender.SelectedItem == SupportTab ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.ChangeView(null, 0, null, true);
    }

    private async void TriggerConfigurationToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settingsLoaded && !_isApplyingSettings) UpdateShortcutEmphasis();
        await ApplyTriggerConfigurationAsync();
    }

    private void UpdateShortcutEmphasis()
    {
        GlobalShortcutKeys.Opacity = GlobalHotkeyCheckBox.IsOn ? 1 : 0.68;
        PushToTalkShortcutKeys.Opacity = PushToTalkCheckBox.IsOn ? 1 : 0.68;
    }

    private async void ChangeHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await ChangeShortcutAsync(holdToTalk: true);
    }

    private async void ChangeSinglePressHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        await ChangeShortcutAsync(holdToTalk: false);
    }

    private async Task ChangeShortcutAsync(bool holdToTalk)
    {
        if (_isEditingShortcut) return;
        await EnsureSettingsLoadedAsync();
        if (_isEditingShortcut) return;
        if (_controller.State.IsRunning)
        {
            TriggerStatusText.Text = "Finish dictation before changing a shortcut.";
            return;
        }

        _isEditingShortcut = true;
        UpdateFloatingBar();
        TriggerConfiguration original = _triggerService.Configuration;
        TriggerConfiguration restore = original;
        try
        {
            await _triggerService.ConfigureAsync(original with
            {
                EnableGlobalHotkey = false,
                EnablePushToTalk = false,
                EnableFloatingWindowShortcut = false
            }, CancellationToken.None);
            _trayIconService.SetDictationCommandsEnabled(false);
            var dialog = new ShortcutCaptureDialog(this, _windowHandle, Root.XamlRoot,
                (holdToTalk ? original.PushToTalkKey : original.HotkeyGesture) ?? string.Empty,
                holdToTalk, async gesture =>
                {
                    TriggerConfiguration updated = holdToTalk
                        ? original with { PushToTalkKey = gesture }
                        : original with { HotkeyGesture = gesture };

                    // Probe availability while our own registrations are suspended.
                    WindowsHotkeyParser.TryParse(gesture, out WindowsHotkey? hotkey, out _);
                    if (hotkey is null && WindowsVirtualKey.TryParse(gesture, out uint key, out _) && key is >= 0x70 and <= 0x87)
                    {
                        hotkey = new WindowsHotkey(0, key, gesture);
                    }
                    if (hotkey is not null)
                    {
                        const int probeId = 0x5350;
                        var registration = new Win32HotkeyRegistration();
                        if (!registration.Register(_windowHandle, probeId, hotkey!))
                            throw new InvalidOperationException("That shortcut is in use by Windows or another app. Record a different shortcut.");
                        registration.Unregister(_windowHandle, probeId);
                    }

                    await _settingsGate.WaitAsync();
                    try
                    {
                        await _triggerService.ConfigureAsync(updated, CancellationToken.None);
                        ShrutiSettings updatedSettings = _settings with { TriggerConfiguration = updated };
                        await _settingsRepository.SaveAsync(updatedSettings, CancellationToken.None);
                        _settings = updatedSettings;
                        _transcriptionOptionsProvider.ApplySettings(_settings);
                        restore = updated;
                    }
                    catch
                    {
                        await _triggerService.ConfigureAsync(original with
                        {
                            EnableGlobalHotkey = false,
                            EnablePushToTalk = false,
                            EnableFloatingWindowShortcut = false
                        }, CancellationToken.None);
                        throw;
                    }
                    finally
                    {
                        _settingsGate.Release();
                    }
                });
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            TriggerStatusText.Text = DiagnosticTextRedactor.Redact(exception.Message);
        }
        finally
        {
            try
            {
                await _triggerService.ConfigureAsync(restore, CancellationToken.None);
                ApplyTriggerConfigurationToControls(restore);
                _trayIconService.SetDictationCommandsEnabled(restore.EnableTrayMenu);
                if (restore != original) TriggerStatusText.Text = "Shortcut saved.";
            }
            catch (Exception exception)
            {
                TriggerStatusText.Text = DiagnosticTextRedactor.Redact(exception.Message);
            }
            _isEditingShortcut = false;
            UpdateFloatingBar();
        }
    }

    private async void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            _ = RememberExternalTargetAfterDeactivationAsync();
            return;
        }

        await EnsureSettingsLoadedAsync();
        await RefreshInstalledModelsAsync();
        await RefreshTranscriptionReadinessAsync();
        if (!_audioDevicesLoaded)
        {
            await LoadAudioDevicesAsync();
        }
    }

    private async Task RememberExternalTargetAfterDeactivationAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(125)).ConfigureAwait(false);
            if (!_isDisposed)
            {
                await _targetFocusService
                    .RememberCurrentForegroundTargetAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort cache refresh; dictation can still fall back to preview.
        }
    }

    private void Root_ActualThemeChanged(FrameworkElement sender, object args)
    {
        _trayIconService.SetDarkTheme(Root.ActualTheme == ElementTheme.Dark);
        UpdateAppTitleBarTheme();
        UpdateComputeButtons();
        foreach (var button in new[] { HistoryNavButton, InsightsNavButton, DictionaryNavButton, SnippetsNavButton, ModelsNavButton, SettingsNavButton })
            SetNavigationButtonState(button, Equals(button.Tag, _currentPage));
        RenderModelCatalog();
        UpdateView();
    }

    private void ConfigureAppTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        SetTitleBar(TitleBarDragArea);
        UpdateAppTitleBarLayout();
        UpdateAppTitleBarTheme();
    }

    private void UpdateAppTitleBarLayout()
    {
        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        uint dpi = GetDpiForWindow(_windowHandle);
        double scale = dpi == 0 ? 1 : dpi / DefaultDpi;

        double rightInset = titleBar.RightInset > 0 ? titleBar.RightInset / scale : 140;
        TitleBarRow.Height = new GridLength(PreferredTitleBarHeightDip);
        CaptionButtonInsetColumn.Width = new GridLength(rightInset);
    }

    private void UpdateAppTitleBarTheme()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool isDark = Root.ActualTheme == ElementTheme.Dark;
        Windows.UI.Color background = isDark
            ? Windows.UI.Color.FromArgb(255, 30, 28, 25)
            : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        Windows.UI.Color foreground = isDark
            ? Windows.UI.Color.FromArgb(255, 243, 241, 238)
            : Windows.UI.Color.FromArgb(255, 30, 28, 25);
        Windows.UI.Color mutedForeground = isDark
            ? Windows.UI.Color.FromArgb(255, 169, 164, 155)
            : Windows.UI.Color.FromArgb(255, 92, 88, 80);
        Windows.UI.Color hoverBackground = isDark
            ? Windows.UI.Color.FromArgb(255, 42, 39, 35)
            : Windows.UI.Color.FromArgb(255, 243, 241, 238);
        Windows.UI.Color pressedBackground = isDark
            ? Windows.UI.Color.FromArgb(255, 52, 48, 43)
            : Windows.UI.Color.FromArgb(255, 231, 228, 223);

        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = mutedForeground;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hoverBackground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressedBackground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveForegroundColor = mutedForeground;
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        args.Cancel = true;
        _windowVisibility.Hide(_windowHandle);
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        DisposeNativeTriggers();
    }

    private bool WindowMessageHost_MessageReceived(WindowsWindowMessage message)
    {
        // Display and device notifications can arrive before Windows finishes arranging monitors.
        if (message.Id is 0x007E or 0x0219) // WM_DISPLAYCHANGE, WM_DEVICECHANGE
            _floatingBars.ScheduleDisplayRefresh();
        return _triggerService.HandleWindowMessage(message.Id, message.WParam) ||
            _trayIconService.HandleWindowMessage(message);
    }

    private void Controller_StateChanged(object? sender, EventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            UpdateCorrectionObservation();
            UpdateView();
            if (!_controller.State.IsRunning)
            {
                if (_currentPage == "History") _ = HistoryPage.RefreshAsync();
                if (_currentPage == "Insights") _ = InsightsPage.RefreshAsync();
            }
        });
    }

    private void UpdateCorrectionObservation()
    {
        if (_isDisposed) return;
        if (_controller.State.IsRunning)
        {
            _observation?.Cancel();
            return;
        }
        var result = _controller.LastResult;
        if (result?.Inserted != true || _observedRun == result.Id) return;
        _observedRun = result.Id;
        _observation?.Cancel();
        if (!_settingsLoaded || !DictionaryEditor.ObserveCorrections || result.Language is not { Length: > 0 } language ||
            result.Target is not { } target || result.InsertionResult?.TargetRuntimeId is not { Length: > 0 } runtimeId ||
            result.Transcript?.Text is not { Length: > 0 } inserted) return;
        var source = new CancellationTokenSource();
        _observation = source;
        _ = ObserveCorrectionAsync(target, runtimeId, inserted, language, DictionaryEditor.ObservationSeconds, source);
    }

    private async Task ObserveCorrectionAsync(FocusTarget target, int[] runtimeId, string inserted,
        string language, int seconds, CancellationTokenSource source)
    {
        try
        {
            PreviewCorrectionSuggestion? last = null;
            await Task.Run(() => WindowsInsertedTextObserver.Observe(target, runtimeId, inserted, TimeSpan.FromSeconds(seconds),
                edited =>
                {
                    var suggestion = edited is null || edited == inserted ? null :
                        PreviewCorrectionSuggestion.Create(inserted, edited, requireSingleWordEdit: true);
                    if (suggestion == last) return;
                    last = suggestion;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && !source.IsCancellationRequested && DictionaryEditor.ObserveCorrections &&
                            _controller.LastResult?.Id == _observedRun && ReferenceEquals(_observation, source))
                            DictionaryEditor.ShowObservedCorrection(suggestion, language);
                    });
                }, source.Token));
        }
        finally
        {
            if (ReferenceEquals(_observation, source)) _observation = null;
            source.Dispose();
        }
    }

    private void Controller_AudioLevelChanged(object? sender, AudioLevelFrame level)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _floatingBars.UpdateAudioLevel(level.Peak);
        });
    }

    private async Task LoadAudioDevicesAsync()
    {
        _audioDevicesLoaded = false;
        AudioDeviceComboBox.IsEnabled = false;
        AudioDeviceComboBox.Visibility = Visibility.Visible;
        AudioDeviceComboBox.PlaceholderText = "Loading microphones";
        MicrophoneRecoveryPanel.Visibility = Visibility.Collapsed;
        try
        {
            IReadOnlyList<AudioInputDevice> devices = await _audioCaptureService
                .ListInputDevicesAsync(CancellationToken.None);

            AudioDeviceComboBox.ItemsSource = devices;

            if (devices.Count == 0)
            {
                ShowMicrophoneUnavailable("No microphone available");
                return;
            }

            AudioDeviceComboBox.SelectedItem =
                devices.FirstOrDefault(device => device.Id == _controller.AudioOptions.DeviceId) ??
                devices.FirstOrDefault(device => device.IsDefault) ??
                devices[0];
            AutomationProperties.SetHelpText(AudioDeviceComboBox, string.Empty);
            _audioDevicesLoaded = true;
            AudioDeviceComboBox.IsEnabled = !_controller.State.IsRunning;
        }
        catch (Exception ex)
        {
            ShowMicrophoneUnavailable("Microphone unavailable");
            AutomationProperties.SetHelpText(AudioDeviceComboBox, DiagnosticTextRedactor.Redact(ex.Message));
        }
    }

    private void ShowMicrophoneUnavailable(string message)
    {
        AudioDeviceComboBox.ItemsSource = null;
        AudioDeviceComboBox.Visibility = Visibility.Collapsed;
        MicrophoneRecoveryText.Text = message;
        MicrophoneRecoveryHelp.Text = "Connect a microphone or check access.";
        AudioDeviceComboBox.IsEnabled = false;
        MicrophoneRecoveryPanel.Visibility = Visibility.Visible;
    }

    private async void AudioDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AudioDeviceComboBox.SelectedItem is AudioInputDevice device)
        {
            ToolTipService.SetToolTip(AudioDeviceComboBox, device.DisplayName);
            _controller.SetAudioInputDevice(device.Id);
            await PersistSettingsAsync();
        }
    }

    private void PopulateModelSelectionComboBox()
    {
        _isApplyingModelSelection = true;
        try
        {
            ModelSelectionComboBox.Items.Clear();
            foreach (ModelCatalogEntry model in _modelCatalog.Models)
            {
                ModelSelectionComboBox.Items.Add(new ComboBoxItem
                {
                    Content = model.DisplayName,
                    Tag = model.Id
                });
            }

            SelectModelComboBoxItem(ShrutiSettings.DefaultModelId);
        }
        finally
        {
            _isApplyingModelSelection = false;
        }
    }

    private void SelectModelComboBoxItem(string modelId)
    {
        _isApplyingModelSelection = true;
        try
        {
            for (int index = 0; index < ModelSelectionComboBox.Items.Count; index++)
            {
                if (ModelSelectionComboBox.Items[index] is ComboBoxItem item &&
                    item.Tag is string candidateId &&
                    string.Equals(candidateId, modelId, StringComparison.Ordinal))
                {
                    ModelSelectionComboBox.SelectedIndex = index;
                    return;
                }
            }

            SelectComboBoxItem(ModelSelectionComboBox, ShrutiSettings.DefaultModelId);
        }
        finally
        {
            _isApplyingModelSelection = false;
        }
    }

    private string GetSelectedModelId()
    {
        if (ModelSelectionComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string modelId &&
            _transcriptionOptionsProvider.FindModel(modelId) is not null)
        {
            return modelId;
        }

        return ShrutiSettings.DefaultModelId;
    }

    private DictationInsertionMode GetSelectedInsertionMode()
    {
        if (InsertionModeComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string value &&
            Enum.TryParse(value, out DictationInsertionMode insertionMode))
        {
            return insertionMode;
        }

        return DictationInsertionMode.AutoInsert;
    }

    private void UseOriginalButton_Click(object sender, RoutedEventArgs e) => _controller.UseRawTranscript();
    private void ReviewCorrectionButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Dictionary");
        DictionaryEditor.ReviewPreviewCorrection(_controller.State.RawTranscript, TranscriptPreviewBox.Text);
        DictionaryEditor.StartBringIntoView();
    }

    private void UpdateView()
    {
        DictationShellState state = _controller.State;

        UserMessageText.Text = state.UserMessage;
        TranscriptPreviewBox.Text = state.TranscriptPreview;
        UseOriginalButton.Visibility = state.CanUseRawTranscript ? Visibility.Visible : Visibility.Collapsed;
        ReviewCorrectionButton.Visibility = !state.IsRunning && state.RawTranscript.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        CopyPreviewMenuItem.Visibility = state.CanCopy && state.CanInsertPreview ? Visibility.Visible : Visibility.Collapsed;
        ReplaceSelectionMenuItem.Visibility = state.CanInsertPreview ? Visibility.Visible : Visibility.Collapsed;
        RecordAgainMenuItem.Visibility = state.CanRetry && (state.CanCopy || state.CanInsertPreview) ? Visibility.Visible : Visibility.Collapsed;
        PreviewTools.Visibility = state.CanInsertPreview || state.CanUseRawTranscript || ReviewCorrectionButton.Visibility == Visibility.Visible ||
            RecordAgainMenuItem.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        string errorText = FormatErrorText(state);
        PreviewHeading.Text = state.CanInsertPreview ? $"Review text for {state.TargetDescription}" :
            state.CanCopy ? "Recover transcript" : "Dictation needs attention";
        ErrorText.Text = errorText;
        ErrorNotice.Visibility = string.IsNullOrWhiteSpace(errorText)
            ? Visibility.Collapsed
            : Visibility.Visible;

        RetryButton.IsEnabled = state.CanRetry;
        RetryButton.Visibility = state.CanRetry && !state.CanCopy && !state.CanInsertPreview ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.IsEnabled = state.CanCopy;
        CopyButton.Visibility = state.CanCopy && !state.CanInsertPreview ? Visibility.Visible : Visibility.Collapsed;
        InsertPreviewButton.IsEnabled = state.CanInsertPreview;
        InsertPreviewButton.Visibility = state.CanInsertPreview ? Visibility.Visible : Visibility.Collapsed;
        if (!state.CanInsertPreview)
        {
            ReplaceSelectionMenuItem.IsChecked = false;
        }

        TranscriptPreviewBox.IsReadOnly = !state.CanInsertPreview;
        InsertionModeComboBox.IsEnabled = !state.IsRunning;
        AudioDeviceComboBox.IsEnabled = !state.IsRunning && _audioDevicesLoaded;
        SaveAudioSwitch.IsEnabled = !state.IsRunning;
        HistoryPage.UpdateRecordingAction(state, _controller.LastResult?.RecordingSaveFailed == true);
        PendingTranscriptPanel.Visibility = !state.IsRunning &&
            (state.CanInsertPreview || state.LastOutcome is DictationRunOutcome.Failed or DictationRunOutcome.PreviewRequired || !string.IsNullOrWhiteSpace(errorText))
            ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(UserMessageText, UserMessageText.Text);
        UpdateDiagnostics(_controller.LastResult);

        _trayIconService.UpdateDictationState(state.IsRunning);
        UpdateFloatingBar();
    }

    private async void SaveAudioSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings) return;
        _controller.KeepRecordings = SaveAudioSwitch.IsOn;
        await PersistSettingsAsync();
    }

    private async void AnalyticsEnabledSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings) return;
        await PersistSettingsAsync();
    }

    private void UsageAnalyticsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings || !UsageAnalyticsSwitch.IsEnabled ||
            _controller.Analytics is not { IsConfigured: true } analytics) return;

        bool enabled = UsageAnalyticsSwitch.IsOn;
        UsageAnalyticsSwitch.IsEnabled = false;
        if (!enabled) analytics.SetEnabled(false);
        try
        {
            _analyticsPreference.SetEnabled(enabled);
            analytics.SetEnabled(enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UsageAnalyticsSwitch.IsOn = false;
            TriggerStatusText.Text = "Reporting is off for this session. Shruti couldn't save your choice for the next launch.";
        }
        finally
        {
            UsageAnalyticsSwitch.IsEnabled = true;
        }
    }

    private async void TrayLeftClickComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings) return;
        _trayIconService.DictateOnLeftClick = TrayLeftClickComboBox.SelectedIndex == 1;
        await PersistSettingsAsync();
    }

    private async void OpenRecordingsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppDataPaths.CreateDefault().RecordingsDirectory);
            if (await Windows.System.Launcher.LaunchFolderAsync(folder)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        TriggerStatusText.Text = "Couldn't open the recordings folder.";
    }

    private async void FloatingBarCheckBox_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings) return;
        UpdateFloatingBar();
        await ApplyTriggerConfigurationAsync();
    }

    private void UpdateFloatingBar()
    {
        if (_isDisposed || !_settingsLoaded) return;
        UpdateBarPlacementVisibility();
        _floatingBars.Update(_controller.State, _pushToTalkGesture,
            FloatingBarCheckBox.IsOn && !_isEditingShortcut && _settings.HasCompletedOnboarding,
            _settings.ShowFloatingBarOnAllMonitors, _settings.FloatingBarMonitorId);
    }

    private void SettingsSelectorRow_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool stack = args.NewSize.Width < 360;
        var row = (Grid)sender;
        var selector = row.Children.OfType<ComboBox>().Single();
        Grid.SetColumnSpan(row.Children.OfType<StackPanel>().Single(), stack ? 2 : 1);
        Grid.SetColumn(selector, stack ? 1 : 2);
        Grid.SetColumnSpan(selector, stack ? 2 : 1);
        Grid.SetRow(selector, stack ? 1 : 0);
        selector.Width = stack ? double.NaN : 178;
        selector.HorizontalAlignment = stack ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        row.RowSpacing = stack ? 5 : 0;
    }

    private void UpdateBarPlacementVisibility()
    {
        bool barOn = FloatingBarCheckBox.IsOn;
        bool allDisplays = _settings.ShowFloatingBarOnAllMonitors;
        BarPlacementSettings.Visibility = barOn ? Visibility.Visible : Visibility.Collapsed;
        SingleMonitorSettings.Visibility = allDisplays ? Visibility.Collapsed : Visibility.Visible;
        BarPlacementSummary.Visibility = barOn ? Visibility.Collapsed : Visibility.Visible;
        var savedMonitor = FloatingBarMonitorComboBox.SelectedItem as ComboBoxItem;
        BarPlacementSummary.Text = allDisplays ? "When on, the bar appears on all monitors."
            : string.IsNullOrEmpty(_settings.FloatingBarMonitorId) ? "When on, the bar appears on the primary monitor."
            : FloatingBarMonitorStatusText.Visibility == Visibility.Visible ? "The saved monitor is disconnected. The bar will use the primary monitor."
            : $"When on, the bar appears on {savedMonitor?.Content}.";
    }

    private void RefreshFloatingMonitorControls()
    {
        if (_isDisposed) return;
        _isUpdatingFloatingMonitorControls = true;
        try
        {
            FloatingBarDisplayModeComboBox.SelectedIndex = _settings.ShowFloatingBarOnAllMonitors ? 1 : 0;
            FloatingBarMonitorComboBox.Items.Clear();
            var primary = new ComboBoxItem { Content = "Primary monitor", Tag = "" };
            FloatingBarMonitorComboBox.Items.Add(primary);
            ComboBoxItem selected = primary;
            bool found = string.IsNullOrEmpty(_settings.FloatingBarMonitorId);
            foreach (var monitor in _floatingBars.Monitors)
            {
                var item = new ComboBoxItem { Content = monitor.Name, Tag = monitor.Id };
                FloatingBarMonitorComboBox.Items.Add(item);
                if (string.Equals(monitor.Id, _settings.FloatingBarMonitorId, StringComparison.OrdinalIgnoreCase))
                {
                    selected = item;
                    found = true;
                }
            }
            if (!found)
            {
                selected = new ComboBoxItem { Content = "Saved monitor is disconnected", Tag = _settings.FloatingBarMonitorId };
                FloatingBarMonitorComboBox.Items.Add(selected);
            }
            FloatingBarMonitorComboBox.SelectedItem = selected;
            FloatingBarMonitorStatusText.Text = "Using the primary monitor until your saved monitor reconnects.";
            FloatingBarMonitorStatusText.Visibility = !found && !_settings.ShowFloatingBarOnAllMonitors ? Visibility.Visible : Visibility.Collapsed;
            UpdateBarPlacementVisibility();
        }
        finally { _isUpdatingFloatingMonitorControls = false; }
    }

    private async void FloatingBarDisplayPreference_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingsLoaded || _isApplyingSettings || _isUpdatingFloatingMonitorControls) return;
        await PersistSettingsAsync();
        if (!_isDisposed)
        {
            RefreshFloatingMonitorControls();
            UpdateFloatingBar();
        }
    }

    private SolidColorBrush GetBrush(string key)
    {
        ResourceDictionary applicationResources = Application.Current.Resources;
        string themeKey = Root.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (applicationResources.ThemeDictionaries.TryGetValue(themeKey, out object? themeResources) &&
            themeResources is ResourceDictionary themeDictionary &&
            themeDictionary.TryGetValue(key, out object? themeValue) &&
            themeValue is SolidColorBrush themeBrush)
        {
            return themeBrush;
        }

        return (SolidColorBrush)applicationResources[key];
    }

    private ElementTheme GetSelectedTheme()
    {
        if (ThemeComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string value &&
            Enum.TryParse(value, out ElementTheme theme))
        {
            return theme;
        }

        return ElementTheme.Default;
    }

    private AppThemePreference GetSelectedThemePreference()
    {
        return GetSelectedTheme() switch
        {
            ElementTheme.Light => AppThemePreference.Light,
            ElementTheme.Dark => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };
    }

    private ComputeBackend GetSelectedBackendPreference()
    {
        if (BackendPreferenceComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string value &&
            Enum.TryParse(value, out ComputeBackend backend))
        {
            return backend;
        }

        return ComputeBackend.Auto;
    }

    private async Task RefreshInstalledModelsAsync()
    {
        try
        {
            _installedModels = await _modelManager.ListInstalledAsync(CancellationToken.None);
            ModelsDirectoryText.Text = $"Storage: {_modelManager.ModelsDirectory}";
            RenderModelCatalog();
            UpdateSelectedModelStatus();
            UpdateOnboardingModelState();
        }
        catch (Exception ex)
        {
            ModelsStatusText.Text = $"Models could not be loaded: {DiagnosticTextRedactor.Redact(ex.Message)}";
            _resolvedBackend = null;
            SelectedModelStatusText.Text = "Model status unavailable.";
            ProcessorResolutionText.Text = "Processor unavailable.";
        }
    }

    private void RenderModelCatalog()
    {
        HelpMeChooseModelButton.IsEnabled = !_isModelOperationRunning;
        ModelListPanel.Children.Clear();
        int installedCount = _modelCatalog.Models.Count(model => FindInstalledModel(model.Id) is not null);
        IReadOnlyList<ModelCatalogEntry> visibleModels = _modelCatalog.Models
            .Where(model => ModelCatalogFiltering.IsVisibleForBackend(
                model,
                _modelBackendFilter,
                GetAvailableBackends(model)))
            .OrderByDescending(model => model.Id == _settings.SelectedModelId)
            .ThenBy(model => model.IsRemoteApi)
            .ThenByDescending(model => IsModelReadyForUse(model))
            .ThenBy(model => model.SizeBytes)
            .ToArray();
        if (!_isModelOperationRunning)
        {
            if (_modelBackendFilter == ComputeBackend.Auto)
            {
                ModelsStatusText.Text = installedCount switch
                {
                    0 => "Download a speech model or import a model file to start dictating.",
                    1 => "1 speech model installed",
                    _ => $"{installedCount} speech models installed"
                };
            }
            else if (_modelBackendFilter == ComputeBackend.Cloud)
            {
                int compatibleCount = visibleModels.Count;
                int configuredMatches = visibleModels.Count(IsModelReadyForUse);
                string matches = compatibleCount == 1 ? "1 Cloud API model" : $"{compatibleCount} Cloud API models";
                ModelsStatusText.Text = $"{matches} · {configuredMatches} configured";
            }
            else
            {
                int compatibleCount = visibleModels.Count;
                string processor = _modelBackendFilter.ToString().ToUpperInvariant();
                int installedMatches = visibleModels.Count(model => FindInstalledModel(model.Id) is not null);
                string matches = compatibleCount == 1 ? "1 model" : $"{compatibleCount} models";
                ModelsStatusText.Text = $"{matches} can run on this PC's {processor} · {installedMatches} installed";
            }
        }

        foreach (ModelCatalogEntry model in visibleModels)
        {
            ModelListPanel.Children.Add(CreateModelCard(model));
        }
        if (visibleModels.Count == 0)
        {
            ModelListPanel.Children.Add(new TextBlock
            {
                Text = "No speech models match this processor.",
                Margin = new Thickness(18),
                Style = (Style)Root.Resources["MutedTextStyle"]
            });
        }
    }

    private void ProcessorLayout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool stack = args.NewSize.Width < 480;
        Grid.SetColumnSpan(ProcessorDescription, stack ? 2 : 1);
        Grid.SetRow(ProcessorChoices, stack ? 1 : 0);
        Grid.SetColumn(ProcessorChoices, stack ? 0 : 1);
        Grid.SetColumnSpan(ProcessorChoices, stack ? 2 : 1);
        ProcessorChoices.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ((Grid)sender).RowSpacing = stack ? 8 : 0;
    }

    private void JumpToCleanup_Click(object sender, RoutedEventArgs args)
    {
        QualityControl.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        QualityControl.FocusFirstOption();
    }

    private ModelCatalogRow CreateModelCard(ModelCatalogEntry model)
    {
        bool isInstalled = IsModelReadyForUse(model);
        bool isSelected = string.Equals(_settings.SelectedModelId, model.Id, StringComparison.Ordinal);
        string language = model.LanguageHint == "en" ? "English" : model.LanguageHint.ToUpperInvariant();
        string metadata = model.IsRemoteApi
            ? (isInstalled ? $"Cloud API · {language}" : $"Cloud API · {language} · API key required")
            : $"{FormatBytes(model.SizeBytes)} · {language}";
        if (!isInstalled && model.IsBundle) metadata += " · Download only";
        var row = new ModelCatalogRow(model.DisplayName, metadata, ModelListPanel.Children.Count > 0);
        SetModelDetails(row, model);
        row.SetState(isInstalled, isInstalled && isSelected);
        if (model.IsRemoteApi)
        {
            if (!isInstalled)
            {
                var configure = new Button
                {
                    Content = "Configure",
                    IsEnabled = !_isModelOperationRunning
                };
                AutomationProperties.SetName(configure, $"Configure {model.DisplayName}");
                ToolTipService.SetToolTip(configure, "Configure API key and endpoint below.");
                configure.Click += (_, _) =>
                {
                    if (_cloudAdapterRegistry is not null &&
                        _cloudAdapterRegistry.TryResolveModel(model.Id, out ICloudTranscriptionAdapter adapter, out _))
                    {
                        CloudApiControl.SelectProvider(adapter.Definition.Id);
                    }

                    CloudApiControl.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                };
                row.AddAction(configure);
            }
            else if (!isSelected)
            {
                var select = new Button
                {
                    Tag = model.Id,
                    Content = "Set active",
                    IsEnabled = !_isModelOperationRunning
                };
                AutomationProperties.SetName(select, $"Use {model.DisplayName}");
                ToolTipService.SetToolTip(select, $"Use {model.DisplayName} for dictation.");
                select.Click += SelectModelButton_Click;
                row.AddAction(select);
            }

            return row;
        }
        if (!isInstalled)
        {
            if (!model.IsBundle)
            {
                var import = new Button
                {
                    Tag = model.Id,
                    Content = "Import",
                    IsEnabled = !_isModelOperationRunning
                };
                AutomationProperties.SetName(import, $"Import {model.DisplayName}");
                ToolTipService.SetToolTip(import, "Import a local model file");
                import.Click += ImportModelButton_Click;
                row.AddAction(import);
            }
            var download = new Button
            {
                Tag = model.Id,
                Content = "Download",
                IsEnabled = (model.DownloadUri is not null || model.IsBundle) && !_isModelOperationRunning
            };
            if (isSelected)
            {
                download.Background = GetBrush("ShrutiAccentBrush");
                download.Foreground = GetBrush("ShrutiAccentForegroundBrush");
            }
            AutomationProperties.SetName(download, $"Download {model.DisplayName}");
            ToolTipService.SetToolTip(download, $"Download and verify {model.DisplayName}.");
            download.Click += DownloadModelButton_Click;
            row.AddAction(download);
        }
        else if (!isSelected)
        {
            var remove = new Button
            {
                Tag = model.Id,
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = "Remove",
                IsEnabled = !_isModelOperationRunning
            };
            AutomationProperties.SetName(remove, $"Remove {model.DisplayName}");
            ToolTipService.SetToolTip(remove, "Remove local model");
            remove.Click += RemoveModelButton_Click;
            row.AddAction(remove);
            var select = new Button
            {
                Tag = model.Id,
                Content = "Set active",
                IsEnabled = !_isModelOperationRunning
            };
            AutomationProperties.SetName(select, $"Use {model.DisplayName}");
            ToolTipService.SetToolTip(select, $"Use {model.DisplayName} for dictation.");
            select.Click += SelectModelButton_Click;
            row.AddAction(select);
        }
        return row;
    }

    private static (string Foreground, string Background) GetComputeBrushKeys(ComputeBackend backend)
    {
        return backend switch
        {
            ComputeBackend.Npu => ("ShrutiNpuBrush", "ShrutiNpuSoftBrush"),
            ComputeBackend.Gpu => ("ShrutiGpuBrush", "ShrutiGpuSoftBrush"),
            ComputeBackend.Cpu => ("ShrutiCpuBrush", "ShrutiCpuSoftBrush"),
            ComputeBackend.Cloud => ("ShrutiAccentBrush", "ShrutiGpuSoftBrush"),
            _ => ("ShrutiTextSecondaryBrush", "ShrutiSunkenBrush")
        };
    }

    private bool IsModelReadyForUse(ModelCatalogEntry model) =>
        model.IsRemoteApi
            ? _readyRemoteModelIds.Contains(model.Id)
            : FindInstalledModel(model.Id) is not null;

    private InstalledModel? FindInstalledModel(string modelId)
    {
        return _installedModels.FirstOrDefault(model =>
            model.IsAvailable &&
            string.Equals(model.CatalogEntry.Id, modelId, StringComparison.Ordinal));
    }

    private async void DownloadModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetModelFromSender(sender, out ModelCatalogEntry model))
        {
            await DownloadModelAsync(model);
        }
    }

    private Task<bool> DownloadModelAsync(ModelCatalogEntry model) => RunModelInstallOperationAsync(
        model,
        $"Downloading {model.DisplayName}.",
        progress => _modelManager.DownloadAsync(model, progress, CancellationToken.None));

    private async void ImportModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetModelFromSender(sender, out ModelCatalogEntry model))
        {
            return;
        }

        await ChooseModelFileAsync(model);
    }

    private async Task ChooseModelFileAsync(ModelCatalogEntry model)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            ViewMode = PickerViewMode.List
        };
        picker.FileTypeFilter.Add(".bin");
        picker.FileTypeFilter.Add(".gguf");
        InitializeWithWindow.Initialize(picker, _windowHandle);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        await RunModelInstallOperationAsync(
            model,
            $"Importing {model.DisplayName}.",
            _ => _modelManager.ImportAsync(new ModelImportRequest(model, file.Path), CancellationToken.None),
            source: ModelInstallSource.Import);
    }

    private async void SelectModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetModelFromSender(sender, out ModelCatalogEntry model) &&
            IsModelReadyForUse(model))
        {
            if (await SetSelectedModelAsync(model.Id))
            {
                ModelsStatusText.Text = $"{model.DisplayName} selected for dictation.";
            }
        }
    }

    private async void RemoveModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetModelFromSender(sender, out ModelCatalogEntry model) ||
            string.Equals(_settings.SelectedModelId, model.Id, StringComparison.Ordinal))
        {
            return;
        }

        _isModelOperationRunning = true;
        ModelsStatusText.Text = $"Removing {model.DisplayName}.";
        RenderModelCatalog();
        try
        {
            bool removed = await _modelManager.RemoveAsync(model.Id, CancellationToken.None);
            ModelsStatusText.Text = removed
                ? $"{model.DisplayName} removed from local storage."
                : $"{model.DisplayName} was not installed.";
        }
        catch (Exception ex)
        {
            ModelsStatusText.Text = $"Remove failed: {DiagnosticTextRedactor.Redact(ex.Message)}";
        }
        finally
        {
            _isModelOperationRunning = false;
            await RefreshInstalledModelsAsync();
            await RefreshTranscriptionReadinessAsync();
        }
    }

    private bool TryGetModelFromSender(object sender, out ModelCatalogEntry model)
    {
        model = null!;
        if (sender is FrameworkElement { Tag: string modelId })
        {
            ModelCatalogEntry? found = _transcriptionOptionsProvider.FindModel(modelId);
            if (found is not null)
            {
                model = found;
                return true;
            }
        }

        return false;
    }

    private async Task<bool> RunModelInstallOperationAsync(
        ModelCatalogEntry model,
        string statusText,
        Func<IProgress<ModelDownloadProgress>, Task<ModelInstallResult>> operation,
        ModelInstallSource source = ModelInstallSource.Download)
    {
        if (_isModelOperationRunning)
        {
            return false;
        }

        _isModelOperationRunning = true;
        ModelsStatusText.Text = statusText;
        ModelInstallError.IsOpen = false;
        ModelTransferPercent.Text = string.Empty;
        ModelDownloadProgressBar.Value = 0;
        ModelDownloadProgressBar.IsIndeterminate = source == ModelInstallSource.Import;
        ModelDownloadProgressBar.Visibility = Visibility.Visible;
        RenderModelCatalog();

        var progress = new Progress<ModelDownloadProgress>(ReportModelDownloadProgress);
        bool selected = false;
        string? finalStatusText = null;
        string? installError = null;
        try
        {
            ModelInstallResult result = await operation(progress);
            if (result.Succeeded)
            {
                await RefreshInstalledModelsAsync();
                selected = await SetSelectedModelAsync(model.Id, refreshModels: false);
                finalStatusText = selected
                    ? $"{model.DisplayName} installed and selected for dictation."
                    : $"{model.DisplayName} installed, but it cannot run on the selected processor.";
            }
            else
            {
                installError = string.IsNullOrWhiteSpace(result.Message)
                    ? "Shruti could not verify the model files."
                    : DiagnosticTextRedactor.Redact(result.Message);
            }
        }
        catch (Exception ex)
        {
            installError = DiagnosticTextRedactor.Redact(ex.Message);
        }
        finally
        {
            _isModelOperationRunning = false;
            ModelDownloadProgressBar.Visibility = Visibility.Collapsed;
            await RefreshInstalledModelsAsync();
            await RefreshTranscriptionReadinessAsync();
            if (installError is not null)
            {
                ShowModelInstallError(model, installError, source);
            }
            else if (!string.IsNullOrWhiteSpace(finalStatusText))
            {
                ModelsStatusText.Text = finalStatusText;
            }
        }
        return selected;
    }

    private void ShowModelInstallError(ModelCatalogEntry model, string reason, ModelInstallSource source)
    {
        bool importing = source == ModelInstallSource.Import;
        ModelInstallError.Title = $"Couldn't install {model.DisplayName}";
        ModelInstallError.Message = reason;
        var retry = new Button { Content = importing ? "Choose model file" : "Retry download" };
        retry.Click += async (_, _) =>
        {
            if (importing) await ChooseModelFileAsync(model);
            else await DownloadModelAsync(model);
        };
        ModelInstallError.ActionButton = retry;
        ModelInstallError.IsOpen = true;
    }

    private void ReportModelDownloadProgress(ModelDownloadProgress progress)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (progress.Fraction is double fraction)
            {
                ModelDownloadProgressBar.IsIndeterminate = false;
                ModelDownloadProgressBar.Value = Math.Clamp(fraction * 100, 0, 100);
                ModelTransferPercent.Text = $"{ModelDownloadProgressBar.Value:F0}%";
                OnboardingModelProgressBar.IsIndeterminate = false;
                OnboardingModelProgressBar.Value = Math.Clamp(fraction * 100, 0, 100);
                if (_isOnboardingModelOperation &&
                    SetupSpeechModels.SelectedItem is ListViewItem activeItem &&
                    UnwrapOnboardingModel(activeItem.Tag) is ModelCatalogEntry activeDownload)
                {
                    OnboardingModelStatusText.Text = progress.TotalBytes is long total
                        ? $"Downloading {activeDownload.DisplayName} · {OnboardingModelProgressBar.Value:F0}% ({FormatBytes(progress.BytesReceived)} / {FormatBytes(total)})"
                        : $"Downloading {activeDownload.DisplayName} · {OnboardingModelProgressBar.Value:F0}%";
                }
            }
            else
            {
                ModelDownloadProgressBar.IsIndeterminate = true;
                ModelTransferPercent.Text = FormatBytes(progress.BytesReceived);
                OnboardingModelProgressBar.IsIndeterminate = true;
                if (_isOnboardingModelOperation &&
                    SetupSpeechModels.SelectedItem is ListViewItem activeItem &&
                    UnwrapOnboardingModel(activeItem.Tag) is ModelCatalogEntry activeDownload)
                {
                    OnboardingModelStatusText.Text = $"Downloading {activeDownload.DisplayName} · {FormatBytes(progress.BytesReceived)}";
                }
            }
        });
    }

    private async Task<bool> SetSelectedModelAsync(string modelId, bool refreshModels = true)
    {
        ModelCatalogEntry? selectedModel = _transcriptionOptionsProvider.FindModel(modelId);
        if (selectedModel is null)
        {
            return false;
        }

        ComputeBackend filter = _isOnboardingModelOperation ? ComputeBackend.Auto : _modelBackendFilter;
        ComputeBackend requestedBackend = filter != ComputeBackend.Auto
            ? filter
            : _settings.BackendPreference;
        IReadOnlySet<ComputeBackend> availableBackends = GetAvailableBackends(selectedModel);
        ComputeBackend backendPreference = ModelCatalogFiltering.NormalizeBackendPreference(
            selectedModel,
            requestedBackend,
            availableBackends);
        if (filter != ComputeBackend.Auto && backendPreference != filter)
        {
            ModelsStatusText.Text =
                $"{selectedModel.DisplayName} cannot run on {_modelBackendFilter.ToString().ToUpperInvariant()} on this PC.";
            return false;
        }

        if (!await _transcriptionOptionsProvider.CanRunModelAsync(
                selectedModel,
                backendPreference,
                CancellationToken.None))
        {
            ModelsStatusText.Text = backendPreference == ComputeBackend.Auto
                ? $"{selectedModel.DisplayName} is not ready to run on this PC."
                : $"{selectedModel.DisplayName} cannot run on {backendPreference.ToString().ToUpperInvariant()} on this PC.";
            return false;
        }

        ShrutiSettings selection = _settings with
        {
            SelectedModelId = modelId,
            BackendPreference = backendPreference
        };
        await _settingsRepository.SaveAsync(selection, CancellationToken.None);
        _settings = selection;
        _transcriptionOptionsProvider.ApplySettings(_settings);
        SelectModelComboBoxItem(modelId);
        SelectBackendPreferenceWithoutPersist(backendPreference);
        UpdateSelectedModelStatus();
        _sidebarModelName = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings).DisplayName;
        UpdateSidebarModel();
        UpdateOnboardingModelState();
        await RefreshTranscriptionReadinessAsync();
        if (refreshModels)
        {
            RenderModelCatalog();
        }

        return true;
    }

    private void UpdateSelectedModelStatus()
    {
        ModelCatalogEntry selected = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings);
        bool ready = IsModelReadyForUse(selected);
        SelectedModelStatusText.Text = ready
            ? selected.DisplayName
            : selected.IsRemoteApi ? $"{selected.DisplayName} · API key required" : $"{selected.DisplayName} · not installed";
        string? resolved = _resolvedBackend?.ToString().ToUpperInvariant();
        ProcessorResolutionText.Text = !ready
            ? (selected.IsRemoteApi ? "Configure this provider's API key below." : "Install this model first. Auto chooses a compatible processor.")
            : resolved is null ? "No processor ready for this model."
            : selected.IsRemoteApi ? "Audio will be sent to this Cloud API provider."
            : _settings.BackendPreference == ComputeBackend.Auto ? $"Auto will use {resolved} on this PC."
            : $"Set to use {resolved} on this PC.";
    }

    private void SetModelDetails(ModelCatalogRow row, ModelCatalogEntry model)
    {
        string format = model.Id switch
        {
            "openvino-whisper-base-int8" => "8-bit OpenVINO bundle",
            "whisper-large-v3-turbo-q5" => "5-bit multilingual Whisper weights (English forced)",
            "whisper-large-v3-turbo-q8" => "8-bit multilingual Whisper weights (English forced)",
            "qwen3-asr-0.6b-q8" => "8-bit Qwen3-ASR GGUF via CrispASR (multilingual)",
            "qwen3-asr-1.7b-q4k" => "4-bit Qwen3-ASR imatrix GGUF via CrispASR (strong non-native English)",
            "cohere-transcribe-2-nano-q8" => "8-bit Cohere Transcribe 2 Nano GGUF via CrispASR",
            "cohere-transcribe-2-q8" => "8-bit Cohere Transcribe 2 GGUF via CrispASR",
            "granite-speech-4.1-2b-q4k" => "4-bit IBM Granite Speech 4.1 GGUF via CrispASR (FP16 encoder)",
            _ when model.SizeBytes == _modelCatalog.Models.Min(entry => entry.SizeBytes) => "Smallest download",
            _ => string.Empty
        };
        static string ProcessorNames(IEnumerable<ComputeBackend> backends) =>
            string.Join(", ", backends.Where(b => b != ComputeBackend.Auto)
                .OrderBy(b => b).Select(b => b.ToString().ToUpperInvariant()));
        string detected = "Checking processor availability";
        if (_availableBackendsByModel.TryGetValue(model.Id, out var available))
        {
            string names = ProcessorNames(available);
            detected = names.Length == 0 ? "None detected" : names;
        }
        row.SetProcessorDetails(model.DisplayName, format, ProcessorNames(model.SupportedBackends), detected);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1_000_000_000L)
        {
            double gigabytes = bytes / 1_000_000_000d;
            return $"{gigabytes:0.##} GB";
        }

        double megabytes = bytes / 1_000_000d;
        return $"{megabytes:0.#} MB";
    }

    private async Task RaiseTriggerAsync(DictationTriggerKind kind, string sourceId)
    {
        await _triggerRouter.HandleAsync(new DictationTriggerEvent(
            kind,
            DateTimeOffset.UtcNow,
            SourceId: sourceId));
    }

    private void ConfigureNativeTriggers()
    {
        var errors = new List<string>();

        try
        {
            _triggerService.AttachWindow(_windowHandle);
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }

        try
        {
            _trayIconService.AttachWindow(_windowHandle);
            _trayIconService.SetDictationCommandsEnabled(_triggerService.Configuration.EnableTrayMenu);
            _trayIconService.SetVisible(isVisible: true);
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }

        TriggerStatusText.Text = errors.Count == 0
            ? string.Empty
            : string.Join(" ", errors);
    }

    private void StartTriggerDispatch()
    {
        _triggerDispatchTask = DispatchTriggersAsync(_triggerDispatchCancellation.Token);
    }

    private async Task DispatchTriggersAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _triggerDispatcher.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DispatcherQueue.TryEnqueue(() => TriggerStatusText.Text = DiagnosticTextRedactor.Redact(ex.Message));
        }
    }

    private async Task ApplyTriggerConfigurationAsync(bool persist = true)
    {
        if (persist && (!_settingsLoaded || _isApplyingSettings || _isEditingShortcut)) return;
        TriggerConfiguration configuration = GetTriggerConfigurationFromControls();

        try
        {
            await _triggerService.ConfigureAsync(configuration, CancellationToken.None);
            _trayIconService.SetDictationCommandsEnabled(configuration.EnableTrayMenu);
            _trayIconService.SetVisible(isVisible: true);
            UpdateView();
            HistoryPage.SetShortcut(configuration);
            TriggerStatusText.Text = string.Empty;
            if (persist)
            {
                await PersistSettingsAsync();
            }
        }
        catch (Exception ex)
        {
            ApplyTriggerConfigurationToControls(_triggerService.Configuration);
            TriggerStatusText.Text = DiagnosticTextRedactor.Redact(ex.Message);
        }
    }

    private TriggerConfiguration GetTriggerConfigurationFromControls()
    {
        return new TriggerConfiguration(
            EnableGlobalHotkey: GlobalHotkeyCheckBox.IsOn,
            EnablePushToTalk: PushToTalkCheckBox.IsOn,
            EnableFloatingButton: FloatingBarCheckBox.IsOn,
            EnableTrayMenu: TrayMenuCheckBox.IsOn,
            HotkeyGesture: _globalHotkeyGesture,
            PushToTalkKey: _pushToTalkGesture,
            EnableFloatingWindowShortcut: false,
            FloatingWindowShortcut: null);
    }

    private void ApplyTriggerConfigurationToControls(TriggerConfiguration configuration)
    {
        GlobalHotkeyCheckBox.IsOn = configuration.EnableGlobalHotkey;
        PushToTalkCheckBox.IsOn = configuration.EnablePushToTalk;
        TrayMenuCheckBox.IsOn = configuration.EnableTrayMenu;
        _globalHotkeyGesture = configuration.HotkeyGesture ?? string.Empty;
        _pushToTalkGesture = configuration.PushToTalkKey ?? string.Empty;
        ShortcutCaptureDialog.SetKeycaps(GlobalShortcutKeys, _globalHotkeyGesture);
        ShortcutCaptureDialog.SetKeycaps(PushToTalkShortcutKeys, _pushToTalkGesture);
        UpdateShortcutEmphasis();
        HistoryPage.SetShortcut(configuration);
    }

    private async Task EnsureSettingsLoadedAsync()
    {
        if (_settingsLoaded)
        {
            return;
        }

        await _settingsGate.WaitAsync();
        try
        {
            if (_settingsLoaded)
            {
                return;
            }

            try
            {
                _settings = await _settingsRepository.LoadAsync(CancellationToken.None);
                if (_transcriptionOptionsProvider.FindModel(_settings.SelectedModelId) is null)
                {
                    _settings = _settings with { SelectedModelId = ShrutiSettings.DefaultModelId };
                }

                _isApplyingSettings = true;
                _transcriptionOptionsProvider.ApplySettings(_settings);
                QualityControl.Configure(_settingsRepository, _settings.TranscriptQuality, _modelManager.ModelsDirectory);
                QualityControl.SettingsChanged += (_, _) => _settings = _settings with { TranscriptQuality = QualityControl.Settings };
                if (_cloudAdapterRegistry is not null && _cloudApiKeyStore is not null)
                {
                    CloudApiControl.Configure(
                        _cloudAdapterRegistry,
                        _cloudApiKeyStore,
                        () => _settings.CloudApiProviders,
                        SaveCloudProviderPreferenceAsync);
                    CloudApiControl.ConfigurationChanged += async (_, _) =>
                    {
                        await RefreshComputeAvailabilityAsync();
                        await RefreshTranscriptionReadinessAsync();
                    };
                }
                else
                {
                    CloudApiControl.Visibility = Visibility.Collapsed;
                }
                ApplySettingsToControls(_settings);
                _controller.SetInsertionMode(_settings.InsertionMode);
                _controller.SetAudioInputDevice(_settings.AudioInputDeviceId);
                Root.RequestedTheme = ToElementTheme(_settings.ThemePreference);
                await RefreshInstalledModelsAsync();
                await ApplyTriggerConfigurationAsync(persist: false);
                await RefreshTranscriptionReadinessAsync();
                _dailyAnalyticsScheduler?.Start();
            }
            catch (Exception ex)
            {
                TriggerStatusText.Text = $"Settings could not be loaded: {DiagnosticTextRedactor.Redact(ex.Message)}";
            }
            finally
            {
                _isApplyingSettings = false;
                _settingsLoaded = true;
                UpdateFloatingBar();
            }

            UpdateComputeButtons();
            if (!_settings.HasCompletedOnboarding)
            {
                ShowOnboarding();
            }
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    private void ApplySettingsToControls(ShrutiSettings settings)
    {
        if (_controller.Analytics is { IsConfigured: true } analytics)
        {
            UsageAnalyticsRow.Visibility = Visibility.Visible;
            UsageAnalyticsSwitch.IsOn = _analyticsPreference.IsEnabled;
            analytics.SetEnabled(UsageAnalyticsSwitch.IsOn);
        }
        DictionaryEditor.ApplyObservationSettings(settings);
        TrayLeftClickComboBox.SelectedIndex = settings.DictateOnTrayLeftClick ? 1 : 0;
        _trayIconService.DictateOnLeftClick = settings.DictateOnTrayLeftClick;
        FloatingBarCheckBox.IsOn = settings.ShowFloatingBar;
        AnalyticsEnabledSwitch.IsOn = settings.AnalyticsEnabled;
        RefreshFloatingMonitorControls();
        SelectComboBoxItem(InsertionModeComboBox, settings.InsertionMode.ToString());
        SelectComboBoxItem(ThemeComboBox, ToElementTheme(settings.ThemePreference).ToString());
        SelectComboBoxItem(BackendPreferenceComboBox, settings.BackendPreference.ToString());
        SelectModelComboBoxItem(settings.SelectedModelId);
        SaveAudioSwitch.IsOn = settings.AudioRetentionPolicy == AudioRetentionPolicy.Keep;
        _controller.KeepRecordings = SaveAudioSwitch.IsOn;
        ApplyTriggerConfigurationToControls(settings.TriggerConfiguration);
        UpdateComputeButtons();
    }

    private async Task PersistSettingsAsync()
    {
        if (!_settingsLoaded || _isApplyingSettings || _isEditingShortcut)
        {
            return;
        }

        await _settingsGate.WaitAsync();
        try
        {
            string selectedModelId = GetSelectedModelId();
            ModelCatalogEntry selectedModel = _transcriptionOptionsProvider.FindModel(selectedModelId) ??
                _transcriptionOptionsProvider.DefaultModel;
            ComputeBackend requestedBackend = GetSelectedBackendPreference();
            ComputeBackend backendPreference = ModelCatalogFiltering.NormalizeBackendPreference(
                selectedModel,
                requestedBackend,
                GetAvailableBackends(selectedModel));
            if (backendPreference != requestedBackend)
            {
                SelectBackendPreferenceWithoutPersist(backendPreference);
                SelectedModelStatusText.Text =
                    $"{selectedModel.DisplayName} cannot run on {requestedBackend.ToString().ToUpperInvariant()} on this PC. " +
                    "The processor setting was reset to automatic.";
            }

            _settings = new ShrutiSettings
            {
                TranscriptQuality = QualityControl.Settings,
                SuggestDictionaryCorrections = DictionaryEditor.ObserveCorrections,
                CorrectionWindowSeconds = DictionaryEditor.ObservationSeconds,
                AudioInputDeviceId = _controller.AudioOptions.DeviceId,
                SelectedModelId = selectedModelId,
                InsertionMode = GetSelectedInsertionMode(),
                ThemePreference = GetSelectedThemePreference(),
                AudioRetentionPolicy = SaveAudioSwitch.IsOn ? AudioRetentionPolicy.Keep : AudioRetentionPolicy.DeleteAfterTranscription,
                BackendPreference = backendPreference,
                HasCompletedOnboarding = _settings.HasCompletedOnboarding,
                DictateOnTrayLeftClick = _trayIconService.DictateOnLeftClick,
                ShowFloatingBar = FloatingBarCheckBox.IsOn,
                AnalyticsEnabled = AnalyticsEnabledSwitch.IsOn,
                ShowFloatingBarOnAllMonitors = FloatingBarDisplayModeComboBox.SelectedIndex == 1,
                FloatingBarMonitorId = (FloatingBarMonitorComboBox.SelectedItem as ComboBoxItem)?.Tag is string monitorId && monitorId.Length > 0 ? monitorId : null,
                TriggerConfiguration = GetTriggerConfigurationFromControls()
            };
            _transcriptionOptionsProvider.ApplySettings(_settings);
            await _settingsRepository.SaveAsync(_settings, CancellationToken.None);
            await RefreshTranscriptionReadinessAsync();
        }
        catch (Exception ex)
        {
            TriggerStatusText.Text = $"Settings could not be saved: {DiagnosticTextRedactor.Redact(ex.Message)}";
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    private void SelectBackendPreferenceWithoutPersist(ComputeBackend backend)
    {
        bool wasApplyingSettings = _isApplyingSettings;
        _isApplyingSettings = true;
        try
        {
            SelectComboBoxItem(BackendPreferenceComboBox, backend.ToString());
        }
        finally
        {
            _isApplyingSettings = wasApplyingSettings;
        }
    }

    private static void SelectComboBoxItem(ComboBox comboBox, string tag)
    {
        for (int index = 0; index < comboBox.Items.Count; index++)
        {
            if (comboBox.Items[index] is ComboBoxItem item && item.Tag is string candidate &&
                string.Equals(candidate, tag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedIndex = index;
                return;
            }
        }
    }

    private static ElementTheme ToElementTheme(AppThemePreference preference)
    {
        return preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void UpdateComputeButtons()
    {
        ComputeBackend selected = GetSelectedBackendPreference();
        var available = GetCatalogAvailableBackends();
        if (_modelBackendFilter != ComputeBackend.Auto && !available.Contains(_modelBackendFilter))
            _modelBackendFilter = ComputeBackend.Auto;
        foreach (var item in ((MenuFlyout)CatalogFilterButton.Flyout).Items.OfType<RadioMenuFlyoutItem>())
        {
            var backend = Enum.Parse<ComputeBackend>((string)item.Tag);
            item.Visibility = backend == ComputeBackend.Auto || available.Contains(backend) ? Visibility.Visible : Visibility.Collapsed;
            item.IsChecked = backend == _modelBackendFilter;
            if (item.IsChecked) CatalogFilterLabel.Text = item.Text;
        }
        UpdateComputeButtonGroup(
            [ProcessorAutoButton, ProcessorNpuButton, ProcessorGpuButton, ProcessorCpuButton],
            selected,
            GetAvailableBackends(_transcriptionOptionsProvider.GetSelectedModelEntry(_settings)));

        UpdateActiveComputeBadge(_resolvedBackend ?? selected);
    }

    private void UpdateComputeButtonGroup(
        IEnumerable<Button> buttons,
        ComputeBackend selected,
        IReadOnlySet<ComputeBackend> availableBackends)
    {
        foreach (Button button in buttons)
        {
            bool isSelected = button.Tag is string tag &&
                Enum.TryParse(tag, out ComputeBackend candidate) &&
                candidate == selected;
            if (button.Tag is string backendTag && Enum.TryParse(backendTag, out ComputeBackend backend))
            {
                button.IsEnabled = backend == ComputeBackend.Auto || availableBackends.Contains(backend);
                button.Visibility = button.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                ToolTipService.SetToolTip(
                    button,
                    button.IsEnabled
                        ? $"Run the active model on {backend}."
                        : $"{backend} is not available for the active model on this PC.");
            }
            button.Background = isSelected
                ? GetBrush("ShrutiAccentSoftBrush")
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            button.BorderBrush = isSelected
                ? GetBrush("ShrutiAccentBrush")
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            button.Foreground = GetBrush(isSelected ? "ShrutiAccentStrongBrush" : "ShrutiTextPrimaryBrush");
        }
    }

    private void UpdateActiveComputeBadge(ComputeBackend backend)
    {
        (string foreground, string background) = GetComputeBrushKeys(backend);
        ActiveComputeBadgeText.Text = backend == ComputeBackend.Auto
            ? "AUTO"
            : backend.ToString().ToUpperInvariant();
        ActiveComputeBadgeText.Foreground = GetBrush(foreground);
        ActiveComputeBadgeBorder.Background = GetBrush(background);
        UpdateSidebarModel();
    }

    private void ShowOnboarding()
    {
        AppNavigation.Visibility = Visibility.Collapsed;
        AppPages.Visibility = Visibility.Collapsed;
        OnboardingLayer.Visibility = Visibility.Visible;
        SetOnboardingStep(0);
    }

    private async Task<ModelCatalogEntry?> ShowModelChooserDialogAsync()
    {
        if (Root.XamlRoot is null)
        {
            return null;
        }

        OnboardingEnglishProfile profile = _onboardingEnglishProfile;
        OnboardingNativeRegion nativeRegion = _onboardingNativeRegion;
        OnboardingNonNativeRegion nonNativeRegion = _onboardingNonNativeRegion;
        IReadOnlySet<ComputeBackend> available = GetCatalogAvailableBackends();
        bool hasGpu = available.Contains(ComputeBackend.Gpu);
        bool hasNpu = available.Contains(ComputeBackend.Npu);
        Style computeButtonStyle = (Style)Root.Resources["ComputeButtonStyle"];

        Button CreateChoiceButton(string label) => new()
        {
            Content = label,
            Style = computeButtonStyle
        };

        void StyleChoice(Button button, bool active)
        {
            button.Background = active ? GetBrush("ShrutiAccentBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = active ? GetBrush("ShrutiAccentForegroundBrush") : GetBrush("ShrutiTextPrimaryBrush");
        }

        TextBlock SectionLabel(string text) => new()
        {
            Text = text,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetBrush("ShrutiTextSecondaryBrush")
        };

        Border PillGroup(UIElement child) => new()
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = GetBrush("ShrutiSunkenBrush"),
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(9),
            Child = child
        };

        Button nativeYesButton = CreateChoiceButton("Yes, native speaker");
        Button nativeNoButton = CreateChoiceButton("No, non-native / accented");
        var profileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        profileRow.Children.Add(nativeYesButton);
        profileRow.Children.Add(nativeNoButton);

        Button usButton = CreateChoiceButton("US / Canada");
        Button ukButton = CreateChoiceButton("UK / Australia");
        Button europeNativeButton = CreateChoiceButton("Europe / Other");
        var nativeRegionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        nativeRegionRow.Children.Add(usButton);
        nativeRegionRow.Children.Add(ukButton);
        nativeRegionRow.Children.Add(europeNativeButton);
        var nativeRegionSection = new StackPanel { Spacing = 6 };
        nativeRegionSection.Children.Add(SectionLabel("Which region is closest to your accent?"));
        nativeRegionSection.Children.Add(PillGroup(nativeRegionRow));

        Button southAsianButton = CreateChoiceButton("Indian / South Asian");
        Button eastAsianButton = CreateChoiceButton("Chinese / East Asian");
        Button europeanAccentButton = CreateChoiceButton("European");
        Button latinButton = CreateChoiceButton("Latin American");
        Button globalButton = CreateChoiceButton("Middle East / Africa / Other");
        var nonNativeRow1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        nonNativeRow1.Children.Add(southAsianButton);
        nonNativeRow1.Children.Add(eastAsianButton);
        nonNativeRow1.Children.Add(europeanAccentButton);
        var nonNativeRow2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        nonNativeRow2.Children.Add(latinButton);
        nonNativeRow2.Children.Add(globalButton);
        var nonNativeRows = new StackPanel { Spacing = 2 };
        nonNativeRows.Children.Add(nonNativeRow1);
        nonNativeRows.Children.Add(nonNativeRow2);
        var nonNativeRegionSection = new StackPanel { Spacing = 6 };
        nonNativeRegionSection.Children.Add(SectionLabel("Which accent or language background is closest to yours?"));
        nonNativeRegionSection.Children.Add(PillGroup(nonNativeRows));

        var listView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 260
        };
        AutomationProperties.SetName(listView, "Recommended speech models");
        listView.Resources["ListViewItemSelectionIndicatorBrush"] = GetBrush("ShrutiAccentBrush");
        listView.Resources["ListViewItemSelectionIndicatorPointerOverBrush"] = GetBrush("ShrutiAccentBrush");
        listView.Resources["ListViewItemSelectionIndicatorPressedBrush"] = GetBrush("ShrutiAccentBrush");
        listView.Resources["ListViewItemBackgroundSelected"] = GetBrush("ShrutiAccentSoftBrush");

        var intro = new TextBlock
        {
            Text = "Tell us how you speak English and Shruti will recommend the best fit for your voice and PC.",
            Foreground = GetBrush("ShrutiTextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        };

        var profileSection = new StackPanel { Spacing = 6 };
        profileSection.Children.Add(SectionLabel("Are you a native English speaker?"));
        profileSection.Children.Add(PillGroup(profileRow));

        var recommendationsSection = new StackPanel { Spacing = 6 };
        recommendationsSection.Children.Add(SectionLabel("Recommended for you"));
        recommendationsSection.Children.Add(listView);

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(intro);
        body.Children.Add(profileSection);
        body.Children.Add(nativeRegionSection);
        body.Children.Add(nonNativeRegionSection);
        body.Children.Add(recommendationsSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Clamp(Root.XamlRoot.Size.Height - 210, 240, 520)
        };

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            Title = "Choose a speech model",
            Content = scroller,
            PrimaryButtonText = "Download and use",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        LibraryPage.ApplyDialogAccent(dialog);
        dialog.Resources["ContentDialogMinWidth"] = Math.Clamp(Root.XamlRoot.Size.Width - 64, 360, 560);
        dialog.Resources["ContentDialogMaxWidth"] = 608d;

        void UpdatePrimaryButton()
        {
            if (listView.SelectedItem is ListViewItem item &&
                item.Tag is OnboardingModelOption option)
            {
                dialog.IsPrimaryButtonEnabled = true;
                dialog.PrimaryButtonText = FindInstalledModel(option.Model.Id) is null
                    ? "Download and use"
                    : "Use model";
            }
            else
            {
                dialog.IsPrimaryButtonEnabled = false;
            }
        }

        void RefreshChoices()
        {
            StyleChoice(nativeYesButton, profile == OnboardingEnglishProfile.Native);
            StyleChoice(nativeNoButton, profile == OnboardingEnglishProfile.NonNative);
            bool isNative = profile == OnboardingEnglishProfile.Native;
            nativeRegionSection.Visibility = isNative ? Visibility.Visible : Visibility.Collapsed;
            nonNativeRegionSection.Visibility = isNative ? Visibility.Collapsed : Visibility.Visible;

            StyleChoice(usButton, nativeRegion == OnboardingNativeRegion.UsCanada);
            StyleChoice(ukButton, nativeRegion == OnboardingNativeRegion.UkCommonwealth);
            StyleChoice(europeNativeButton, nativeRegion == OnboardingNativeRegion.EuropeOther);
            StyleChoice(southAsianButton, nonNativeRegion == OnboardingNonNativeRegion.SouthAsian);
            StyleChoice(eastAsianButton, nonNativeRegion == OnboardingNonNativeRegion.EastAsian);
            StyleChoice(europeanAccentButton, nonNativeRegion == OnboardingNonNativeRegion.European);
            StyleChoice(latinButton, nonNativeRegion == OnboardingNonNativeRegion.LatinAmerican);
            StyleChoice(globalButton, nonNativeRegion == OnboardingNonNativeRegion.GlobalOther);

            listView.Items.Clear();
            IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
                _modelCatalog,
                profile,
                nativeRegion,
                hasGpu,
                hasNpu,
                nonNativeRegion);

            ListViewItem? topPickItem = null;
            ListViewItem? installedActiveItem = null;
            foreach (OnboardingModelOption option in options)
            {
                bool installed = FindInstalledModel(option.Model.Id) is not null;
                string modelMeta = $"{option.Model.DisplayName} · {FormatBytes(option.Model.SizeBytes)}";
                var item = new ListViewItem
                {
                    Tag = option,
                    Content = SetupRecommendedOption(option.FriendlyTitle, option.IsTopPick, option.FriendlySubtitle, modelMeta, installed)
                };
                listView.Items.Add(item);
                if (option.IsTopPick) topPickItem = item;
                if (option.Model.Id == _settings.SelectedModelId && installed)
                {
                    installedActiveItem = item;
                }
            }

            listView.SelectedItem = installedActiveItem ?? topPickItem ?? (listView.Items.Count > 0 ? listView.Items[0] : null);
            UpdatePrimaryButton();
        }

        nativeYesButton.Click += (_, _) => { profile = OnboardingEnglishProfile.Native; RefreshChoices(); };
        nativeNoButton.Click += (_, _) => { profile = OnboardingEnglishProfile.NonNative; RefreshChoices(); };
        usButton.Click += (_, _) => { nativeRegion = OnboardingNativeRegion.UsCanada; RefreshChoices(); };
        ukButton.Click += (_, _) => { nativeRegion = OnboardingNativeRegion.UkCommonwealth; RefreshChoices(); };
        europeNativeButton.Click += (_, _) => { nativeRegion = OnboardingNativeRegion.EuropeOther; RefreshChoices(); };
        southAsianButton.Click += (_, _) => { nonNativeRegion = OnboardingNonNativeRegion.SouthAsian; RefreshChoices(); };
        eastAsianButton.Click += (_, _) => { nonNativeRegion = OnboardingNonNativeRegion.EastAsian; RefreshChoices(); };
        europeanAccentButton.Click += (_, _) => { nonNativeRegion = OnboardingNonNativeRegion.European; RefreshChoices(); };
        latinButton.Click += (_, _) => { nonNativeRegion = OnboardingNonNativeRegion.LatinAmerican; RefreshChoices(); };
        globalButton.Click += (_, _) => { nonNativeRegion = OnboardingNonNativeRegion.GlobalOther; RefreshChoices(); };
        listView.SelectionChanged += (_, _) => UpdatePrimaryButton();

        RefreshChoices();
        ContentDialogResult result = await dialog.ShowAsync();
        _onboardingEnglishProfile = profile;
        _onboardingNativeRegion = nativeRegion;
        _onboardingNonNativeRegion = nonNativeRegion;

        if (result == ContentDialogResult.Primary &&
            listView.SelectedItem is ListViewItem selectedItem &&
            selectedItem.Tag is OnboardingModelOption chosenOption)
        {
            return chosenOption.Model;
        }

        return null;
    }

    private async Task ReplayOnboardingAsync()
    {
        _settings = _settings with { HasCompletedOnboarding = false };
        if (_settingsLoaded)
        {
            try
            {
                await _settingsRepository.SaveAsync(_settings, CancellationToken.None);
            }
            catch (Exception ex)
            {
                TriggerStatusText.Text = $"Welcome could not be reset: {DiagnosticTextRedactor.Redact(ex.Message)}";
            }
        }

        ShowOnboarding();
    }

    private void SetOnboardingStep(int step)
    {
        _onboardingStep = Math.Clamp(step, 0, 5);
        OnboardingWelcomeStep.Visibility = _onboardingStep == 0 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingMicrophoneStep.Visibility = _onboardingStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingModelStep.Visibility = _onboardingStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingCleanupStep.Visibility = _onboardingStep == 3 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingHotkeyStep.Visibility = _onboardingStep == 4 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingDoneStep.Visibility = _onboardingStep == 5 ? Visibility.Visible : Visibility.Collapsed;

        OnboardingMicStatusText.Text = string.Empty;
        OnboardingMicrophoneError.IsOpen = false;
        OnboardingMicrophoneButton.Content = "Check microphone";
        if (_onboardingStep == 2) PopulateSetupSpeechModels();
        if (_onboardingStep == 3) PopulateSetupCleanupOptions();
        UpdateSetupShortcut();
        UpdateOnboardingModelState();

        string[] steps = ["Welcome", "Microphone", "Speech model", "Cleanup", "Shortcut", "Finish"];
        string[] icons = ["\uE9D9", "\uE720", "\uE81E", "\uE70F", "\uE765", "\uE73E"];
        SetupIllustration.Glyph = icons[_onboardingStep];
        SetupSteps.Children.Clear();
        for (int index = 0; index < steps.Length; index++)
        {
            bool current = index == _onboardingStep;
            bool completed = index < _onboardingStep;
            var foreground = GetBrush(current ? "ShrutiAccentBrush" : "ShrutiTextSecondaryBrush");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var glyph = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 16,
                Glyph = completed ? "\uE73E" : index == steps.Length - 1 && !current ? "\uE7C1" : icons[index],
                Foreground = foreground
            };
            var label = new TextBlock
            {
                Text = steps[index],
                Foreground = current ? GetBrush("ShrutiTextPrimaryBrush") : foreground,
                FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
            };
            row.Children.Add(glyph);
            row.Children.Add(label);
            var item = new Border
            {
                Child = row,
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(8),
                Background = current ? GetBrush("ShrutiAccentSoftBrush") : null
            };
            AutomationProperties.SetName(item, $"{steps[index]}, {(current ? "current step" : completed ? "completed" : "upcoming")}");
            SetupSteps.Children.Add(item);
        }

        Control[] actions = [SetupWelcomeAction, OnboardingMicrophoneButton, SetupSpeechModels, SetupCleanupOptions, SetupShortcutAction, SetupFinishAction];
        actions[_onboardingStep].Focus(FocusState.Programmatic);
    }

    private void UpdateSetupShortcut()
    {
        var triggers = _triggerService.Configuration;
        string? gesture = null;
        if (triggers.EnablePushToTalk && !string.IsNullOrWhiteSpace(triggers.PushToTalkKey))
        {
            gesture = triggers.PushToTalkKey;
            OnboardingHotkeyText.Text = "Click a text field in any app. Hold these keys while you speak, then release to finish.";
        }
        else if (triggers.EnableGlobalHotkey && !string.IsNullOrWhiteSpace(triggers.HotkeyGesture))
        {
            gesture = triggers.HotkeyGesture;
            OnboardingHotkeyText.Text = "Click a text field in any app. Press these keys to start, then press them again to finish.";
        }
        else
        {
            OnboardingHotkeyText.Text = _settings.ShowFloatingBar
                ? "Click a text field in any app. Use the microphone on the floating bar to start. Select the check mark to finish."
                : "Open Settings and choose a dictation shortcut to record while you write.";
        }
        OnboardingKeys.Visibility = gesture is null ? Visibility.Collapsed : Visibility.Visible;
        ShortcutCaptureDialog.SetKeycaps(OnboardingKeys, gesture ?? string.Empty, emphasize: true);
        FinishShortcutHint.Text = OnboardingHotkeyText.Text;
        FinishKeys.Visibility = OnboardingKeys.Visibility;
        ShortcutCaptureDialog.SetKeycaps(FinishKeys, gesture ?? string.Empty, emphasize: true);
    }

    private static TextBlock SetupOption(string name, string detail)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"   {detail}", FontSize = 13 });
        AutomationProperties.SetName(text, $"{name}, {detail}");
        return text;
    }

    private void PopulateSetupSpeechModels()
    {
        UpdateOnboardingChoiceButtons();
        SetupSpeechModels.Items.Clear();

        if (_onboardingShowAllModels)
        {
            OnboardingRecommendationsHeading.Text = "All local speech models";
            OnboardingToggleAllModelsButton.Content = "Show recommended";
            foreach (ModelCatalogEntry model in _modelCatalog.Models.Where(model => !model.IsRemoteApi).OrderBy(model => model.SizeBytes))
            {
                var item = new ListViewItem { Tag = model };
                SetupSpeechModels.Items.Add(item);
                if (model.Id == _settings.SelectedModelId) SetupSpeechModels.SelectedItem = item;
            }
        }
        else
        {
            OnboardingRecommendationsHeading.Text = "Recommended for you";
            OnboardingToggleAllModelsButton.Content = "Show all models";
            IReadOnlySet<ComputeBackend> available = GetCatalogAvailableBackends();
            IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
                _modelCatalog,
                _onboardingEnglishProfile,
                _onboardingNativeRegion,
                hasGpu: available.Contains(ComputeBackend.Gpu),
                hasNpu: available.Contains(ComputeBackend.Npu),
                nonNativeRegion: _onboardingNonNativeRegion);

            ListViewItem? topPickItem = null;
            ListViewItem? installedActiveItem = null;
            foreach (OnboardingModelOption option in options)
            {
                var item = new ListViewItem { Tag = option };
                SetupSpeechModels.Items.Add(item);
                if (option.IsTopPick) topPickItem = item;
                if (option.Model.Id == _settings.SelectedModelId && FindInstalledModel(option.Model.Id) is not null)
                {
                    installedActiveItem = item;
                }
            }

            SetupSpeechModels.SelectedItem = installedActiveItem ?? topPickItem;
        }

        if (SetupSpeechModels.SelectedItem is null && SetupSpeechModels.Items.Count > 0)
        {
            SetupSpeechModels.SelectedIndex = 0;
        }
    }

    private void SetOnboardingChoiceButtonsEnabled(bool enabled)
    {
        OnboardingNativeYesButton.IsEnabled = enabled;
        OnboardingNativeNoButton.IsEnabled = enabled;
        OnboardingRegionUsButton.IsEnabled = enabled;
        OnboardingRegionUkButton.IsEnabled = enabled;
        OnboardingRegionEuropeButton.IsEnabled = enabled;
        OnboardingAccentSouthAsianButton.IsEnabled = enabled;
        OnboardingAccentEastAsianButton.IsEnabled = enabled;
        OnboardingAccentEuropeanButton.IsEnabled = enabled;
        OnboardingAccentLatinButton.IsEnabled = enabled;
        OnboardingAccentGlobalButton.IsEnabled = enabled;
    }

    private void UpdateOnboardingChoiceButtons()
    {
        void StyleChoice(Button button, bool active)
        {
            button.Background = active ? GetBrush("ShrutiAccentBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = active ? GetBrush("ShrutiAccentForegroundBrush") : GetBrush("ShrutiTextPrimaryBrush");
        }

        StyleChoice(OnboardingNativeYesButton, _onboardingEnglishProfile == OnboardingEnglishProfile.Native);
        StyleChoice(OnboardingNativeNoButton, _onboardingEnglishProfile == OnboardingEnglishProfile.NonNative);
        bool isNative = _onboardingEnglishProfile == OnboardingEnglishProfile.Native;
        OnboardingRegionSection.Visibility = isNative ? Visibility.Visible : Visibility.Collapsed;
        OnboardingNonNativeRegionSection.Visibility = isNative ? Visibility.Collapsed : Visibility.Visible;
        StyleChoice(OnboardingRegionUsButton, _onboardingNativeRegion == OnboardingNativeRegion.UsCanada);
        StyleChoice(OnboardingRegionUkButton, _onboardingNativeRegion == OnboardingNativeRegion.UkCommonwealth);
        StyleChoice(OnboardingRegionEuropeButton, _onboardingNativeRegion == OnboardingNativeRegion.EuropeOther);
        StyleChoice(OnboardingAccentSouthAsianButton, _onboardingNonNativeRegion == OnboardingNonNativeRegion.SouthAsian);
        StyleChoice(OnboardingAccentEastAsianButton, _onboardingNonNativeRegion == OnboardingNonNativeRegion.EastAsian);
        StyleChoice(OnboardingAccentEuropeanButton, _onboardingNonNativeRegion == OnboardingNonNativeRegion.European);
        StyleChoice(OnboardingAccentLatinButton, _onboardingNonNativeRegion == OnboardingNonNativeRegion.LatinAmerican);
        StyleChoice(OnboardingAccentGlobalButton, _onboardingNonNativeRegion == OnboardingNonNativeRegion.GlobalOther);
    }

    private StackPanel SetupRecommendedOption(string title, bool isTopPick, string detail, string modelMeta, bool installed)
    {
        var panel = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap };
        heading.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = title,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        if (isTopPick)
        {
            heading.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = "  ·  Recommended",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = GetBrush("ShrutiAccentBrush")
            });
        }

        if (installed)
        {
            heading.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = "  ·  Installed",
                FontSize = 12,
                Foreground = GetBrush("ShrutiTextSecondaryBrush")
            });
        }

        var subtitle = new TextBlock
        {
            Text = detail,
            FontSize = 12.5,
            Foreground = GetBrush("ShrutiTextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        var technicalDetail = new TextBlock
        {
            Text = modelMeta,
            FontSize = 12,
            Foreground = GetBrush("ShrutiTextTertiaryBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(heading);
        panel.Children.Add(subtitle);
        panel.Children.Add(technicalDetail);
        string accessible = $"{title}{(isTopPick ? ", Recommended" : "")}{(installed ? ", Installed" : "")}. {detail}. {modelMeta}";
        AutomationProperties.SetName(panel, accessible);
        return panel;
    }

    private static ModelCatalogEntry? UnwrapOnboardingModel(object? tag) => tag switch
    {
        OnboardingModelOption option => option.Model,
        ModelCatalogEntry entry => entry,
        _ => null
    };

    private void PopulateSetupCleanupOptions()
    {
        SetupCleanupOptions.Items.Clear();
        var off = new ListViewItem { Content = SetupOption("Off", "Keep the original transcript"), Tag = TranscriptCleanupMode.Off };
        var basic = new ListViewItem { Content = SetupOption("Built-in formatting", "No download"), Tag = TranscriptCleanupMode.Light };
        SetupCleanupOptions.Items.Add(off);
        SetupCleanupOptions.Items.Add(basic);
        var quality = QualityControl.Settings;
        ListViewItem selected = quality.CleanupMode == TranscriptCleanupMode.Off ? off : basic;
        foreach (var model in LocalCleanupModel.All)
        {
            var item = new ListViewItem
            {
                Margin = SetupCleanupOptions.Items.Count == 2 ? new Thickness(0, 12, 0, 0) : new Thickness(0),
                Content = SetupOption(model.Name, model.Details + (QualityControl.IsInstalled(model) ? " · Installed" : "")),
                Tag = model
            };
            SetupCleanupOptions.Items.Add(item);
            if (quality.CleanupMode == TranscriptCleanupMode.Light && quality.EnableLocalModel &&
                model == LocalCleanupModel.FromPath(quality.LocalModelPath)) selected = item;
        }
        SetupCleanupOptions.SelectedItem = selected;
    }

    private void UpdateOnboardingModelState()
    {
        UpdateOnboardingChoiceButtons();
        foreach (ListViewItem item in SetupSpeechModels.Items)
        {
            if (item.Tag is OnboardingModelOption option)
            {
                bool installed = FindInstalledModel(option.Model.Id) is not null;
                string modelMeta = $"{option.Model.DisplayName} · {FormatBytes(option.Model.SizeBytes)}";
                item.Content = SetupRecommendedOption(option.FriendlyTitle, option.IsTopPick, option.FriendlySubtitle, modelMeta, installed);
            }
            else if (item.Tag is ModelCatalogEntry model)
            {
                bool installed = FindInstalledModel(model.Id) is not null;
                string language = model.LanguageHint == "en" ? "English" : model.LanguageHint.ToUpperInvariant();
                item.Content = SetupOption(model.DisplayName, $"{FormatBytes(model.SizeBytes)} · {language}{(installed ? " · Installed" : "")}");
            }
        }
        OnboardingModelActionButton.IsEnabled = !_isOnboardingModelOperation && SetupSpeechModels.SelectedItem is not null;
        if (SetupSpeechModels.SelectedItem is ListViewItem selectedItem &&
            UnwrapOnboardingModel(selectedItem.Tag) is ModelCatalogEntry selected)
        {
            OnboardingModelActionButton.Content = FindInstalledModel(selected.Id) is null ? "Download and use" : "Continue";
        }
        var active = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings);
        OnboardingDoneText.Text = $"{active.DisplayName} is ready. Read and copy your dictations in History.";
    }

    private async Task RefreshTranscriptionReadinessAsync()
    {
        try
        {
            await RefreshComputeAvailabilityAsync();
            await NormalizeActiveBackendPreferenceAsync();
            TranscriptionModelDescriptor model = _transcriptionOptionsProvider.CreateModelDescriptor();
            TranscriptionReadinessResult readiness = await _transcriptionOptionsProvider
                .EvaluateReadinessAsync(CancellationToken.None);
            string backend = readiness.SelectedBackend?.ToString() ?? _settings.BackendPreference.ToString();
            string device = readiness.DeviceName ?? "No compatible device";
            _resolvedBackend = readiness.CanProceed ? readiness.SelectedBackend : null;

            _sidebarModelName = model.DisplayName;
            ModelCatalogEntry selectedEntry = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings);
            bool installed = IsModelReadyForUse(selectedEntry);
            SetModelAvailability(installed);
            HistoryPage.SetModelInstalled(installed);
            ActiveBackendText.Text = readiness.CanProceed
                ? $"{readiness.Provider?.DisplayName ?? model.ProviderId} / {backend} / {device}"
                : $"{model.ProviderId} / {backend} / unavailable";
            BackendReadinessText.Text = FormatReadiness(readiness);
            UpdateActiveComputeBadge(readiness.SelectedBackend ?? _settings.BackendPreference);
            UpdateComputeButtons();
            UpdateSelectedModelStatus();
        }
        catch (Exception ex)
        {
            SetModelAvailability(null);
            ActiveBackendText.Text = "Unavailable";
            BackendReadinessText.Text = DiagnosticTextRedactor.Redact(ex.Message);
            _resolvedBackend = null;
            SelectedModelStatusText.Text = "Model status unavailable.";
            ProcessorResolutionText.Text = "Processor unavailable.";
            UpdateActiveComputeBadge(_settings.BackendPreference);
        }
    }

    private async Task RefreshComputeAvailabilityAsync()
    {
        var availability = new Dictionary<string, IReadOnlySet<ComputeBackend>>(StringComparer.Ordinal);
        var readyRemote = new HashSet<string>(StringComparer.Ordinal);
        foreach (ModelCatalogEntry model in _modelCatalog.Models)
        {
            availability[model.Id] = await _transcriptionOptionsProvider
                .GetAvailableBackendsAsync(model, CancellationToken.None);
            if (model.IsRemoteApi &&
                await _transcriptionOptionsProvider.CanRunModelAsync(model, ComputeBackend.Cloud, CancellationToken.None))
            {
                readyRemote.Add(model.Id);
            }
        }

        _availableBackendsByModel = availability;
        _readyRemoteModelIds = readyRemote;
        UpdateComputeButtons();
        RenderModelCatalog();
        if (OnboardingLayer.Visibility == Visibility.Visible && !_isOnboardingModelOperation)
        {
            PopulateSetupSpeechModels();
            UpdateOnboardingModelState();
        }
    }

    private async Task SaveCloudProviderPreferenceAsync(string providerId, CloudProviderPreference preference)
    {
        var updated = new CloudProviderPreferenceMap(_settings.CloudApiProviders)
        {
            [providerId] = preference
        };
        _settings = _settings with { CloudApiProviders = updated };
        _transcriptionOptionsProvider.ApplySettings(_settings);
        await _settingsRepository.SaveAsync(_settings, CancellationToken.None);
    }

    private async Task NormalizeActiveBackendPreferenceAsync()
    {
        ModelCatalogEntry activeModel = _transcriptionOptionsProvider.GetSelectedModelEntry(_settings);
        ComputeBackend normalizedBackend = ModelCatalogFiltering.NormalizeBackendPreference(
            activeModel,
            _settings.BackendPreference,
            GetAvailableBackends(activeModel));
        if (normalizedBackend == _settings.BackendPreference)
        {
            return;
        }

        _settings = _settings with { BackendPreference = normalizedBackend };
        _transcriptionOptionsProvider.ApplySettings(_settings);
        SelectBackendPreferenceWithoutPersist(normalizedBackend);
        await _settingsRepository.SaveAsync(_settings, CancellationToken.None);
    }

    private IReadOnlySet<ComputeBackend> GetAvailableBackends(ModelCatalogEntry model)
    {
        return _availableBackendsByModel.TryGetValue(model.Id, out IReadOnlySet<ComputeBackend>? backends)
            ? backends
            : new HashSet<ComputeBackend>();
    }

    private IReadOnlySet<ComputeBackend> GetCatalogAvailableBackends()
    {
        return _availableBackendsByModel.Values.SelectMany(backends => backends).ToHashSet();
    }

    private static string FormatReadiness(TranscriptionReadinessResult readiness)
    {
        return DiagnosticFailureText.ForReadiness(readiness);
    }

    private string FormatErrorText(DictationShellState state)
    {
        if (state.LastOutcome == DictationRunOutcome.Failed && _controller.LastResult is { } result)
        {
            return result.Transcript is not null && state.InsertionMode == DictationInsertionMode.CopyOnly
                ? "Couldn't copy the transcript to the clipboard."
                : DiagnosticFailureText.ForDictationResult(result);
        }

        return DiagnosticTextRedactor.Redact(state.ErrorText);
    }

    private void UpdateDiagnostics(DictationRunResult? result)
    {
        DiagnosticsExpander.Visibility = DiagnosticsFields.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
        if (result is null)
        {
            DiagnosticsOutcomeText.Text = "No dictation this session. After you dictate, check here for the result and target app.";
            DiagnosticsFields.ItemsSource = null;
            return;
        }

        RedactedDiagnosticsSnapshot snapshot = RedactedDiagnosticsSnapshot.FromResult(result);
        DiagnosticsOutcomeText.Text = result.Outcome switch
        {
            DictationRunOutcome.Inserted when result.Inserted => "Text inserted into the target.",
            DictationRunOutcome.Inserted => "Shruti could not confirm insertion. Check the target field.",
            DictationRunOutcome.PreviewRequired when result.InsertionResult?.Submitted == true =>
                "Shruti sent the text. Check the target field before trying again.",
            DictationRunOutcome.PreviewRequired => "Review your text in History before inserting it.",
            DictationRunOutcome.CopyOnly when !string.IsNullOrWhiteSpace(result.Transcript?.Text) =>
                "Transcript copied. Paste it where you want to write.",
            DictationRunOutcome.CopyOnly => "Copy-only mode finished with no text to copy.",
            DictationRunOutcome.Cancelled => "Dictation cancelled.",
            DictationRunOutcome.NoSpeech => "Shruti did not detect speech.",
            DictationRunOutcome.Failed => snapshot.FailureSummary,
            _ => "Dictation finished."
        };

        string targetProcess = string.IsNullOrWhiteSpace(snapshot.TargetProcessName)
            ? "not captured"
            : DiagnosticTextRedactor.Redact(snapshot.TargetProcessName);

        var lines = new List<KeyValuePair<string, string>>
        {
            new("Session state", result.StatusHistory.Count > 0 ? FormatState(snapshot.SessionState) : "not captured"),
            new("Target process", targetProcess),
            new("Target window title", snapshot.TargetWindowTitleRedacted ? "hidden for privacy" : "not captured"),
            new("Transcript characters", snapshot.TranscriptCharacterCount.ToString("N0")),
            new("Transcript text", snapshot.TranscriptTextRedacted ? "hidden for privacy" : "not captured")
        };

        AddOptionalLine(lines, "Focus target HWND", snapshot.FocusTargetWindowHandle);
        AddOptionalLine(lines, "Focus foreground before", snapshot.FocusForegroundWindowBefore);
        AddOptionalLine(lines, "Focus foreground after", snapshot.FocusForegroundWindowAfter);
        AddOptionalLine(lines, "Focus requested foreground", snapshot.FocusRequestedForeground?.ToString());
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "targetWindowHandle", "Target HWND");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "targetThreadId", "Target thread");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "targetProfile", "Insertion profile");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "foregroundWindowBefore", "Foreground before");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "foregroundWindowAfter", "Foreground after");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "focusedElementAutomationId", "Focused element");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "focusedElementIsEditable", "Focused editable");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "pasteShortcut", "Paste shortcut");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "unicodeInputMode", "Unicode mode");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "sendInputOutcome", "SendInput outcome");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "sendInputSentCount", "SendInput sent");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "sendInputRequestedCount", "SendInput requested");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "sendInputLastError", "SendInput last error");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "clipboardSequenceBefore", "Clipboard sequence before");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "clipboardWriteOutcome", "Clipboard write");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "clipboardRestoreOutcome", "Clipboard restore");
        AddDiagnosticLine(lines, snapshot.InsertionDiagnostics, "recoveryClipboardTextAvailable", "Recovery clipboard");
        if (result.Outcome == DictationRunOutcome.PreviewRequired)
        {
            AddOptionalLine(lines, "Preview reason", snapshot.FailureSummary);
        }

        DiagnosticsFields.ItemsSource = lines;
    }

    private static void AddOptionalLine(
        List<KeyValuePair<string, string>> lines,
        string label,
        string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add(new(label, DiagnosticTextRedactor.Redact(value)));
        }
    }

    private static void AddDiagnosticLine(
        List<KeyValuePair<string, string>> lines,
        IReadOnlyDictionary<string, string?> diagnostics,
        string key,
        string label)
    {
        if (diagnostics.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
        {
            lines.Add(new(label, DiagnosticTextRedactor.Redact(value)));
        }
    }

    private async void TrayIconService_CommandInvoked(WindowsTrayCommand command)
    {
        switch (command)
        {
            case WindowsTrayCommand.ShowWindow:
                ShowMainWindow();
                break;

            case WindowsTrayCommand.Toggle:
                if (!_isEditingShortcut)
                {
                    await RaiseTriggerAsync(DictationTriggerKind.TrayMenu, "tray-left-click");
                }

                break;

            case WindowsTrayCommand.Start:
                if (_triggerService.Configuration.EnableTrayMenu && !_controller.State.IsRunning)
                {
                    await RaiseTriggerAsync(DictationTriggerKind.TrayMenu, "tray-menu");
                }

                break;

            case WindowsTrayCommand.Stop:
                if (_triggerService.Configuration.EnableTrayMenu && _controller.State.IsRunning)
                {
                    await RaiseTriggerAsync(DictationTriggerKind.TrayMenu, "tray-menu");
                }

                break;

            case WindowsTrayCommand.Cancel:
                if (_triggerService.Configuration.EnableTrayMenu)
                {
                    await _controller.CancelAsync();
                }

                break;

            case WindowsTrayCommand.ShowSettings:
                ShowSettings();
                break;

            case WindowsTrayCommand.Quit:
                await _controller.CancelAsync();
                QuitApplication();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    private async void FloatingBar_SettingsRequested(object? sender, EventArgs e)
    {
        ShowSettings();
        if (!_controller.State.MicrophoneUnavailable) return;

        SettingsSections.SelectedItem = DictationTab;
        await LoadAudioDevicesAsync();
        // Showing the window queues XAML's initial focus. Set the recovery target after it finishes.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!AppWindow.IsVisible || _currentPage != "Settings" || SettingsSections.SelectedItem != DictationTab) return;
            if (_audioDevicesLoaded)
            {
                MicrophoneRecoveryText.Text = "Check your microphone";
                MicrophoneRecoveryHelp.Text = "Choose another input or check microphone access in Windows.";
            }
            MicrophoneRecoveryPanel.Visibility = Visibility.Visible;
            Control target = AudioDeviceComboBox.IsEnabled ? AudioDeviceComboBox : MicrophonePrivacyLink;
            SettingsPanel.UpdateLayout();
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
            target.Focus(FocusState.Keyboard);
        });
    }

    private void ShowSettings()
    {
        ShowMainWindow();
        ShowPage("Settings");
    }

    private void ShowMainWindow()
    {
        _windowVisibility.ShowAndActivate(_windowHandle);
    }

    private void ShowPage(string page)
    {
        bool isModels = string.Equals(page, "Models", StringComparison.OrdinalIgnoreCase);
        bool isSettings = string.Equals(page, "Settings", StringComparison.OrdinalIgnoreCase);
        bool isLibrary = page is "History" or "Insights" or "Dictionary" or "Snippets";
        if (!isModels && !isSettings && !isLibrary)
        {
            page = "History";
        }

        _currentPage = page;

        foreach (var item in new (string Name, LibraryPage Page, Button Button)[] {
            ("History", HistoryPage, HistoryNavButton), ("Insights", InsightsPage, InsightsNavButton),
            ("Dictionary", DictionaryEditor, DictionaryNavButton), ("Snippets", SnippetsPage, SnippetsNavButton) })
        {
            bool selected = item.Name == page;
            item.Page.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            SetNavigationButtonState(item.Button, selected);
            if (selected) _ = item.Page.RefreshAsync();
        }
        HistoryContainer.Visibility = page == "History" ? Visibility.Visible : Visibility.Collapsed;
        ModelsPage.Visibility = isModels ? Visibility.Visible : Visibility.Collapsed;
        SettingsHost.Visibility = isSettings ? Visibility.Visible : Visibility.Collapsed;

        SetNavigationButtonState(ModelsNavButton, isModels);
        SetNavigationButtonState(SettingsNavButton, isSettings);

        if (isModels && _settingsLoaded)
        {
            _ = RefreshInstalledModelsAsync();
        }
    }

    private void SetNavigationButtonState(Button button, bool isSelected)
    {
        SolidColorBrush foreground = GetBrush(isSelected ? "ShrutiAccentBrush" : "ShrutiTextSecondaryBrush");
        SolidColorBrush background = isSelected
            ? GetBrush("ShrutiAccentSoftBrush")
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        button.FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        button.Opacity = 1;
        button.Background = background;
        button.Foreground = foreground;
        if (button.Content is StackPanel content && content.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
            label.Foreground = isSelected ? GetBrush("ShrutiAccentStrongBrush") : GetBrush("ShrutiTextPrimaryBrush");

        // The stock Button template supplies its own pointer-over and pressed colors.
        // Override those resources per navigation state so hovering the selected item
        // cannot replace its accent treatment with the default button foreground.
        button.Resources["ButtonForegroundPointerOver"] = foreground;
        button.Resources["ButtonForegroundPressed"] = foreground;
        button.Resources["ButtonBackgroundPointerOver"] = isSelected
            ? background
            : GetBrush("ShrutiHoverBrush");
        button.Resources["ButtonBackgroundPressed"] = isSelected
            ? background
            : GetBrush("ShrutiPressedBrush");
    }

    private void QuitApplication()
    {
        _allowClose = true;
        DisposeNativeTriggers();
        Close();
        Application.Current.Exit();
    }

    private void DisposeNativeTriggers()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _dailyAnalyticsScheduler?.Dispose();
        _observation?.Cancel();
        _floatingBars.Dispose();
        _controller.AudioLevelChanged -= Controller_AudioLevelChanged;
        _triggerDispatchCancellation.Cancel();
        _targetFocusService.Dispose();
        _trayIconService.CommandInvoked -= TrayIconService_CommandInvoked;
        _trayIconService.Dispose();
        _windowMessageHost.MessageReceived -= WindowMessageHost_MessageReceived;
        _windowMessageHost.Dispose();
        _triggerService.Dispose();
        _triggerDispatchCancellation.Dispose();
    }

    private void UpdateDailyAnalyticsDescription()
    {
        DailyAnalyticsDescription.Text = _dailyAnalyticsScheduler is { IsConfigured: true }
            ? "Send one anonymous ping per day (version, channel, Windows release, model, and processor) to measure daily, weekly, and monthly active usage. No personal data or persistent IDs."
            : "Disabled in this build (no analytics token configured). Official releases send one anonymous daily ping with no personal data or persistent IDs.";
    }

    private AnalyticsPingMetadata CollectDailyAnalyticsMetadata()
    {
        ShrutiSettings settings = _settings;
        string? modelId = _transcriptionOptionsProvider.FindModel(settings.SelectedModelId)?.Id;
        ComputeBackend backendValue = _resolvedBackend ?? settings.BackendPreference;
        return new AnalyticsPingMetadata(
            AppVersion: WindowsAnalyticsEnvironment.DetectAppVersion(typeof(AppComposition).Assembly),
            Channel: WindowsAnalyticsEnvironment.DetectChannel(),
            Os: WindowsAnalyticsEnvironment.DetectOs(),
            ModelId: modelId,
            Backend: backendValue.ToString().ToLowerInvariant());
    }

    private static string FormatState(DictationSessionState state)
    {
        return state switch
        {
            DictationSessionState.Idle => "Idle",
            DictationSessionState.PreparingTarget => "Preparing target",
            DictationSessionState.RequestingMicrophone => "Requesting microphone",
            DictationSessionState.Recording => "Recording",
            DictationSessionState.Paused => "Paused",
            DictationSessionState.TranscribingFinalAudio => "Transcribing",
            DictationSessionState.RefiningTranscript => "Refining transcript",
            DictationSessionState.InsertingText => "Inserting text",
            DictationSessionState.Complete => "Complete",
            DictationSessionState.Cancelled => "Cancelled",
            DictationSessionState.Failed => "Failed",
            _ => state.ToString()
        };
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
