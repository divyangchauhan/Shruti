using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shruti.Storage;
using Shruti.Core;
using Shruti.Core.Dictation;
using Shruti.Workflow.Dictation;
using Microsoft.UI.Xaml.Automation.Peers;
using Shruti.Core.Triggers;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Text;

namespace Shruti.App.WinUI;

public sealed partial class HistoryControl : LibraryPage
{
    private readonly TranscriptHistoryRepository _repository = new(AppDataPaths.CreateDefault());
    private readonly StackPanel _entries = new() { Spacing = 8 };
    private readonly TextBox _search = new() { PlaceholderText = "Search transcripts", MaxLength = 256 };
    private readonly Grid _searchBox;
    private readonly FontIcon _emptyIcon;
    private readonly TextBlock _summary = Text("", 14);
    private readonly TextBlock _introHeading = Text("Record your first dictation", 19);
    private readonly TextBlock _shortcut = Text("", 14);
    private readonly Border _emptyState;
    private readonly StackPanel _modelPrompt;
    public event EventHandler? ModelsRequested;
    public event EventHandler? DictationRequested;
    public Func<Task>? StartTrainingSample { get; set; }
    private readonly MenuFlyoutItem _trainingSample = new() { Text = "Record a training sample", IsEnabled = false };
    private readonly Button _record = new();
    private readonly TextBlock _recordingNotice = Text("", 14);
    private readonly DropDownButton _options;
    private readonly MenuFlyoutItem _clear = new() { Text = "Clear history", IsEnabled = false };
    private readonly Button _more;
    private int _generation;
    private int _limit = 100;

