using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Shruti.App.WinUI;

public abstract class LibraryPage : UserControl
{
    protected readonly StackPanel Body = new() { Spacing = 22, HorizontalAlignment = HorizontalAlignment.Stretch };
    protected readonly StackPanel Actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
    protected readonly TextBlock Message = Text("");
    protected TextBlock? PageSubtitle { get; }
    private bool _filtersOpened;
    protected LibraryPage(string title, string? subtitle, bool pinHeader = false)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        var titles = new StackPanel { Spacing = 5 };
        var heading = Heading(title, 32);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        titles.Children.Add(heading);
        if (subtitle is not null)
        {
            PageSubtitle = Secondary(subtitle, 14);
            titles.Children.Add(PageSubtitle);
        }
        var header = new Grid { ColumnSpacing = 16 };
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(titles);
        header.Children.Add(Actions);
        Grid.SetColumn(Actions, 1);
        heading.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double titleWidth = heading.DesiredSize.Width;
        void ArrangeHeader()
        {
            bool stack = Actions.ActualWidth > 0 && header.ActualWidth < titleWidth + 16 + Actions.ActualWidth;
            Grid.SetColumnSpan(titles, stack ? 2 : 1);
            Grid.SetRow(Actions, stack ? 1 : 0);
            Grid.SetColumn(Actions, stack ? 0 : 1);
            Grid.SetColumnSpan(Actions, stack ? 2 : 1);
            header.RowSpacing = stack ? 8 : 0;
            Actions.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        header.SizeChanged += (_, _) => ArrangeHeader();
        Actions.SizeChanged += (_, _) => ArrangeHeader();
        if (!pinHeader) Body.Children.Add(header);
        Message.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(Message, AutomationLiveSetting.Polite);
        Message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            Message.Visibility = string.IsNullOrEmpty(Message.Text) ? Visibility.Collapsed : Visibility.Visible);
        Body.Children.Add(Message);
        var viewport = new ScrollViewer { Content = Body, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Body.Padding = new Thickness(40, 36, 40, 48);
        if (pinHeader)
        {
            var layout = new Grid();
            layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            layout.Children.Add(header);
            Grid.SetRow(viewport, 1);
            layout.Children.Add(viewport);
            Content = layout;
        }
        else Content = viewport;
        SizeChanged += (_, e) =>
        {
            var padding = e.NewSize.Width < 700 ? new Thickness(20, 16, 20, 24) : new Thickness(40, 36, 40, 48);
            if (pinHeader) header.Margin = new Thickness(padding.Left, padding.Top, padding.Right, 12);
            Body.Padding = pinHeader ? new Thickness(padding.Left, 0, padding.Right, padding.Bottom) : padding;
        };
        Loaded += async (_, _) => await RefreshAsync();
    }

    public abstract Task RefreshAsync();
    protected async Task RunAsync(Func<Task> action)
    {
        try { Message.Text = ""; await action(); }
        catch { Message.Text = "Couldn't complete this action. Try again."; }
    }

    internal static TextBlock Text(string value, double size = 15) => new()
    { Text = value, FontSize = size, Style = (Style)Application.Current.Resources["LibraryTextStyle"] };

