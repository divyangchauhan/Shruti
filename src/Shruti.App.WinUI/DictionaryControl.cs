using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shruti.Core.TranscriptQuality;
using Shruti.Storage;
using Shruti.TranscriptQuality;

namespace Shruti.App.WinUI;

public sealed class DictionaryControl : LibraryPage
{
    public IVocabularyRepository Repository { get; set; } = new SqliteVocabularyRepository(AppDataPaths.CreateDefault());
    private readonly StackPanel _entries;
    private readonly TextBox _search = new() { Header = "Search", PlaceholderText = "Search dictionary", MaxLength = 256 };
    private readonly AutoSuggestBox _language = LanguageField("en", "Dictionary language");
    private readonly ComboBox _filter = new() { Header = "Entry type", ItemsSource = new[] { "All entries", "Vocabulary", "Corrections" }, SelectedIndex = 0, MinWidth = 140 };
    private readonly Button _sort;
    private readonly Button _addAction;
    private readonly TextBlock _count;
    private readonly StackPanel _tools = new() { Spacing = 14 };
    private bool _descending;
    private int _generation;
    private readonly ToggleSwitch _observe = new() { MinWidth = 0, OnContent = "On", OffContent = "Off" };
    private readonly NumberBox _seconds = new()
    {
        Minimum = 1,
        Maximum = ShrutiSettings.MaxCorrectionWindowSeconds,
        Value = ShrutiSettings.DefaultCorrectionWindowSeconds,
        SmallChange = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        Width = 84,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _windowRow;
    private readonly Border _prefCard;
    private readonly StackPanel _cardsHost = new() { Spacing = 12 };
    private readonly InfoBar _suggestion = new() { Title = "Suggested correction", IsClosable = true };
    private CorrectionRule? _pending;
    public bool ObserveCorrections => _observe.IsOn;
    public int ObservationSeconds => (int)_seconds.Value;
    public event EventHandler? ObservationSettingsChanged;
    public event EventHandler? SuggestionVisibilityChanged;
    public bool HasSuggestion => _suggestion.IsOpen;

    public void ApplyObservationSettings(ShrutiSettings settings)
    {
        _observe.IsOn = settings.SuggestDictionaryCorrections;
        _seconds.Value = settings.CorrectionWindowSeconds;
        _windowRow.Visibility = _observe.IsOn ? Visibility.Visible : Visibility.Collapsed;
    }

    public DictionaryControl() : base("Dictionary", "Choose the spelling Shruti uses for names, terms, and corrections")
    {
        _addAction = AddCreateAction("Add entry", () => ShowEditorAsync(null, null));
        var preferences = new StackPanel { Spacing = 6 };
        const string label = "Suggest corrections after dictation";
        AutomationProperties.SetName(_observe, label);
        AutomationProperties.SetName(_seconds, "Correction watch window in seconds");
        AutomationProperties.SetHelpText(_seconds, "Enter a duration between 1 and 120 seconds");
        var description = new StackPanel { Spacing = 1 };
        description.Children.Add(Heading(label, 14));
        description.Children.Add(Secondary("Offer to save spelling fixes when you edit right after dictating.", 12.5));

        var windowLead = Secondary("Watch for edits for", 12.5);
        windowLead.VerticalAlignment = VerticalAlignment.Center;
        var windowTail = Secondary("seconds after dictation", 12.5);
        windowTail.VerticalAlignment = VerticalAlignment.Center;
        void ApplySecondsTheme()
        {
            _seconds.Background = ResolveThemeBrush("ComboBoxBackground");
            _seconds.BorderBrush = ResolveThemeBrush("ComboBoxBorderBrush");
            _seconds.BorderThickness = new Thickness(1);
        }
        _seconds.Loaded += (_, _) => ApplySecondsTheme();
        ActualThemeChanged += (_, _) => ApplySecondsTheme();
        var windowControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        windowControls.Children.Add(windowLead);
        windowControls.Children.Add(_seconds);
        windowControls.Children.Add(windowTail);
        _windowRow = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Style = (Style)Application.Current.Resources["LibrarySeparator"],
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = windowControls
        };

        preferences.Children.Add(Row(description, _observe));
        preferences.Children.Add(_windowRow);

        _observe.Toggled += (_, _) =>
        {
            _windowRow.Visibility = _observe.IsOn ? Visibility.Visible : Visibility.Collapsed;
            ObservationSettingsChanged?.Invoke(this, EventArgs.Empty);
        };
        _seconds.ValueChanged += (_, args) =>
        {
            double normalized = double.IsFinite(args.NewValue) ? Math.Round(args.NewValue) : ShrutiSettings.DefaultCorrectionWindowSeconds;
            if (normalized != args.NewValue) { _seconds.Value = normalized; return; }
            ObservationSettingsChanged?.Invoke(this, EventArgs.Empty);
        };
        _prefCard = Card(preferences);
        _prefCard.Padding = new Thickness(16, 10, 16, 10);
        Body.Spacing = 12;

        _suggestion.ActionButton = Action("Review spelling", async () =>
        {
            if (_pending is not { } rule) return;
            _suggestion.IsOpen = false;
            await ShowEditorAsync(null, rule);
        });
        _suggestion.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) =>
        {
            _suggestion.Visibility = _suggestion.IsOpen ? Visibility.Visible : Visibility.Collapsed;
            if (!_suggestion.IsOpen) _pending = null;
            SuggestionVisibilityChanged?.Invoke(this, EventArgs.Empty);
        });
        preferences.Children.Add(_suggestion);
        _suggestion.Visibility = Visibility.Collapsed;

        _tools.Spacing = 12;
        _language.Width = 176;
        _tools.Children.Add(SearchTools(_search, _filter, _language));
        _count = Heading("Entries", 16);
        _sort = CreateSortButton("A to Z", ToggleOrderAsync);
        _sort.Height = 32;
        AutomationProperties.SetName(_sort, "Sort entries, A to Z");
        ToolTipService.SetToolTip(_sort, "Reverse alphabetical order");
        var countRow = Row(_count, _sort);
        countRow.Margin = new Thickness(0, 4, 0, 0);
        _tools.Children.Add(countRow);
        Body.Children.Add(_tools);
        _entries = new StackPanel();
        var entriesCard = Card(_entries);
        entriesCard.Padding = new Thickness(0);
        _cardsHost.Children.Add(entriesCard);
        _cardsHost.Children.Add(_prefCard);
        Body.Children.Add(_cardsHost);
        _search.TextChanged += async (_, _) => await RefreshAsync();
        _filter.SelectionChanged += async (_, _) => await RefreshAsync();
        _language.QuerySubmitted += async (_, _) => await RefreshAsync();
        _language.LostFocus += async (_, _) => await RefreshAsync();
    }

    public void ShowObservedCorrection(PreviewCorrectionSuggestion? suggestion, string language)
    {
        _pending = suggestion is null ? null : new CorrectionRule(Guid.NewGuid(), language,
            suggestion.HeardText, suggestion.ReplacementText, DateTimeOffset.UtcNow);
        _suggestion.Message = suggestion is null ? "" : $"Change \"{suggestion.HeardText}\" to \"{suggestion.ReplacementText}\"?";
        _suggestion.IsOpen = suggestion is not null;
    }

    private async Task ToggleOrderAsync()
    {
        _descending = !_descending;
        string label = _descending ? "Z to A" : "A to Z";
        SetSortButtonContent(_sort, label);
        AutomationProperties.SetName(_sort, $"Sort entries, {label}");
        await RefreshAsync();
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        int generation = ++_generation;
        if (string.IsNullOrWhiteSpace(LanguageCode(_language)))
        {
            _entries.Children.Clear();
            _count.Text = "Entries";
            _sort.Visibility = Visibility.Collapsed;
            _tools.Visibility = Visibility.Visible;
            AddListEmpty(_entries, "\uE82D", "Choose a language", "Enter a language code, such as en, to see your entries.", null);
            return;
        }
        var vocabulary = await Repository.ListVocabularyAsync(LanguageCode(_language), default);
        var corrections = await Repository.ListCorrectionsAsync(LanguageCode(_language), default);
        if (generation != _generation) return;
        var rows = new List<(Guid Id, string Phrase, string? Replacement, Func<Task> Edit, Func<Task> Delete)>();
        if (_filter.SelectedIndex != 2)
            rows.AddRange(vocabulary.Select(v => (v.Id, v.Term, (string?)null, (Func<Task>)(() => ShowEditorAsync(v, null)), (Func<Task>)(() => Repository.DeleteVocabularyAsync(v.Id, default)))));
        if (_filter.SelectedIndex != 1)
            rows.AddRange(corrections.Select(c => (c.Id, c.HeardText, (string?)c.ReplacementText, (Func<Task>)(() => ShowEditorAsync(null, c)), (Func<Task>)(() => Repository.DeleteCorrectionAsync(c.Id, default)))));

        var matches = rows.Where(r => r.Phrase.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase) ||
            (r.Replacement?.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase) ?? false));
        var ordered = _descending ? matches.OrderByDescending(r => r.Phrase, StringComparer.CurrentCultureIgnoreCase) : matches.OrderBy(r => r.Phrase, StringComparer.CurrentCultureIgnoreCase);
        _entries.Children.Clear();
        foreach (var row in ordered)
        {
            bool isCorrection = row.Replacement is not null;
            string displayTitle = isCorrection ? $"{row.Phrase} \u2192 {row.Replacement}" : row.Phrase;
            string description = isCorrection ? "Correction" : "Vocabulary";
            AddEntryRow(_entries, row.Id, isCorrection ? "\uE72A" : "\uE82D", displayTitle, description, row.Phrase, row.Edit, async () =>
            {
                if (await ConfirmAsync("Delete dictionary entry?", row.Phrase))
                {
                    await row.Delete();
                    await RefreshAsync();
                }
            }, quietTile: !isCorrection);
        }

        int count = _entries.Children.Count;
        string languageName = LanguageName(LanguageCode(_language));
        _count.Text = count == 1 ? $"1 entry in {languageName}" : $"{count:N0} entries in {languageName}";
        _sort.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        bool filtering = _search.Text.Length > 0 || _filter.SelectedIndex != 0;
        bool defaultLanguage = string.Equals(LanguageCode(_language).Trim(), "en", StringComparison.OrdinalIgnoreCase);
        var languageAction = UpdateListTools(_tools, _language, count > 0 || filtering || !defaultLanguage);
        _addAction.Visibility = count > 0 || filtering ? Visibility.Visible : Visibility.Collapsed;
        SetPrimaryButtonEmphasis(_addAction, true);

        if (count == 0)
        {
            if (filtering)
            {
                AddListEmpty(_entries, "\uE721", "No matching entries", "Change the search, entry type, or language.", ResetSearch(_search, _filter));
            }
            else
            {
                string title = defaultLanguage ? "No English entries yet" : "No entries in this language";
                var addEntry = CreatePrimaryAction("Add entry", () => ShowEditorAsync(null, null));
                AddListEmpty(_entries, "\uE82D", title,
                    "Vocabulary: \u201COpenVINO\u201D — prefer this spelling\nCorrection: \u201Copen vino\u201D \u2192 \u201COpenVINO\u201D — replace misheard wording",
                    addEntry, languageAction);
            }
        }
    });

    public async void ReviewPreviewCorrection(string raw, string edited)
    {
        await RunAsync(async () =>
        {
            var suggestion = PreviewCorrectionSuggestion.Create(raw, edited);
            if (suggestion is null) { Message.Text = "Choose Add entry to save a specific correction."; return; }
            await ShowEditorAsync(null, new CorrectionRule(Guid.NewGuid(), LanguageCode(_language), suggestion.HeardText, suggestion.ReplacementText, DateTimeOffset.UtcNow));
        });
    }

    private async Task ShowEditorAsync(VocabularyEntry? word, CorrectionRule? correction)
    {
        Guid id = word?.Id ?? correction?.Id ?? Guid.NewGuid();
        bool editing = word is not null || correction is not null;
        var type = new ComboBox { Header = "Entry type", ItemsSource = new[] { "Vocabulary", "Correction" }, SelectedIndex = correction is null ? 0 : 1, IsEnabled = !editing, HorizontalAlignment = HorizontalAlignment.Stretch };
        var phrase = Field("Word or phrase", word?.Term ?? correction?.HeardText ?? "");
        string language = word?.Language ?? correction?.Language ?? LanguageCode(_language);
        var replacement = Field("Replace with", correction?.ReplacementText ?? "");
        phrase.TextWrapping = replacement.TextWrapping = TextWrapping.Wrap;
        phrase.MaxHeight = replacement.MaxHeight = 104;
        var usage = Secondary("", 13);
        usage.Margin = new Thickness(0, -4, 0, 2);
        void UpdateFields()
        {
            bool correcting = type.SelectedIndex == 1;
            phrase.Header = correcting ? "When Shruti hears (required)" : "Word or phrase (required)";
            phrase.PlaceholderText = correcting ? "e.g. open vino" : "e.g. OpenVINO or Shruti";
            replacement.Header = "Replace with (required)";
            replacement.MinWidth = 0;
            replacement.PlaceholderText = "e.g. OpenVINO";
            replacement.Visibility = correcting ? Visibility.Visible : Visibility.Collapsed;
            usage.Text = correcting
                ? "Automatically replaces a misheard phrase with your preferred spelling."
                : "Helps Shruti recognize names and technical terms with this spelling.";
        }

        UpdateFields();
        type.SelectionChanged += (_, _) => UpdateFields();
        var fields = new StackPanel { Spacing = 10 };
        if (editing) fields.Children.Add(Heading(correction is null ? "Vocabulary" : "Correction", 16));
        else fields.Children.Add(type);
        fields.Children.Add(usage);
        phrase.MinWidth = 100;
        fields.Children.Add(phrase);
        fields.Children.Add(replacement);
        await EditAsync(editing ? "Edit dictionary entry" : "Add dictionary entry", fields, language, _entries, id, async code =>
        {
            if (type.SelectedIndex == 0) await Repository.SaveVocabularyAsync(new(id, code, phrase.Text, word?.CreatedAtUtc ?? DateTimeOffset.UtcNow), default);
            else await Repository.SaveCorrectionAsync(new(id, code, phrase.Text, replacement.Text, correction?.CreatedAtUtc ?? DateTimeOffset.UtcNow), default);
            SetLanguage(_language, code);
        }, phrase, replacement);
    }
}