    public HistoryControl() : base("History", "Saved dictations on this PC")
    {
        Body.Spacing = 12;
        _summary.Visibility = Visibility.Collapsed;
        _recordingNotice.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_recordingNotice, AutomationLiveSetting.Polite);
        Body.Children.Add(_recordingNotice);
        _record.Style = (Style)Application.Current.Resources["LibraryPrimaryButton"];
        _record.Click += (_, _) => DictationRequested?.Invoke(this, EventArgs.Empty);
        Actions.Children.Add(_record);
        var menu = PopupAppearance.CreateMenuFlyout();
        menu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight;
        if (TrainingEndpoint is not null)
        {
            menu.Items.Add(_trainingSample);
            _trainingSample.Click += async (_, _) => await RunAsync(ConfirmTrainingRecordingAsync);
        }
        _clear.Click += async (_, _) => await RunAsync(async () =>
        {
            if (await ConfirmAsync("Clear transcription history?", "This deletes all saved transcripts and their usage statistics from this PC. Dictionary entries and snippets stay saved."))
            {
                await _repository.DeleteAsync(null);
                await RefreshAsync();
            }
        });
        menu.Items.Add(_clear);
        _options = new DropDownButton { Content = "History options", Flyout = menu, Height = 34 };
        AutomationProperties.SetName(_options, "History options");
        Actions.Children.Add(_options);
        AutomationProperties.SetName(_search, "Search transcripts");
        _searchBox = WithSearchIcon(_search);
        Body.Children.Add(_searchBox);
        var intro = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _introHeading.FontWeight = FontWeights.SemiBold;
        intro.Children.Add(_introHeading);
        intro.Children.Add(_shortcut);
        var modelPrompt = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        var modelPromptText = Secondary("Your saved transcripts will appear here after you install a model and dictate.", 14);
        modelPromptText.MaxWidth = 560;
        modelPromptText.HorizontalAlignment = HorizontalAlignment.Left;
        modelPrompt.Children.Add(modelPromptText);
        var openModels = new Button { Content = "Open Models", Style = (Style)Application.Current.Resources["LibraryPrimaryButton"] };
        openModels.Click += (_, _) => ModelsRequested?.Invoke(this, EventArgs.Empty);
        modelPrompt.Children.Add(openModels);
        intro.Children.Add(modelPrompt);
        _modelPrompt = modelPrompt;
        _emptyIcon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE720", FontSize = 23, Style = (Style)Application.Current.Resources["LibraryAccentIcon"] };
        var icon = new Border
        {
            Width = 48,
            Height = 48,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Style = (Style)Application.Current.Resources["LibraryAccentTile"],
            Child = _emptyIcon
        };
        var guide = new Grid { ColumnSpacing = 14 };
        guide.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        guide.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        guide.Children.Add(icon);
        Grid.SetColumn(intro, 1);
        guide.Children.Add(intro);
        _emptyState = Card(guide);
        _emptyState.Visibility = Visibility.Collapsed;
        Body.Children.Add(_emptyState);
        Body.Children.Add(_entries);
        _more = Action("Show more", async () => { _limit += 100; await RefreshAsync(); });
        Body.Children.Add(_more);
        _search.TextChanged += async (_, _) => { _limit = 100; await RefreshAsync(); };
        ActualThemeChanged += (_, _) => _ = RefreshAsync();
    }

    private FrameworkElement? _reviewPanel;
    public FrameworkElement? ReviewPanel
    {
        get => _reviewPanel;
        set
        {
            if (_reviewPanel is not null) Body.Children.Remove(_reviewPanel);
            _reviewPanel = value;
            if (value is not null) Body.Children.Insert(Body.Children.IndexOf(_searchBox), value);
        }
    }

    internal void UpdateRecordingAction(DictationShellState state, bool recordingSaveFailed)
    {
        bool recording = state.SessionState is DictationSessionState.Recording or DictationSessionState.Paused;
        string label = recording ? "Stop dictation" : state.IsRunning ? "Working…" : "Start dictation";
        _record.Content = label;
        _record.IsEnabled = recording ? state.CanStop : state.CanStart && !state.CanInsertPreview;
        _trainingSample.IsEnabled = state.CanStart && !state.IsRunning && !state.CanInsertPreview;
        ToolTipService.SetToolTip(_record, state.IsRunning ? state.StatusText : "Record here and copy the finished text to the clipboard.");
        _recordingNotice.Text = recordingSaveFailed ? "Shruti couldn't save the audio file." :
            state.LastOutcome == DictationRunOutcome.NoSpeech ? state.UserMessage : "";
        _recordingNotice.Visibility = _recordingNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetModelInstalled(bool installed)
    {
        _trainingSample.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        UpdateHistoryOptions();
        _record.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        _introHeading.Text = installed ? "Record your first dictation" : "Download a speech model to start";
        _emptyIcon.Glyph = installed ? "\uE720" : "\uE896";
        _shortcut.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        _modelPrompt.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateHistoryOptions()
    {
        bool canTrain = TrainingEndpoint is not null && _trainingSample.Visibility == Visibility.Visible;
        _options.Visibility = _clear.IsEnabled || canTrain ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetShortcut(TriggerConfiguration triggers)
    {
        if (triggers.EnablePushToTalk && !string.IsNullOrWhiteSpace(triggers.PushToTalkKey))
            _shortcut.Text = $"Place your cursor in a text field. Hold {ReadableGesture(triggers.PushToTalkKey)} to speak, then release to finish.";
        else if (triggers.EnableGlobalHotkey && !string.IsNullOrWhiteSpace(triggers.HotkeyGesture))
            _shortcut.Text = $"Place your cursor in a text field. Press {ReadableGesture(triggers.HotkeyGesture)} to start and again to finish.";
        else
            _shortcut.Text = "Choose a dictation shortcut in Settings to record while you write.";
    }

    private static string ReadableGesture(string gesture) => gesture.Replace("RightControl", "Right Ctrl", StringComparison.Ordinal).Replace("+", " + ", StringComparison.Ordinal);

    private static Button IconButton(Symbol symbol, string name)
    {
        var button = new Button
        {
            Content = new SymbolIcon(symbol),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Width = 36,
            Height = 32,
            Padding = new Thickness(0)
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        int generation = ++_generation;
        var rows = new List<TranscriptHistoryEntry>();
        for (int offset = 0; offset < _limit; offset += 100)
            rows.AddRange(await _repository.ListAsync(_search.Text, 100, offset));
        var stats = await _repository.GetInsightsAsync();
        if (generation != _generation) return;
        string total = $"{stats.Dictations:N0} {(stats.Dictations == 1 ? "dictation" : "dictations")}";
        bool hasHistory = stats.Dictations > 0;
        if (PageSubtitle is not null)
        {
            PageSubtitle.Text = !hasHistory
                ? "Saved dictations on this PC"
                : string.IsNullOrWhiteSpace(_search.Text)
                    ? $"{total} · {stats.Words:N0} {(stats.Words == 1 ? "word" : "words")} saved on this PC"
                    : $"{rows.Count:N0} {(rows.Count == 1 ? "match" : "matches")} in {total}";
        }
        _searchBox.Visibility = hasHistory || _search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _clear.IsEnabled = hasHistory;
        UpdateHistoryOptions();
        _entries.Children.Clear();
        bool firstDayGroup = true;
        foreach (var day in rows.GroupBy(r => r.CreatedAtUtc.LocalDateTime.Date))
        {
            var relativeDay = day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("dddd");
            var heading = Text($"{relativeDay}, {day.Key:M}", 14.5);
            if (day.Key.Year != DateTime.Today.Year) heading.Text = day.Key.ToString("D");
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, firstDayGroup ? 2 : 10, 0, 0);
            firstDayGroup = false;
            _entries.Children.Add(heading);
            var group = new StackPanel { Spacing = 0 };
            var card = Card(group);
            card.Padding = new Thickness(0);
            _entries.Children.Add(card);
            foreach (var entry in day)
            {
                var content = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var timestamp = entry.CreatedAtUtc.LocalDateTime.ToString("t");
                string appName = FormatAppName(entry.ProcessName);
                bool hasOriginalDiff = !string.Equals(entry.RawText, entry.Text, StringComparison.Ordinal);
                string entryContext = string.IsNullOrWhiteSpace(appName) ? timestamp : $"{appName} at {timestamp}";
                string metaText = string.IsNullOrWhiteSpace(appName) ? timestamp : $"{timestamp} · {appName}";
                if (hasOriginalDiff) metaText += " · Cleaned";
                var time = Secondary(metaText, 13);
                time.FontWeight = FontWeights.Medium;
                time.VerticalAlignment = VerticalAlignment.Center;
                var preview = Text(entry.Text, 15);
                preview.MaxWidth = 580;
                preview.HorizontalAlignment = HorizontalAlignment.Left;
                preview.MaxLines = 3;
                preview.TextTrimming = TextTrimming.WordEllipsis;
                content.Children.Add(preview);
                var readFull = new HyperlinkButton
                {
                    Content = "Read full",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(0, 1, 0, 1),
                    MinHeight = 0,
                    FontSize = 13,
                    Visibility = Visibility.Collapsed
                };
                AutomationProperties.SetName(readFull, $"Read full transcript from {entryContext}");
                readFull.Click += async (_, _) => await RunAsync(() => OpenAsync(entry, readFull, expandOriginal: false));

                var linkSep = Secondary("·", 13);
                linkSep.VerticalAlignment = VerticalAlignment.Center;
                linkSep.Visibility = Visibility.Collapsed;
                AutomationProperties.SetAccessibilityView(linkSep, AccessibilityView.Raw);

                var compareLink = new HyperlinkButton
                {
                    Content = "Compare original",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(0, 1, 0, 1),
                    MinHeight = 0,
                    FontSize = 13,
                    Visibility = hasOriginalDiff ? Visibility.Visible : Visibility.Collapsed
                };
                AutomationProperties.SetName(compareLink, $"Compare original transcript from {entryContext}");
                ToolTipService.SetToolTip(compareLink, "Open transcript with original recognition expanded");
                compareLink.Click += async (_, _) => await RunAsync(() => OpenAsync(entry, compareLink, expandOriginal: true));

                var linksRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Visibility = hasOriginalDiff ? Visibility.Visible : Visibility.Collapsed,
                    Children = { readFull, linkSep, compareLink }
                };
                preview.IsTextTrimmedChanged += (_, _) =>
                {
                    bool trimmed = preview.IsTextTrimmed;
                    readFull.Visibility = trimmed ? Visibility.Visible : Visibility.Collapsed;
                    linkSep.Visibility = trimmed && hasOriginalDiff ? Visibility.Visible : Visibility.Collapsed;
                    linksRow.Visibility = trimmed || hasOriginalDiff ? Visibility.Visible : Visibility.Collapsed;
                };

                var more = IconButton(Symbol.More, $"Transcript options for {entryContext}");
                var menu = PopupAppearance.CreateMenuFlyout();
                menu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight;
                var open = new MenuFlyoutItem { Text = "Read transcript", Icon = new SymbolIcon(Symbol.Document) };
                open.Click += async (_, _) => await RunAsync(() => OpenAsync(entry, more, expandOriginal: false)); menu.Items.Add(open);
                if (hasOriginalDiff)
                {
                    var compareItem = new MenuFlyoutItem { Text = "Compare original", Icon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE8AB" } };
                    compareItem.Click += async (_, _) => await RunAsync(() => OpenAsync(entry, more, expandOriginal: true));
                    menu.Items.Add(compareItem);
                }
                var recording = new MenuFlyoutItem { Text = entry.RecordingFileName is null ? "Link saved recording" : "Saved recording" };
                recording.Click += async (_, _) => await RunAsync(() => ReviewRecordingAsync(entry));
                menu.Items.Add(recording);
                if (TrainingEndpoint is not null && entry.RecordingFileName is not null)
                {
                    var contribute = new MenuFlyoutItem { Text = "Contribute to speech training" };
                    contribute.Click += async (_, _) => await RunAsync(() => ReviewContributionAsync(entry, TrainingEndpoint));
                    menu.Items.Add(contribute);
                }
                var delete = new MenuFlyoutItem { Text = "Delete", Icon = new SymbolIcon(Symbol.Delete) };
                delete.Click += async (_, _) => await RunAsync(async () =>
                {
                    if (await ConfirmAsync("Delete this transcript?", "This also removes it from Insights."))
                    { await _repository.DeleteAsync(entry.Id); await RefreshAsync(); }
                }); menu.Items.Add(delete);
                var copyLabel = new TextBlock { Text = "Copy", FontSize = 13 };
                AutomationProperties.SetLiveSetting(copyLabel, AutomationLiveSetting.Polite);
                var copyIcon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = "\uE8C8", FontSize = 13 };
                int copyGeneration = 0;
                var copy = new Button
                {
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        Children = { copyIcon, copyLabel }
                    },
                    Background = ActualTheme == ElementTheme.Light
                        ? ResolveThemeBrush("ShrutiPageBrush")
                        : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderBrush = ResolveThemeBrush("ShrutiBorderSubtleBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Height = 30,
                    MinWidth = 74
                };
                AutomationProperties.SetName(copy, $"Copy transcript from {entryContext}");
                copy.Click += async (_, _) => await RunAsync(async () =>
                {
                    Copy(entry.Text);
                    int generation = ++copyGeneration;
                    copyIcon.Glyph = "\uE73E";
                    copyLabel.Text = "Copied";
                    await Task.Delay(1800);
                    if (generation == copyGeneration)
                    {
                        copyIcon.Glyph = "\uE8C8";
                        copyLabel.Text = "Copy";
                    }
                });
                more.Flyout = menu;
                content.Children.Insert(0, Row(time, copy, more));
                content.Children.Add(linksRow);
                var item = Card(content);
                item.CornerRadius = new CornerRadius(0);
                item.Padding = new Thickness(18, 9, 18, 9);
                item.Background = null;
                item.BorderThickness = new Thickness(0, group.Children.Count == 0 ? 0 : 1, 0, 0);
                group.Children.Add(item);
            }
        }
        _emptyState.Visibility = !hasHistory && _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0 && _search.Text.Length > 0)
        {
            var clearSearch = new Button { Content = "Clear search", Height = 34, Padding = new Thickness(14, 0, 14, 0) };
            clearSearch.Click += (_, _) =>
            {
                _search.Text = string.Empty;
                _search.Focus(FocusState.Programmatic);
            };
            var emptyList = new StackPanel();
            AddListEmpty(emptyList, "\uE721", "No matching transcripts", "Try a shorter keyword or check your spelling.", clearSearch);
            var card = Card(emptyList);
            card.Padding = new Thickness(0);
            _entries.Children.Add(card);
        }
        _more.Visibility = rows.Count >= _limit ? Visibility.Visible : Visibility.Collapsed;
    });
    private async Task ReviewRecordingAsync(TranscriptHistoryEntry entry)
    {
        string? name = entry.RecordingFileName;
        bool linked = name is not null;
        bool manual = linked && name != $"Dictation-{entry.Id:N}.wav";
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new ScrollViewer { MaxHeight = 140, Content = Text(entry.RawText) });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Content = panel,
            Title = linked ? "Saved recording" : "Link a saved recording",
            CloseButtonText = "Close"
        };
        if (manual) dialog.SecondaryButtonText = "Unlink";
        ApplyDialogAccent(dialog);
        NAudio.Wave.WaveOutEvent? player = null;
        NAudio.Wave.WaveFileReader? audio = null;
        void StopPreview()
        {
            player?.Dispose();
            audio?.Dispose();
            player = null;
            audio = null;
        }
        var status = Secondary("");
        var play = new Button { Content = "Play recording", IsEnabled = _repository.ResolveRecording(entry.Id, name) is not null };
        if (linked)
            status.Text = play.IsEnabled ? name! : "This WAV is missing from your Recordings folder.";
        else
        {
            var recordings = await Task.Run(_repository.ListLegacyRecordings);
            var choices = new ComboBox
            {
                Header = "Earlier WAV files",
                ItemsSource = recordings,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "Choose a recording"
            };
            choices.SelectionChanged += (_, _) =>
            {
                StopPreview();
                name = choices.SelectedItem as string;
                play.IsEnabled = name is not null;
                dialog.IsPrimaryButtonEnabled = false;
                status.Text = "Listen and check that the words match the transcript.";
            };
            if (recordings.Count > 0)
            {
                panel.Children.Add(choices);
                dialog.PrimaryButtonText = "Link this recording";
                dialog.IsPrimaryButtonEnabled = false;
                status.Text = "Choose the WAV you saved for this dictation.";
            }
            else status.Text = "No earlier WAV files were found in your Recordings folder.";
        }
        panel.Children.Add(status);
        panel.Children.Add(play);
        play.Click += (_, _) =>
        {
            StopPreview();
            var path = _repository.ResolveRecording(entry.Id, name);
            if (path is null) { status.Text = "This WAV is missing."; dialog.IsPrimaryButtonEnabled = false; return; }
            try
            {
                audio = new NAudio.Wave.WaveFileReader(path);
                if (audio.Length == 0) throw new InvalidDataException();
                player = new NAudio.Wave.WaveOutEvent();
                player.Init(audio);
                player.Play();
                if (!linked) dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception)
            {
                StopPreview();
                status.Text = "Couldn't play this WAV. Check the file and your audio output.";
                dialog.IsPrimaryButtonEnabled = false;
            }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try { await _repository.SetLegacyRecordingAsync(entry.Id, name); }
            catch (Exception)
            {
                args.Cancel = true;
                status.Text = "Couldn't link this WAV. Check that it exists and isn't linked to another transcript.";
            }
            finally { deferral.Complete(); }
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Secondary && manual)
                await _repository.SetLegacyRecordingAsync(entry.Id, null);
        }
        finally { StopPreview(); }
        await RefreshAsync();
    }

    private static List<string> TokenizeForDiff(string text)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            bool ws = char.IsWhiteSpace(text[i]);
            while (i < text.Length && char.IsWhiteSpace(text[i]) == ws) i++;
            tokens.Add(text[start..i]);
        }
        return tokens;
    }

    private static (bool[] FinalChanged, bool[] RawChanged, int ChangeCount) ComputeTokenDiff(IReadOnlyList<string> rawTokens, IReadOnlyList<string> finalTokens)
    {
        int n = rawTokens.Count;
        int m = finalTokens.Count;
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(rawTokens[i], finalTokens[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }
        var rawChanged = new bool[n];
        var finalChanged = new bool[m];
        int ri = 0, fi = 0;
        int changes = 0;
        while (ri < n && fi < m)
        {
            if (string.Equals(rawTokens[ri], finalTokens[fi], StringComparison.Ordinal))
            {
                ri++;
                fi++;
            }
            else if (dp[ri + 1, fi] >= dp[ri, fi + 1])
            {
                if (!string.IsNullOrWhiteSpace(rawTokens[ri])) rawChanged[ri] = true;
                ri++;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(finalTokens[fi]))
                {
                    finalChanged[fi] = true;
                    changes++;
                }
                fi++;
            }
        }
        while (ri < n)
        {
            if (!string.IsNullOrWhiteSpace(rawTokens[ri])) rawChanged[ri] = true;
            ri++;
        }
        while (fi < m)
        {
            if (!string.IsNullOrWhiteSpace(finalTokens[fi]))
            {
                finalChanged[fi] = true;
                changes++;
            }
            fi++;
        }
        return (finalChanged, rawChanged, Math.Max(changes, rawChanged.Count(c => c)));
    }

    private static int CountChangeSpans(IReadOnlyList<string> tokens, bool[] changed)
    {
        int spans = 0;
        bool inSpan = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(tokens[i])) continue;
            if (changed[i])
            {
                if (!inSpan) { spans++; inSpan = true; }
            }
            else
            {
                inSpan = false;
            }
        }
        return spans;
    }

    private static List<string> ExtractChangedSpans(IReadOnlyList<string> tokens, bool[] changed)
    {
        var spans = new List<string>();
        var current = new List<string>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (changed[i])
            {
                current.Add(tokens[i]);
            }
            else if (string.IsNullOrWhiteSpace(tokens[i]) && current.Count > 0 && i + 1 < tokens.Count && changed[i + 1])
            {
                current.Add(tokens[i]);
            }
            else if (current.Count > 0)
            {
                spans.Add(string.Concat(current).Trim());
                current.Clear();
            }
        }
        if (current.Count > 0) spans.Add(string.Concat(current).Trim());
        return spans;
    }

    private void PopulateHighlightedText(TextBlock target, IReadOnlyList<string> tokens, bool[] changed, bool highlight, Brush highlightBrush, bool italicChanged = false)
    {
        target.Inlines.Clear();
        if (!highlight)
        {
            target.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = string.Concat(tokens) });
            return;
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = tokens[i] };
            if (changed[i])
            {
                run.Foreground = highlightBrush;
                run.FontWeight = FontWeights.SemiBold;
                if (italicChanged) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
            }
            target.Inlines.Add(run);
        }
    }

    private async Task OpenAsync(TranscriptHistoryEntry entry, Control opener, bool expandOriginal = false)
    {
        const double lineHeight = 23;
        var fields = new StackPanel { Spacing = 8, MinWidth = 240 };
        var timestamp = entry.CreatedAtUtc.LocalDateTime;
        string appName = FormatAppName(entry.ProcessName);
        bool hasOriginalDiff = !string.Equals(entry.RawText, entry.Text, StringComparison.Ordinal);
        List<string> rawTokens = hasOriginalDiff ? TokenizeForDiff(entry.RawText) : [];
        List<string> finalTokens = hasOriginalDiff ? TokenizeForDiff(entry.Text) : [];
        var (finalChanged, rawChanged, _) = hasOriginalDiff
            ? ComputeTokenDiff(rawTokens, finalTokens)
            : ([], [], 0);
        int spanCount = hasOriginalDiff
            ? Math.Max(CountChangeSpans(finalTokens, finalChanged), CountChangeSpans(rawTokens, rawChanged))
            : 0;
        string accessibleChanges = string.Empty;
        if (hasOriginalDiff)
        {
            List<string> rawSpans = ExtractChangedSpans(rawTokens, rawChanged);
            List<string> finalSpans = ExtractChangedSpans(finalTokens, finalChanged);
            int pairCount = Math.Min(rawSpans.Count, finalSpans.Count);
            var parts = new List<string>();
            for (int i = 0; i < Math.Min(pairCount, 6); i++)
            {
                parts.Add($"\"{rawSpans[i]}\" to \"{finalSpans[i]}\"");
            }
            accessibleChanges = parts.Count > 0
                ? $"{(spanCount == 1 ? "1 changed passage" : $"{spanCount} changed passages")}: {string.Join("; ", parts)}"
                : (spanCount == 1 ? "1 changed passage" : $"{spanCount} changed passages");
        }
        TextBlock? diffLegend = null;
        if (hasOriginalDiff)
        {
            var finalHeading = Secondary("Final text", 12.5);
            finalHeading.FontWeight = FontWeights.SemiBold;
            diffLegend = Secondary(spanCount == 1 ? "1 changed passage · Bold highlight = updated" : $"{spanCount} changed passages · Bold highlight = updated", 12);
            diffLegend.Foreground = ResolveThemeBrush("ShrutiLinkBrush");
            diffLegend.Visibility = expandOriginal ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(diffLegend, accessibleChanges);
            fields.Children.Add(Row(finalHeading, diffLegend));
        }
        var final = Text("", 15);
        final.IsTextSelectionEnabled = true;
        final.LineHeight = lineHeight;
        final.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        if (hasOriginalDiff)
            PopulateHighlightedText(final, finalTokens, finalChanged, expandOriginal, ResolveThemeBrush("ShrutiLinkBrush"));
        else
            final.Text = entry.Text;
        fields.Children.Add(final);
        var page = new Border { Child = fields, Padding = new Thickness(0, 0, 4, 2) };
        var reader = new ScrollViewer { Name = "TranscriptReader", Content = page, IsTabStop = true, UseSystemFocusVisuals = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(reader, "Transcript text");
        if (!string.IsNullOrEmpty(accessibleChanges))
            AutomationProperties.SetHelpText(reader, accessibleChanges);
        var frame = new Border
        {
            Child = reader,
            Background = ResolveThemeBrush("ShrutiCardBrush"),
            BorderBrush = ResolveThemeBrush("ShrutiBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 10, 12)
        };
        reader.RegisterPropertyChangedCallback(Control.FocusStateProperty, (_, _) => frame.BorderBrush = ResolveThemeBrush(
            reader.FocusState == FocusState.Keyboard ? "ShrutiAccentBrush" : "ShrutiBorderSubtleBrush"));
        var position = Secondary("", 13);
        position.Name = "ReaderEndStatus";
        position.HorizontalAlignment = HorizontalAlignment.Right;
        position.VerticalAlignment = VerticalAlignment.Center;
        position.FontWeight = FontWeights.SemiBold;
        reader.PreviewKeyDown += (_, args) =>
        {
            if (reader.FocusState == FocusState.Unfocused) return;
            double pageLines = Math.Max(1, Math.Floor(reader.ViewportHeight / lineHeight) - 1);
            double line = reader.VerticalOffset / lineHeight;
            double offset;
            switch (args.Key)
            {
                case Windows.System.VirtualKey.PageDown: offset = (Math.Floor(line) + pageLines) * lineHeight; break;
                case Windows.System.VirtualKey.PageUp: offset = (Math.Ceiling(line) - pageLines) * lineHeight; break;
                case Windows.System.VirtualKey.Home: offset = 0; break;
                case Windows.System.VirtualKey.End: offset = reader.ScrollableHeight; break;
                default: return;
            }
            args.Handled = true;
            reader.Focus(FocusState.Keyboard);
            reader.ChangeView(null, Math.Clamp(offset, 0, reader.ScrollableHeight), null, true);
        };
        var content = new Grid { RowSpacing = 10 };
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        string metaLabel = string.IsNullOrWhiteSpace(appName)
            ? $"{timestamp:D} · {timestamp:t}"
            : $"{timestamp:D} · {timestamp:t} · {appName}";
        content.Children.Add(Row(Secondary(metaLabel, 13.5), position));
        Grid.SetRow(frame, 1);
        content.Children.Add(frame);
        if (hasOriginalDiff)
        {
            var original = Text("", 15);
            original.Foreground = ResolveThemeBrush("ShrutiTextSecondaryBrush");
            original.IsTextSelectionEnabled = true;
            original.LineHeight = lineHeight;
            original.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            PopulateHighlightedText(original, rawTokens, rawChanged, highlight: true, ResolveThemeBrush("ShrutiWarningBrush"), italicChanged: true);
            var origNote = Secondary("Italic highlight = before cleanup", 12);
            origNote.VerticalAlignment = VerticalAlignment.Center;
            var copyOrigIcon = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                Glyph = "\uE8C8",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAccessibilityView(copyOrigIcon, AccessibilityView.Raw);
            var copyOrigLabel = new TextBlock { Text = "Copy original", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var copyOrig = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children = { copyOrigIcon, copyOrigLabel }
                },
                BorderBrush = ResolveThemeBrush("ShrutiBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(copyOrig, "Copy original recognition");
            copyOrig.Click += async (_, _) =>
            {
                Copy(entry.RawText);
                copyOrigIcon.Glyph = "\uE73E";
                copyOrigLabel.Text = "Copied";
                await Task.Delay(1600);
                copyOrigIcon.Glyph = "\uE8C8";
                copyOrigLabel.Text = "Copy original";
            };
            var origFooter = Row(origNote, copyOrig);
            var origContentBorder = new Border
            {
                BorderBrush = ResolveThemeBrush("ShrutiBorderSubtleBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 12),
                Visibility = expandOriginal ? Visibility.Visible : Visibility.Collapsed,
                Child = new StackPanel { Spacing = 8, Children = { original, origFooter } }
            };
            var chevron = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                Glyph = expandOriginal ? "\uE70E" : "\uE70D",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ResolveThemeBrush("ShrutiTextSecondaryBrush")
            };
            AutomationProperties.SetAccessibilityView(chevron, AccessibilityView.Raw);
            var headerLabel = new TextBlock
            {
                Text = "Original recognition",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.Children.Add(headerLabel);
            Grid.SetColumn(chevron, 1);
            headerGrid.Children.Add(chevron);
            var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var headerToggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
            {
                IsChecked = expandOriginal,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Height = 40,
                Padding = new Thickness(16, 0, 16, 0),
                CornerRadius = new CornerRadius(10, 10, 0, 0),
                Background = transparent,
                BorderThickness = new Thickness(0),
                Content = headerGrid
            };
            headerToggle.Resources["ToggleButtonBackground"] = transparent;
            headerToggle.Resources["ToggleButtonBackgroundChecked"] = transparent;
            headerToggle.Resources["ToggleButtonBackgroundPointerOver"] = ResolveThemeBrush("ShrutiHoverBrush");
            headerToggle.Resources["ToggleButtonBackgroundCheckedPointerOver"] = ResolveThemeBrush("ShrutiHoverBrush");
            headerToggle.Resources["ToggleButtonBackgroundPressed"] = ResolveThemeBrush("ShrutiPressedBrush");
            headerToggle.Resources["ToggleButtonBackgroundCheckedPressed"] = ResolveThemeBrush("ShrutiPressedBrush");
            headerToggle.Resources["ToggleButtonBorderBrush"] = transparent;
            headerToggle.Resources["ToggleButtonBorderBrushChecked"] = transparent;
            headerToggle.Resources["ToggleButtonForegroundChecked"] = ResolveThemeBrush("ShrutiTextPrimaryBrush");
            headerToggle.Resources["ToggleButtonForegroundCheckedPointerOver"] = ResolveThemeBrush("ShrutiTextPrimaryBrush");
            AutomationProperties.SetName(headerToggle, "Original recognition");
            void UpdateOriginalToggle(bool open)
            {
                origContentBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                chevron.Glyph = open ? "\uE70E" : "\uE70D";
                PopulateHighlightedText(final, finalTokens, finalChanged, highlight: open, ResolveThemeBrush("ShrutiLinkBrush"));
                if (diffLegend is not null) diffLegend.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            }
            headerToggle.Checked += (_, _) => UpdateOriginalToggle(true);
            headerToggle.Unchecked += (_, _) => UpdateOriginalToggle(false);
            var originalCard = new Border
            {
                Background = ResolveThemeBrush("ShrutiSunkenBrush"),
                BorderBrush = ResolveThemeBrush("ShrutiBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = new StackPanel { Children = { headerToggle, origContentBorder } }
            };
            Grid.SetRow(originalCard, 2);
            content.Children.Add(originalCard);
        }
        void UpdatePosition()
        {
            position.Visibility = reader.ScrollableHeight > 1 ? Visibility.Visible : Visibility.Collapsed;
            bool atEnd = reader.VerticalOffset >= reader.ScrollableHeight - 1;
            AutomationProperties.SetLiveSetting(position, atEnd ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
            position.Text = atEnd ? "End of transcript"
                : reader.VerticalOffset < 1 ? "Scroll to read more"
                : $"{Math.Clamp(reader.VerticalOffset / Math.Max(1, reader.ScrollableHeight) * 100, 0, 99):0}% scrolled";
        }
        reader.Loaded += (_, _) => UpdatePosition();
        reader.SizeChanged += (_, _) => UpdatePosition();
        fields.SizeChanged += (_, _) => UpdatePosition();
        reader.ViewChanged += (_, _) => UpdatePosition();
        UpdatePosition();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Transcript",
            DefaultButton = ContentDialogButton.Primary,
            Content = content,
            CloseButtonText = "Close",
            PrimaryButtonText = hasOriginalDiff ? "Copy final text" : "Copy transcript"
        };
        dialog.Opened += (_, _) => dialog.DispatcherQueue.TryEnqueue(() => reader.Focus(FocusState.Programmatic));
        dialog.Resources["ContentDialogMaxWidth"] = 608d;
        ApplyDialogAccent(dialog);
        void SizeReader()
        {
            // Reserve space for the dialog chrome and keep the last visible line whole.
            reader.MaxHeight = lineHeight * Math.Clamp(Math.Floor((XamlRoot.Size.Height - 288) / lineHeight), 1, 11);
            content.Width = Math.Clamp(XamlRoot.Size.Width - 104, 0, 558);
        }
        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeReader();
        SizeReader();
        XamlRoot.Changed += OnRootChanged;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) Copy(entry.Text);
        }
        finally { XamlRoot.Changed -= OnRootChanged; }
        if (opener.IsLoaded && opener.XamlRoot is not null) opener.Focus(FocusState.Keyboard);
    }
}