    protected Brush ResolveThemeBrush(string key)
    {
        string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dict) &&
            dict is ResourceDictionary themeDict &&
            themeDict.TryGetValue(key, out object? value) &&
            value is Brush brush)
        {
            return brush;
        }
        return (Brush)Application.Current.Resources[key];
    }

    protected static TextBlock Heading(string value, double size) => new()
    {
        Text = value,
        FontSize = size,
        FontWeight = FontWeights.SemiBold,
        Style = (Style)Application.Current.Resources["LibraryTextStyle"]
    };

    protected TextBlock Secondary(string value, double size = 13) =>
        new() { Text = value, FontSize = size, Style = (Style)Application.Current.Resources["LibraryMutedText"] };

    internal static Border Card(UIElement child) => new() { Child = child, Style = (Style)Application.Current.Resources["LibraryCardStyle"] };
    internal static Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
        button.Click += async (_, _) => await action();
        return button;
    }
    protected Button Action(string label, Func<Task> action) => Button(label, () => RunAsync(action));

    internal static string FormatAppName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return string.Empty;
        string trimmed = processName.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "outlook" or "olk" => "Outlook",
            "code" or "code - insiders" => "VS Code",
            "winword" => "Word",
            "excel" => "Excel",
            "powerpnt" => "PowerPoint",
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            "ms-teams" or "teams" => "Teams",
            "windowsterminal" => "Windows Terminal",
            "notepad" => "Notepad",
            "slack" => "Slack",
            "notion" => "Notion",
            _ when trimmed.Length > 2 && trimmed.All(c => !char.IsLetter(c) || char.IsUpper(c)) =>
                CultureInfo.CurrentCulture.TextInfo.ToTitleCase(trimmed.ToLowerInvariant()),
            _ => trimmed
        };
    }

    protected static Grid WithSearchIcon(TextBox search)
    {
        search.Padding = new Thickness(34, 6, 10, 6);
        search.Height = 34;
        search.VerticalContentAlignment = VerticalAlignment.Center;
        void ApplySearchSurface()
        {
            string lookupKey = search.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
            if (Application.Current.Resources.ThemeDictionaries.TryGetValue(lookupKey, out object? dict) &&
                dict is ResourceDictionary palette)
            {
                search.Background = (Brush)palette[lookupKey == "Light" ? "ShrutiCardBrush" : "ComboBoxBackground"];
                search.BorderBrush = (Brush)palette["ComboBoxBorderBrush"];
                search.BorderThickness = new Thickness(1);
            }
        }
        search.Loaded += (_, _) => ApplySearchSurface();
        search.ActualThemeChanged += (_, _) => ApplySearchSurface();
        var host = new Grid();
        host.Children.Add(search);
        var icon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE721",
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            IsHitTestVisible = false,
            Style = (Style)Application.Current.Resources["LibraryMutedIcon"]
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        host.Children.Add(icon);
        return host;
    }

    protected Button CreateSortButton(string label, Func<Task> action)
    {
        var button = Action(label, action);
        SetSortButtonContent(button, label);
        return button;
    }

    protected static void SetSortButtonContent(Button button, string label)
    {
        var icon = new FontIcon
        {
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE8CB",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } }
        };
    }

    protected Button CreatePrimaryAction(string label, Func<Task> action, string glyph = "\uE710")
    {
        var button = Action(label, action);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        var icon = new FontIcon { FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"), Glyph = glyph, FontSize = 13 };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        var text = new TextBlock { Text = label, FontSize = 14 };
        var foreground = new Microsoft.UI.Xaml.Data.Binding { Source = button, Path = new PropertyPath("Foreground") };
        icon.SetBinding(FontIcon.ForegroundProperty, foreground);
        text.SetBinding(TextBlock.ForegroundProperty, new Microsoft.UI.Xaml.Data.Binding { Source = button, Path = new PropertyPath("Foreground") });
        content.Children.Add(icon);
        content.Children.Add(text);
        button.Content = content;
        button.Style = (Style)Application.Current.Resources["LibraryPrimaryButton"];
        AutomationProperties.SetName(button, label);
        return button;
    }

    protected Button AddCreateAction(string label, Func<Task> action)
    {
        var button = CreatePrimaryAction(label, action);
        Actions.Children.Add(button);
        return button;
    }

    protected static void SetPrimaryButtonEmphasis(Button button, bool primary)
    {
        button.Style = primary
            ? (Style)Application.Current.Resources["LibraryPrimaryButton"]
            : (Style)Application.Current.Resources["DefaultButtonStyle"];
    }

    protected Border IconTile(string glyph, double size = 38, bool quiet = false) => new()
    {
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center,
        Style = (Style)Application.Current.Resources[quiet ? "LibraryQuietTile" : "LibraryAccentTile"],
        Child = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = glyph,
            FontSize = size >= 48 ? 23 : 15,
            Style = (Style)Application.Current.Resources[quiet ? "LibraryMutedIcon" : "LibraryAccentIcon"]
        }
    };

    protected static Grid Row(UIElement content, params UIElement[] actions)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(content);
        var buttons = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) buttons.Children.Add(action);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    protected Grid WithLeadingIcon(UIElement icon, FrameworkElement text)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private Grid EmptyContent(string glyph, string title, string detail)
    {
        var copy = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(Heading(title, 19));
        var detailText = Secondary(detail, 14);
        detailText.MaxWidth = 560;
        detailText.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Children.Add(detailText);
        return WithLeadingIcon(IconTile(glyph, 48), copy);
    }

    protected Border EmptyCard(string glyph, string title, string detail) => Card(EmptyContent(glyph, title, detail));

    protected void AddListEmpty(StackPanel entries, string glyph, string title, string detail, Button? action, Button? secondaryAction = null)
    {
        var message = EmptyContent(glyph, title, detail);
        var content = new StackPanel { Spacing = 12, Children = { message } };
        if (action is not null || secondaryAction is not null)
        {
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Margin = new Thickness(62, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            if (action is not null) buttons.Children.Add(action);
            if (secondaryAction is not null) buttons.Children.Add(secondaryAction);
            content.Children.Add(buttons);
        }
        entries.Children.Add(new Border { Padding = new Thickness(22), Child = content });
    }

    protected Button? UpdateListTools(StackPanel tools, AutoSuggestBox language, bool hasEntriesOrFilters)
    {
        bool visible = hasEntriesOrFilters || _filtersOpened;
        tools.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) return null;
        var change = new Button { Content = "Change language", Height = 34, Padding = new Thickness(14, 0, 14, 0) };
        change.Click += (_, _) =>
        {
            _filtersOpened = true;
            tools.Visibility = Visibility.Visible;
            change.Visibility = Visibility.Collapsed;
            language.Focus(FocusState.Programmatic);
        };
        return change;
    }

    protected static Button ResetSearch(TextBox search, ComboBox? type = null)
    {
        var clear = new Button { Content = type is null ? "Clear search" : "Clear filters", Height = 34, Padding = new Thickness(14, 0, 14, 0) };
        clear.Click += (_, _) =>
        {
            if (type is not null) type.SelectedIndex = 0;
            search.Text = "";
            search.Focus(FocusState.Keyboard);
        };
        return clear;
    }

    protected StackPanel AddEntryList()
    {
        var list = new StackPanel();
        var card = Card(list);
        card.Padding = new Thickness(0);
        Body.Children.Add(card);
        return list;
    }

    protected void AddEntryRow(
        StackPanel entries,
        Guid id,
        string? glyph,
        string title,
        string? description,
        string name,
        Func<Task> edit,
        Func<Task> delete,
        bool isTextPreview = false,
        bool quietTile = true,
        string? overflowNote = null,
        string? fullTextForExpand = null)
    {
        var copy = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var first = Heading(title, 15);
        first.MaxLines = 2;
        first.TextTrimming = TextTrimming.CharacterEllipsis;
        copy.Children.Add(first);
        TextBlock? second = null;
        if (!string.IsNullOrWhiteSpace(description))
        {
            second = Secondary(description, isTextPreview ? 13.5 : 13);
            second.MaxLines = isTextPreview ? 3 : 2;
            second.TextTrimming = TextTrimming.CharacterEllipsis;
            copy.Children.Add(second);
        }
        if (!string.IsNullOrWhiteSpace(overflowNote))
        {
            if (second is not null && !string.IsNullOrWhiteSpace(fullTextForExpand))
            {
                bool expanded = false;
                string collapsedText = description!;
                string expandLabel = $"Show {overflowNote.TrimStart('+')}";
                var toggle = new HyperlinkButton
                {
                    Content = expandLabel,
                    FontSize = 12.5,
                    Padding = new Thickness(0, 2, 0, 2),
                    MinHeight = 0,
                    Margin = new Thickness(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(toggle, $"{expandLabel} for {name}");
                toggle.Click += (_, _) =>
                {
                    expanded = !expanded;
                    second.Text = expanded ? fullTextForExpand : collapsedText;
                    second.MaxLines = expanded ? 0 : (isTextPreview ? 3 : 2);
                    toggle.Content = expanded ? "Show less" : expandLabel;
                    AutomationProperties.SetName(toggle, expanded ? $"Show less for {name}" : $"{expandLabel} for {name}");
                };
                copy.Children.Add(toggle);
            }
            else
            {
                var more = Secondary(overflowNote, 12);
                more.Opacity = 0.85;
                more.Margin = new Thickness(0, 1, 0, 0);
                copy.Children.Add(more);
            }
        }
        var editIcon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE70F",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(editIcon, AccessibilityView.Raw);
        var editButton = Action("Edit", edit);
        editButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { editIcon, new TextBlock { Text = "Edit", FontSize = 13, VerticalAlignment = VerticalAlignment.Center } }
        };
        editButton.Height = 32;
        editButton.Padding = new Thickness(11, 0, 11, 0);
        AutomationProperties.SetName(editButton, $"Edit {name}");
        var deleteIcon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE74D",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(deleteIcon, AccessibilityView.Raw);
        var remove = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { deleteIcon, new TextBlock { Text = "Delete", FontSize = 13, VerticalAlignment = VerticalAlignment.Center } }
            },
            Style = (Style)Application.Current.Resources["LibraryDangerSubtleButton"]
        };
        foreach (string theme in new[] { "Light", "Dark" })
        {
            var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme];
            remove.Resources.ThemeDictionaries[theme] = new ResourceDictionary
            {
                ["ButtonForegroundPointerOver"] = palette["ShrutiDangerBrush"],
                ["ButtonForegroundPressed"] = palette["ShrutiDangerBrush"],
                ["ButtonBackgroundPointerOver"] = palette["ShrutiDangerSoftBrush"],
                ["ButtonBorderBrushPointerOver"] = palette["ShrutiDangerBorderBrush"]
            };
        }
        AutomationProperties.SetName(remove, $"Delete {name}");
        ToolTipService.SetToolTip(remove, $"Delete {name}");
        remove.Click += async (_, _) => await RunAsync(delete);
        FrameworkElement leading;
        if (glyph is null)
        {
            leading = copy;
        }
        else
        {
            var tile = IconTile(glyph, 34, quiet: quietTile);
            if (isTextPreview)
            {
                tile.VerticalAlignment = VerticalAlignment.Top;
                tile.Margin = new Thickness(0, 2, 0, 0);
            }
            leading = WithLeadingIcon(tile, copy);
        }
        var rowGrid = Row(leading, editButton, remove);
        if (isTextPreview && rowGrid.Children.Count > 1 && rowGrid.Children[1] is StackPanel actionPanel)
        {
            actionPanel.VerticalAlignment = VerticalAlignment.Top;
            actionPanel.Margin = new Thickness(0, 2, 0, 0);
        }
        var item = new Border
        {
            Padding = new Thickness(18, 8, 18, 8),
            BorderThickness = new Thickness(0, entries.Children.Count == 0 ? 0 : 1, 0, 0),
            Style = (Style)Application.Current.Resources["LibrarySeparator"],
            Tag = id,
            Child = rowGrid
        };
        entries.Children.Add(item);
    }

    protected Grid SearchTools(TextBox search, params FrameworkElement[] options)
    {
        AutomationProperties.SetName(search, search.PlaceholderText);
        string? searchHeaderText = search.Header as string;
        search.Header = null;
        var searchField = WithSearchIcon(search);

        FrameworkElement WrapWithLabel(string? labelText, FrameworkElement control, double width = double.NaN)
        {
            var stack = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom };
            if (!double.IsNaN(width)) stack.Width = width;
            if (!string.IsNullOrWhiteSpace(labelText))
            {
                var lbl = Secondary(labelText, 13);
                AutomationProperties.SetLabeledBy(control, lbl);
                stack.Children.Add(lbl);
            }
            stack.Children.Add(control);
            return stack;
        }

        var searchWrap = WrapWithLabel(searchHeaderText, searchField);
        var tools = new Grid { ColumnSpacing = 10 };
        tools.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        tools.Children.Add(searchWrap);

        var wrappedOptions = new FrameworkElement[options.Length];
        var widths = new double[options.Length];
        for (int i = 0; i < options.Length; i++)
        {
            string? headerText = null;
            if (options[i] is ComboBox cb)
            {
                headerText = cb.Header as string;
                cb.Header = null;
                cb.Height = 34;
                cb.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            else if (options[i] is AutoSuggestBox asb)
            {
                headerText = asb.Header as string;
                asb.Header = null;
                asb.Height = 34;
                asb.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            widths[i] = options[i].Width;
            options[i].Width = double.NaN;
            wrappedOptions[i] = WrapWithLabel(headerText, options[i], widths[i]);
            tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(wrappedOptions[i], i + 1);
            tools.Children.Add(wrappedOptions[i]);
        }
        tools.RowDefinitions.Add(new() { Height = GridLength.Auto });
        tools.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bool stacked = false;
        double pageSpacing = Body.Spacing;
        tools.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < (options.Length == 1 ? 370 : 510);
            if (stacked == narrow) return;
            stacked = narrow;
            Body.Spacing = narrow ? 10 : pageSpacing;
            tools.RowSpacing = narrow ? 8 : 0;
            Grid.SetColumnSpan(searchWrap, narrow ? options.Length + 1 : 1);
            for (int i = 0; i < wrappedOptions.Length; i++)
            {
                int column = narrow ? i : i + 1;
                Grid.SetRow(wrappedOptions[i], narrow ? 1 : 0);
                Grid.SetColumn(wrappedOptions[i], column);
                wrappedOptions[i].Width = narrow ? double.NaN : widths[i];
                tools.ColumnDefinitions[i + 1].Width = narrow && i + 1 < wrappedOptions.Length
                    ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            }
        };
        return tools;
    }

    protected async Task<bool> ConfirmAsync(string title, string detail)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = Text(detail),
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        ApplyDialogAccent(dialog, confirmDeletion: true);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    internal static void ApplyDialogAccent(ContentDialog dialog, bool confirmDeletion = false)
    {
        foreach (string theme in new[] { "Default", "Light", "Dark" })
        {
            string lookupKey = theme == "Dark" ? "Dark" : "Light";
            var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[lookupKey];
            var dict = new ResourceDictionary
            {
                ["ContentDialogBackground"] = palette["ShrutiDialogSurfaceBrush"],
                ["ContentDialogTopOverlay"] = palette["ShrutiDialogSurfaceBrush"],
                ["ContentDialogBorderBrush"] = palette["ShrutiDialogBorderBrush"],
                ["ContentDialogSeparatorBorderBrush"] = palette["ShrutiDialogSeparatorBrush"],
                ["ContentDialogSmokeFill"] = palette["ShrutiDialogSmokeBrush"],
                ["TextControlBorderBrush"] = palette["ShrutiDialogInputBorderBrush"],
                ["TextControlBorderBrushPointerOver"] = palette["ShrutiBorderStrongBrush"],
                ["TextControlBorderBrushFocused"] = palette["ShrutiAccentBrush"],
                ["TextControlBackground"] = palette["ShrutiCardBrush"],
                ["TextControlBackgroundPointerOver"] = palette["ShrutiCardBrush"],
                ["TextControlBackgroundFocused"] = palette["ShrutiCardBrush"],
                ["ComboBoxBackground"] = palette["ShrutiCardBrush"],
                ["ComboBoxBorderBrush"] = palette["ShrutiDialogInputBorderBrush"],
                ["ComboBoxBorderBrushPointerOver"] = palette["ShrutiAccentBrush"]
            };
            if (confirmDeletion)
            {
                var border = palette["ShrutiBorderStrongBrush"];
                var text = palette["ShrutiTextPrimaryBrush"];
                var danger = palette["ShrutiDangerBrush"];
                // WinUI assigns AccentButtonStyle to the keyboard default, which is Cancel here.
                dict["AccentButtonBackground"] = palette["ShrutiCardBrush"];
                dict["AccentButtonBackgroundPointerOver"] = palette["ShrutiHoverBrush"];
                dict["AccentButtonBackgroundPressed"] = palette["ShrutiPressedBrush"];
                dict["AccentButtonForeground"] = text;
                dict["AccentButtonForegroundPointerOver"] = text;
                dict["AccentButtonForegroundPressed"] = text;
                dict["AccentButtonBorderBrush"] = border;
                dict["AccentButtonBorderBrushPointerOver"] = border;
                dict["AccentButtonBorderBrushPressed"] = border;
                dict["ButtonForeground"] = danger;
                dict["ButtonForegroundPointerOver"] = danger;
                dict["ButtonForegroundPressed"] = danger;
                dict["ButtonBorderBrush"] = danger;
                dict["ButtonBorderBrushPointerOver"] = danger;
                dict["ButtonBorderBrushPressed"] = danger;
                dict["ButtonBackground"] = palette["ShrutiCardBrush"];
                dict["ButtonBackgroundPointerOver"] = palette["ShrutiPageBrush"];
                dict["ButtonBackgroundPressed"] = palette["ShrutiSunkenBrush"];
            }
            else
            {
                var accent = palette["ShrutiAccentBrush"];
                var hover = palette["ShrutiAccentHoverBrush"];
                var pressed = palette["ShrutiAccentPressedBrush"];
                var foreground = palette["ShrutiAccentForegroundBrush"];
                dict["ButtonBorderBrush"] = palette["ShrutiDialogInputBorderBrush"];
                dict["AccentButtonBackground"] = accent;
                dict["AccentButtonBackgroundDisabled"] = palette["AccentFillColorDisabledBrush"];
                dict["AccentButtonBorderBrushDisabled"] = lookupKey == "Dark"
                    ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 66, 61, 55))
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 207, 200, 190));
                dict["AccentButtonForegroundDisabled"] = palette["TextOnAccentFillColorDisabledBrush"];
                dict["AccentButtonBackgroundPointerOver"] = hover;
                dict["AccentButtonBackgroundPressed"] = pressed;
                dict["AccentButtonForeground"] = foreground;
                dict["AccentButtonForegroundPointerOver"] = foreground;
                dict["AccentButtonForegroundPressed"] = foreground;
            }
            dialog.Resources.ThemeDictionaries[theme] = dict;
        }
        // The Windows templates supply their own system brushes in contrast themes.
        dialog.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();

        string activeKey = dialog.RequestedTheme == ElementTheme.Light ? "Light" : "Dark";
        var activePalette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[activeKey];
        dialog.Background = (Brush)activePalette["ShrutiDialogSurfaceBrush"];
        dialog.BorderBrush = (Brush)activePalette["ShrutiDialogBorderBrush"];

        dialog.Opened += (_, _) =>
        {
            var currentPalette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[
                dialog.ActualTheme == ElementTheme.Light ? "Light" : "Dark"];
            var surfaceBrush = (Brush)currentPalette["ShrutiDialogSurfaceBrush"];
            var borderBrush = (Brush)currentPalette["ShrutiDialogBorderBrush"];
            var smokeBrush = (Brush)currentPalette["ShrutiDialogSmokeBrush"];
            var separatorBrush = (Brush)currentPalette["ShrutiDialogSeparatorBrush"];

            DependencyObject popupRoot = VisualTreeHelper.GetChildrenCount(dialog) > 0
                ? dialog
                : VisualTreeHelper.GetOpenPopupsForXamlRoot(dialog.XamlRoot)
                    .Select(p => p.Child)
                    .FirstOrDefault(c => c is not null && FindDescendantByName(c, "BackgroundElement") is not null)
                  ?? (DependencyObject)dialog;

            if (FindDescendantByName(popupRoot, "BackgroundElement") is Border bgElement)
            {
                bgElement.Background = surfaceBrush;
                bgElement.BorderBrush = borderBrush;
            }
            if (FindDescendantByName(popupRoot, "DialogSpace") is Grid dialogSpace)
            {
                dialogSpace.Background = surfaceBrush;
            }
            if (FindDescendantByName(popupRoot, "CommandSpace") is FrameworkElement commandSpaceEl)
            {
                if (commandSpaceEl is Grid commandSpaceGrid)
                {
                    commandSpaceGrid.Background = surfaceBrush;
                    if (VisualTreeHelper.GetParent(commandSpaceGrid) is Border commandBorder)
                    {
                        commandBorder.Background = surfaceBrush;
                        commandBorder.BorderBrush = separatorBrush;
                    }
                }
                else if (commandSpaceEl is Border commandSpaceBorder)
                {
                    commandSpaceBorder.Background = surfaceBrush;
                    commandSpaceBorder.BorderBrush = separatorBrush;
                }
            }
            if (FindDescendantByName(popupRoot, "SmokeLayerBackground") is Border smoke)
            {
                smoke.Background = smokeBrush;
            }
            else if (FindDescendantByName(popupRoot, "LayoutRoot") is Grid layoutRoot)
            {
                layoutRoot.Background = smokeBrush;
            }
        };
    }

    private static DependencyObject? FindDescendantByName(DependencyObject root, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            DependencyObject? nested = FindDescendantByName(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    protected async Task EditAsync(string title, StackPanel fields, string language, StackPanel entries, Guid id, Func<string, Task> save, params TextBox[] required)
    {
        var current = Text(DisplayLanguage(language), 14);
        current.FontWeight = FontWeights.SemiBold;
        current.Name = "EditorCurrentLanguage";
        var change = new Button { Name = "ChangeEditorLanguage", Content = "Change language" };
        var languageHeading = Secondary("Language", 12.5);
        var languageLabel = new StackPanel { Spacing = 2, Children = { languageHeading, current } };
        fields.Children.Add(Row(languageLabel, change));
        var error = Text("", 13);
        error.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        fields.Children.Add(error);
        var viewport = new ScrollViewer { Name = "EditorFields", Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var host = new Grid { Children = { viewport } };
        double formHeight = 0;
        void FitEditor(XamlRoot root, XamlRootChangedEventArgs? args)
        {
            host.Width = Math.Clamp(root.Size.Width - 96, 0, 480);
            viewport.MaxHeight = Math.Clamp(root.Size.Height - 200, 96, 480);
            if (!double.IsNaN(host.Height)) host.Height = Math.Min(formHeight, viewport.MaxHeight);
        }
        FitEditor(XamlRoot, null);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = host,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        ApplyDialogAccent(dialog);
        dialog.Resources["ContentDialogMinWidth"] = Math.Clamp(XamlRoot.Size.Width - 48, 0, 528);
        var picker = new EditorLanguagePicker();
        host.Children.Add(picker);
        void ClosePicker(string? selected)
        {
            if (selected is not null)
            {
                language = selected;
                current.Text = DisplayLanguage(language);
            }
            picker.Visibility = Visibility.Collapsed;
            viewport.Visibility = Visibility.Visible;
            host.Height = double.NaN;
            dialog.Title = title;
            dialog.PrimaryButtonText = "Save";
            dialog.CloseButtonText = "Cancel";
            Validate();
            change.Focus(FocusState.Keyboard);
        }
        change.Click += (_, _) =>
        {
            formHeight = viewport.ActualHeight;
            host.Height = formHeight;
            viewport.Visibility = Visibility.Collapsed;
            picker.Visibility = Visibility.Visible;
            dialog.Title = "Choose language";
            dialog.PrimaryButtonText = "Use language";
            dialog.CloseButtonText = "Back";
            picker.Open(language);
            Validate();
        };
        void Validate() => dialog.IsPrimaryButtonEnabled = picker.Visibility == Visibility.Visible
            ? picker.PendingCode.Length is > 0 and <= 32
            : language.Length is > 0 and <= 32 && required.All(box =>
                box.Visibility == Visibility.Collapsed || !string.IsNullOrWhiteSpace(box.Text));
        picker.CodeChanged += Validate;
        picker.Done += ClosePicker;
        foreach (var box in required)
        {
            box.TextChanged += (_, _) => Validate();
            box.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Validate());
        }
        Validate();
        dialog.Opened += async (_, _) =>
        {
            required[0].Focus(FocusState.Programmatic);
            await Task.Delay(80);
            if (required[0].IsLoaded && required[0].FocusState == FocusState.Unfocused)
                required[0].Focus(FocusState.Programmatic);
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (picker.Visibility == Visibility.Visible)
            {
                args.Cancel = true;
                ClosePicker(picker.PendingCode);
                return;
            }
            var deferral = args.GetDeferral();
            try { await save(language); }
            catch
            {
                args.Cancel = true;
                error.Text = "Check the fields and try again. The phrase may already exist.";
                error.Visibility = Visibility.Visible;
            }
            finally { deferral.Complete(); }
        };
        dialog.Closing += (_, args) =>
        {
            if (picker.Visibility != Visibility.Visible || args.Result != ContentDialogResult.None) return;
            args.Cancel = true;
            ClosePicker(null);
        };
        var owner = XamlRoot;
        owner.Changed += FitEditor;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await RefreshAsync();
                if (XamlRoot is null || Visibility != Visibility.Visible) return;
                var row = entries.Children.OfType<Border>().FirstOrDefault(item => Equals(item.Tag, id));
                var target = row is null ? null : Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(row) as Control;
                (target ?? Actions.Children.OfType<Button>().FirstOrDefault())?.Focus(FocusState.Keyboard);
            }
        }
        finally { owner.Changed -= FitEditor; }
    }

    private sealed record LanguageChoice(string Code, string Name)
    {
        public override string ToString() => $"{Name} · {Code}";
    }

    private static readonly LanguageChoice[] Languages = CultureInfo.GetCultures(CultureTypes.AllCultures)
        .Where(c => c.Name.Length > 0)
        .Select(c => new LanguageChoice(c.Name, c.EnglishName))
        .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    protected static AutoSuggestBox LanguageField(string code, string accessibleName = "Language")
    {
        var field = new AutoSuggestBox
        {
            Header = "Language",
            PlaceholderText = "Search by name or code",
            QueryIcon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE70D", FontSize = 11 },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6)
        };
        AutomationProperties.SetName(field, accessibleName);
        foreach (string theme in new[] { "Default", "Light", "Dark" })
        {
            string lookupKey = theme == "Dark" ? "Dark" : "Light";
            var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[lookupKey];
            field.Resources.ThemeDictionaries[theme] = new ResourceDictionary
            {
                ["TextControlBackground"] = palette["ComboBoxBackground"],
                ["TextControlBackgroundPointerOver"] = palette["ShrutiHoverBrush"],
                ["TextControlBackgroundFocused"] = palette["ShrutiCardBrush"],
                ["TextControlBorderBrush"] = palette["ComboBoxBorderBrush"],
                ["TextControlBorderBrushPointerOver"] = palette["ShrutiAccentBrush"],
                ["TextControlBorderBrushFocused"] = palette["ShrutiAccentBrush"],
                ["TextControlBorderThemeThickness"] = new Thickness(1),
                ["TextControlBorderThemeThicknessFocused"] = new Thickness(1.5)
            };
        }
        void ApplyFieldTheme()
        {
            string lookupKey = field.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
            if (Application.Current.Resources.ThemeDictionaries.TryGetValue(lookupKey, out object? dict) &&
                dict is ResourceDictionary palette &&
                FindDescendantByName(field, "TextBox") is TextBox inner)
            {
                AutomationProperties.SetName(inner, accessibleName);
                inner.Background = (Brush)palette["ComboBoxBackground"];
                inner.BorderBrush = (Brush)palette["ComboBoxBorderBrush"];
                inner.CornerRadius = new CornerRadius(6);
                inner.BorderThickness = new Thickness(1);
                inner.Padding = new Thickness(11, 6, 30, 6);
                inner.TextAlignment = TextAlignment.Left;
                inner.HorizontalContentAlignment = HorizontalAlignment.Left;
                inner.VerticalContentAlignment = VerticalAlignment.Center;
            }
        }
        field.Loaded += (_, _) => ApplyFieldTheme();
        field.ActualThemeChanged += (_, _) => ApplyFieldTheme();
        AutomationProperties.SetHelpText(field, "Search or choose a language by name or code.");
        SetLanguage(field, code);
        field.TextChanged += (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            string query = field.Text.Trim();
            field.ItemsSource = FindLanguages(query);
        };
        field.QuerySubmitted += (_, args) =>
        {
            string selected = args.ChosenSuggestion is LanguageChoice choice ? choice.Code : LanguageCode(field);
            SetLanguage(field, selected);
        };
        return field;
    }

    private static LanguageChoice[] FindLanguages(string query) =>
        Languages.Where(c => c.Code.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
                    c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Code.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .Take(16).ToArray();

    private sealed class EditorLanguagePicker : Grid
    {
        private readonly TextBlock _current = Text("", 14);
        private readonly TextBox _query = new() { Name = "EditorLanguageSearch", PlaceholderText = "Search by name or enter a code" };
        private readonly ListView _results;
        private readonly Grid _resultArea = new();
        private string _original = "";

        public event Action? CodeChanged;
        public event Action<string?>? Done;
        public string PendingCode => (_results.SelectedItem as LanguageChoice)?.Code ??
            (string.IsNullOrWhiteSpace(_query.Text) ? _original : ResolveLanguageCode(_query.Text, _original));

        public EditorLanguagePicker()
        {
            Name = "EditorLanguagePicker";
            Visibility = Visibility.Collapsed;
            RowSpacing = 5;
            RowDefinitions.Add(new() { Height = GridLength.Auto });
            RowDefinitions.Add(new() { Height = GridLength.Auto });
            RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            _current.VerticalAlignment = VerticalAlignment.Center;
            _current.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetLiveSetting(_current, AutomationLiveSetting.Polite);
            var selected = new Grid { ColumnSpacing = 7 };
            selected.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            selected.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            _current.MaxLines = 1;
            _current.TextTrimming = TextTrimming.CharacterEllipsis;
            SetColumn(_current, 1);
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 13, Style = (Style)Application.Current.Resources["LibraryAccentIcon"] };
            selected.Children.Add(check);
            selected.Children.Add(_current);
            Children.Add(selected);
            AutomationProperties.SetName(_query, "Language name or code");
            SetRow(_query, 1);
            Children.Add(_query);

            var rowStyle = new Style(typeof(ListViewItem));
            rowStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 32d));
            rowStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
            _results = new ListView
            {
                Name = "EditorLanguageSuggestions",
                Style = (Style)Application.Current.Resources["LibraryLanguageResults"],
                ItemContainerStyle = rowStyle,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top
            };
            foreach (string theme in new[] { "Light", "Dark" })
            {
                var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme];
                _results.Resources.ThemeDictionaries[theme] = new ResourceDictionary
                {
                    ["ListViewItemBackgroundSelected"] = palette["ShrutiAccentBrush"],
                    ["ListViewItemBackgroundSelectedPointerOver"] = palette["ShrutiAccentHoverBrush"],
                    ["ListViewItemBackgroundSelectedPressed"] = palette["ShrutiAccentHoverBrush"],
                    ["ListViewItemForegroundSelected"] = palette["ShrutiAccentForegroundBrush"]
                };
            }
            _results.Resources.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
            SetRow(_resultArea, 2);
            _resultArea.Children.Add(_results);
            Children.Add(_resultArea);
            _resultArea.SizeChanged += (_, _) => SizeResults();
            AutomationProperties.SetName(_results, "Matching languages");
            ScrollViewer.SetVerticalScrollBarVisibility(_results, ScrollBarVisibility.Visible);
            _query.TextChanged += (_, _) => RefreshMatches();
            _results.SelectionChanged += (_, _) =>
            {
                _current.Text = $"Selected language: {DisplayLanguage(PendingCode)}";
                CodeChanged?.Invoke();
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    e.Handled = true;
                    Done?.Invoke(null);
                }
            };
            _query.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Down && _results.Items.Count > 0)
                {
                    e.Handled = true;
                    _results.SelectedIndex = 0;
                    _results.UpdateLayout();
                    (_results.ContainerFromIndex(0) as ListViewItem)?.Focus(FocusState.Keyboard);
                }
                else if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    string code = PendingCode;
                    if (code.Length is > 0 and <= 32) Done?.Invoke(code);
                }
            };
            _results.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter && _results.SelectedItem is LanguageChoice choice)
                {
                    e.Handled = true;
                    Done?.Invoke(choice.Code);
                }
            };
        }

        public void Open(string code)
        {
            _original = code;
            _current.Text = $"Selected language: {DisplayLanguage(code)}";
            _query.Text = "";
            RefreshMatches();
            _query.Focus(FocusState.Keyboard);
        }

        private void SizeResults()
        {
            // Keep the last result wholly visible above the fixed footer.
            double available = _resultArea.ActualHeight;
            if (available < 34) return;
            int visible = Math.Min(_results.Items.Count, (int)((available - 2) / 32));
            _results.Height = 2 + 32 * visible;
        }

        private void RefreshMatches()
        {
            string query = _query.Text.Trim();
            var choices = FindLanguages(query);
            if (query.Length == 0)
            {
                var current = Languages.FirstOrDefault(c => c.Code.Equals(_original, StringComparison.OrdinalIgnoreCase))
                    ?? new LanguageChoice(_original, "Custom language");
                choices = [current, .. choices.Where(c => !c.Code.Equals(current.Code, StringComparison.OrdinalIgnoreCase)).Take(15)];
            }
            if (query.Length is > 0 and <= 32 && !choices.Any(c => c.Code.Equals(query, StringComparison.Ordinal)))
                choices = [.. choices, new LanguageChoice(query, "Use code")];
            _results.ItemsSource = choices;
            SizeResults();
            _results.SelectedIndex = choices.Length > 0 ? 0 : -1;
            CodeChanged?.Invoke();
        }
    }

    private static string DisplayLanguage(string code) =>
        Languages.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.ToString() ?? code;

    protected static void SetLanguage(AutoSuggestBox field, string code)
    {
        field.Tag = code;
        field.Text = DisplayLanguage(code);
    }

    protected static string LanguageCode(AutoSuggestBox field) => ResolveLanguageCode(field.Text, (string)field.Tag);

    private static string ResolveLanguageCode(string text, string original)
    {
        string input = text.Trim();
        if (input == DisplayLanguage(original)) return original;
        var choice = Languages.FirstOrDefault(c => c.ToString().Equals(input, StringComparison.OrdinalIgnoreCase) ||
            c.Name.Equals(input, StringComparison.OrdinalIgnoreCase));
        return choice?.Code ?? input;
    }

    protected static string LanguageName(string code) =>
        Languages.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Name ?? code;

    protected static TextBox Field(string label, string value = "", int maximum = 256, bool multiline = false) => new()
    {
        Header = label,
        AcceptsReturn = multiline,
        Text = value,
        MaxLength = maximum,
        TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        MinWidth = 280,
        MinHeight = multiline ? 94 : 32,
        MaxHeight = multiline ? 200 : 90
    };
    protected static void Copy(string text)
    {
        var package = new DataPackage(); package.SetText(text); Clipboard.SetContent(package);
    }
}
