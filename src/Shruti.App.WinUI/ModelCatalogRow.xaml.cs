using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Shruti.App.WinUI;

public sealed partial class ModelCatalogRow : UserControl
{
    private readonly string _details = string.Empty;
    private bool _badgeIsWarning;
    private bool _badgeIsNeutral;
    private string? _badgeLabel;

    private (string Name, string Status, bool StatusIsWarning, string Size, string Language, string BestFor, string Format, string Supported, string Compatible, Uri? License, string? PrimaryActionLabel, Func<Task>? PrimaryAction) _processors;

    public ModelCatalogRow()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyBadgeTheme();
        ActualThemeChanged += (_, _) => ApplyBadgeTheme();
    }

    internal ModelCatalogRow(string title, string metadata, bool divider, Uri? license = null, string? summary = null) : this()
    {
        ModelTitle.Text = title;
        _details = metadata;
        Metadata.Text = metadata;
        Separator.BorderThickness = new Thickness(0, divider ? 1 : 0, 0, 0);
        if (!string.IsNullOrWhiteSpace(summary))
        {
            SummaryText.Text = summary;
            SummaryText.Visibility = Visibility.Visible;
        }
        if (license is not null)
        {
            License.NavigateUri = license;
            License.Visibility = Visibility.Visible;
            LinkDivider.Visibility = Visibility.Visible;
            AutomationProperties.SetName(License, $"{title} model license");
        }
    }

    internal void SetBadge(string? label, bool isWarning = false, bool isNeutral = false)
    {
        _badgeLabel = label;
        _badgeIsWarning = isWarning;
        _badgeIsNeutral = isNeutral;
        if (string.IsNullOrWhiteSpace(label))
        {
            StatusBadge.Visibility = Visibility.Collapsed;
            return;
        }
        StatusBadgeText.Text = label;
        StatusBadge.Visibility = Visibility.Visible;
        ApplyBadgeTheme();
    }

    private void ApplyBadgeTheme()
    {
        if (string.IsNullOrWhiteSpace(_badgeLabel)) return;
        string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dict) &&
            dict is ResourceDictionary palette)
        {
            bool isLight = ActualTheme == ElementTheme.Light;
            StatusBadge.Background = (Brush)palette[_badgeIsWarning ? "ShrutiWarningSoftBrush" : _badgeIsNeutral ? "ShrutiSunkenBrush" : "ShrutiAccentSoftBrush"];
            StatusBadge.BorderBrush = _badgeIsNeutral ? (Brush)palette["ShrutiBorderSubtleBrush"]
                : _badgeIsWarning && isLight ? (Brush)palette["ShrutiWarningBorderBrush"]
                : !_badgeIsWarning && isLight ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 209, 162, 137)) : null;
            StatusBadge.BorderThickness = new Thickness(_badgeIsNeutral || isLight ? 1 : 0);
            StatusBadgeText.Foreground = (Brush)palette[_badgeIsWarning ? "ShrutiWarningBrush" : _badgeIsNeutral ? "ShrutiTextSecondaryBrush" : "ShrutiLinkBrush"];
        }
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool stack = args.NewSize.Width < 430;
        Grid.SetColumnSpan(Description, stack ? 2 : 1);
        Grid.SetRow(RowActions, stack ? 1 : 0);
        Grid.SetColumn(RowActions, stack ? 0 : 1);
        Grid.SetColumnSpan(RowActions, stack ? 2 : 1);
        RowActions.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Layout.RowSpacing = stack ? 8 : 0;
    }

    internal void SetProcessorDetails(
        string modelName,
        string status,
        bool statusIsWarning,
        string size,
        string language,
        string bestFor,
        string format,
        string supported,
        string compatible,
        Uri? license = null,
        string? primaryActionLabel = null,
        Func<Task>? primaryAction = null)
    {
        _processors = (modelName, status, statusIsWarning, size, language, bestFor, format, supported, compatible, license, primaryActionLabel, primaryAction);
        AutomationProperties.SetName(CompatibilityButton, $"{modelName} compatibility and format details");
        CompatibilityButton.Visibility = Visibility.Visible;
        LinkDivider.Visibility = Visibility.Visible;
    }

    private async void ShowProcessorDetails_Click(object sender, RoutedEventArgs args)
    {
        var table = new StackPanel { Spacing = 0, MinWidth = 400 };
        string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[themeKey];

        void AddRowElement(string label, UIElement valueElement, bool first = false)
        {
            var grid = new Grid { Padding = new Thickness(0, 7, 0, 7), ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 0, 0),
                Style = (Style)Application.Current.Resources["LibraryMutedText"]
            });
            Grid.SetColumn((FrameworkElement)valueElement, 1);
            grid.Children.Add(valueElement);
            table.Children.Add(new Border
            {
                BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0),
                Style = (Style)Application.Current.Resources["LibrarySeparator"],
                Child = grid
            });
        }

        void AddRow(string label, string value, bool first = false, bool emphasize = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            AddRowElement(label, new TextBlock
            {
                Text = value,
                FontSize = 13.5,
                FontWeight = emphasize ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            }, first);
        }

        if (_processors.StatusIsWarning)
        {
            var badge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(-2, 0, 0, 0),
                CornerRadius = new CornerRadius(10),
                Background = (Brush)palette["ShrutiWarningSoftBrush"],
                Child = new TextBlock
                {
                    Text = _processors.Status,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)palette["ShrutiWarningBrush"]
                }
            };
            AddRowElement("Status", badge, first: true);
        }
        else
        {
            AddRow("Status", _processors.Status, first: true, emphasize: true);
        }

        bool allCompatible = string.Equals(_processors.Supported, _processors.Compatible, StringComparison.Ordinal);
        AddRow("Works on this PC", allCompatible
            ? $"Yes — {_processors.Compatible} detected"
            : _processors.Compatible, first: table.Children.Count == 0, emphasize: true);
        if (!allCompatible)
        {
            AddRow("Supported processors", _processors.Supported);
        }
        AddRow("Best for", _processors.BestFor);
        AddRow("Download size", _processors.Size);
        AddRow("Language", _processors.Language);

        if (!string.IsNullOrWhiteSpace(_processors.Format))
        {
            table.Children.Add(new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Style = (Style)Application.Current.Resources["LibrarySeparator"],
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(0, 10, 0, 2),
                Child = new TextBlock
                {
                    Text = "Technical details",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Style = (Style)Application.Current.Resources["LibraryMutedText"]
                }
            });
            AddRow("Format & runtime", _processors.Format, first: true);
        }

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(table);
        if (_processors.License is not null)
        {
            body.Children.Add(new HyperlinkButton
            {
                Content = "View model license",
                NavigateUri = _processors.License,
                Padding = new Thickness(0)
            });
        }

        bool hasPrimary = !string.IsNullOrWhiteSpace(_processors.PrimaryActionLabel) && _processors.PrimaryAction is not null;
        var dialog = new ContentDialog
        {
            Title = _processors.Name,
            Content = body,
            PrimaryButtonText = hasPrimary ? _processors.PrimaryActionLabel : string.Empty,
            CloseButtonText = "Close",
            DefaultButton = hasPrimary ? ContentDialogButton.Primary : ContentDialogButton.None,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        LibraryPage.ApplyDialogAccent(dialog);
        dialog.Resources["ContentDialogMinWidth"] = 460d;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && _processors.PrimaryAction is { } action)
        {
            await action();
        }
    }

    internal void AddAction(Button button) => RowActions.Children.Add(button);

    internal void SetState(bool installed, bool active)
    {
        InUse.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        Metadata.Text = installed && !active ? $"Installed · {_details}" : _details;
    }
}
