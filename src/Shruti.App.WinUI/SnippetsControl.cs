using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shruti.Core.TranscriptQuality;
using Shruti.Storage;

namespace Shruti.App.WinUI;

public sealed class SnippetsControl : LibraryPage
{
    private readonly ISnippetRepository _repository = new SqliteSnippetRepository(AppDataPaths.CreateDefault());
    private readonly StackPanel _entries;
    private readonly TextBox _search = new() { Header = "Search", PlaceholderText = "Search snippets", MaxLength = 256 };
    private readonly AutoSuggestBox _language = LanguageField("en", "Snippet language");
    private readonly TextBlock _count;
    private readonly Button _sort;
    private readonly Button _addAction;
    private readonly StackPanel _tools = new() { Spacing = 14 };
    private bool _descending;
    private int _generation;

    public SnippetsControl() : base("Snippets", "Turn short spoken phrases into full saved text")
    {
        Body.Spacing = 12;
        _tools.Spacing = 12;
        _addAction = AddCreateAction("Add snippet", () => ShowEditorAsync(null));
        _language.Width = 176;
        _tools.Children.Add(SearchTools(_search, _language));
        _count = Heading("Saved snippets", 16);
        _sort = CreateSortButton("A to Z", ToggleOrderAsync);
        _sort.Height = 32;
        AutomationProperties.SetName(_sort, "Sort snippets, A to Z");
        ToolTipService.SetToolTip(_sort, "Reverse alphabetical order");
        var countRow = Row(_count, _sort);
        countRow.Margin = new Thickness(0, 4, 0, 0);
        _tools.Children.Add(countRow);
        Body.Children.Add(_tools);
        _entries = AddEntryList();
        _search.TextChanged += async (_, _) => await RefreshAsync();
        _language.QuerySubmitted += async (_, _) => await RefreshAsync();
        _language.LostFocus += async (_, _) => await RefreshAsync();
    }

    private async Task ToggleOrderAsync()
    {
        _descending = !_descending;
        string label = _descending ? "Z to A" : "A to Z";
        SetSortButtonContent(_sort, label);
        AutomationProperties.SetName(_sort, $"Sort snippets, {label}");
        await RefreshAsync();
    }

    private static (string Preview, string? OverflowNote) FormatSnippetPreview(string rawText)
    {
        string trimmed = rawText.Trim();
        string[] lines = trimmed.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (lines.Length <= 3) return (trimmed, null);
        int hidden = lines.Length - 3;
        string more = hidden == 1 ? "+1 more line" : $"+{hidden} more lines";
        return ($"{lines[0]}\n{lines[1]}\n{lines[2]}", more);
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        int generation = ++_generation;
        if (string.IsNullOrWhiteSpace(LanguageCode(_language)))
        {
            _entries.Children.Clear();
            _count.Text = "Saved snippets";
            _sort.Visibility = Visibility.Collapsed;
            _tools.Visibility = Visibility.Visible;
            AddListEmpty(_entries, "\uE70B", "Choose a language", "Enter a language code, such as en, to see your snippets.", null);
            return;
        }
        var snippets = await _repository.ListAsync(LanguageCode(_language), default);
        if (generation != _generation) return;
        _entries.Children.Clear();
        var ordered = _descending ? snippets.OrderByDescending(s => s.Phrase, StringComparer.CurrentCultureIgnoreCase) : snippets.OrderBy(s => s.Phrase, StringComparer.CurrentCultureIgnoreCase);
        foreach (var snippet in ordered.Where(s => s.Phrase.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase) || s.Text.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase)))
        {
            var (previewText, overflowNote) = FormatSnippetPreview(snippet.Text);
            AddEntryRow(_entries, snippet.Id, "\uE70B", snippet.Phrase, previewText, snippet.Phrase, () => ShowEditorAsync(snippet), async () =>
            {
                if (await ConfirmAsync("Delete snippet?", snippet.Phrase))
                {
                    await _repository.DeleteAsync(snippet.Id, default);
                    await RefreshAsync();
                }
            }, isTextPreview: true, quietTile: true, overflowNote: overflowNote, fullTextForExpand: snippet.Text.Trim());
        }

        int count = _entries.Children.Count;
        string languageName = LanguageName(LanguageCode(_language));
        _count.Text = count == 1 ? $"1 snippet in {languageName}" : $"{count:N0} snippets in {languageName}";
        _sort.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = _search.Text.Length > 0;
        bool defaultLanguage = string.Equals(LanguageCode(_language).Trim(), "en", StringComparison.OrdinalIgnoreCase);
        var languageAction = UpdateListTools(_tools, _language, count > 0 || searching || !defaultLanguage);
        _addAction.Visibility = count > 0 || searching ? Visibility.Visible : Visibility.Collapsed;
        SetPrimaryButtonEmphasis(_addAction, true);
        if (count == 0)
        {
            if (searching)
            {
                AddListEmpty(_entries, "\uE721", "No matching snippets", "Change the search or language.", ResetSearch(_search));
            }
            else
            {
                string title = defaultLanguage ? "No English snippets yet" : "No snippets in this language";
                var addSnippet = CreatePrimaryAction("Add snippet", () => ShowEditorAsync(null));
                AddListEmpty(_entries, "\uE70B", title,
                    "When I say: \u201Cmy signature\u201D\nInsert: \u201CBest regards, Alex\u201D",
                    addSnippet, languageAction);
            }
        }
    });

    private Task ShowEditorAsync(TranscriptSnippet? snippet)
    {
        Guid id = snippet?.Id ?? Guid.NewGuid();
        var phrase = Field("When I say (required)", snippet?.Phrase ?? "");
        string language = snippet?.Language ?? LanguageCode(_language);
        phrase.MinWidth = 120;
        phrase.PlaceholderText = "e.g. my signature";
        var text = Field("Insert this text", snippet?.Text ?? "", 16000, true);
        text.PlaceholderText = "e.g. Best regards, Alex";
        text.MinWidth = 0;
        text.Header = null;
        var bodyLabel = Text("Insert this text (required)", 14);
        AutomationProperties.SetLabeledBy(text, bodyLabel);
        text.Height = 128;
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Visible);
        var body = new StackPanel { Spacing = 5, Margin = new Thickness(0, 4, 0, 0), Children = { bodyLabel, text } };
        var phraseHint = Secondary("Say this phrase alone or within a sentence.", 12.5);
        var fields = new StackPanel { Spacing = 10 };
        var triggerGroup = new StackPanel { Spacing = 4, Children = { phrase, phraseHint } };
        fields.Children.Add(triggerGroup);
        fields.Children.Add(body);
        return EditAsync(snippet is null ? "Add snippet" : "Edit snippet", fields, language, _entries, id, async code =>
        {
            await _repository.SaveAsync(new(id, code, phrase.Text, text.Text), default);
            SetLanguage(_language, code);
        }, phrase, text);
    }
}
