using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shruti.Storage;

namespace Shruti.App.WinUI;

public sealed class InsightsControl : LibraryPage
{
    private readonly TranscriptHistoryRepository _repository = new(AppDataPaths.CreateDefault());
    private readonly StackPanel _content = new() { Spacing = 16 };
    private readonly Button _refresh;
    private bool _modelInstalled;
    private int _generation;

    public event EventHandler? ModelsRequested;

    public InsightsControl() : base("Insights", "All-time totals from saved dictations on this PC", pinHeader: true)
    {
        Body.Spacing = 16;
        Body.Children.Add(_content);
        _refresh = Action("Refresh", RefreshAsync);
        var refreshIcon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE72C",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(refreshIcon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _refresh.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { refreshIcon, new TextBlock { Text = "Refresh", VerticalAlignment = VerticalAlignment.Center } }
        };
        AutomationProperties.SetName(_refresh, "Refresh");
        _refresh.Height = 34;
        _refresh.Padding = new Thickness(12, 0, 12, 0);
        Actions.Children.Add(_refresh);
        ActualThemeChanged += (_, _) => _ = RefreshAsync();
    }

    public void SetModelInstalled(bool installed)
    {
        if (_modelInstalled == installed) return;
        _modelInstalled = installed;
        if (Visibility == Visibility.Visible) _ = RefreshAsync();
    }

    private Brush ResolveBrush(string key)
    {
        string themeKey = ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dict) &&
            dict is ResourceDictionary themeDict &&
            themeDict.TryGetValue(key, out object? value) &&
            value is Brush brush)
        {
            return brush;
        }
        return (Brush)Application.Current.Resources[key];
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        int generation = ++_generation;
        var stats = await _repository.GetInsightsAsync();
        if (generation != _generation) return;
        _content.Children.Clear();
        _refresh.Visibility = stats.Dictations > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (stats.Dictations == 0)
        {
            var emptyList = new StackPanel();
            Button? openModels = null;
            string detail;
            string emptyTitle;
            if (!_modelInstalled)
            {
                emptyTitle = "Download a speech model to start";
                detail = "After your first dictation, word counts, daily activity, and top apps appear here.";
                openModels = new Button
                {
                    Content = "Open Models",
                    Style = (Style)Application.Current.Resources["LibraryPrimaryButton"]
                };
                openModels.Click += (_, _) => ModelsRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                emptyTitle = "No dictations yet";
                detail = "Dictate in any Windows app using your shortcut. Saved dictations populate your word count and daily activity.";
            }
            AddListEmpty(emptyList, "\uE9D9", emptyTitle, detail, openModels);
            var card = Card(emptyList);
            card.Padding = new Thickness(0);
            _content.Children.Add(card);
            return;
        }

        var metrics = new List<(string Value, string Label, string Caption, string? Hint)>
        {
            (stats.Words.ToString("N0"), "Words dictated", "Across saved history", "Total words across saved history"),
            (stats.Dictations.ToString("N0"), "Dictations", "All-time recordings", "Total saved dictations")
        };
        if (stats.AudioSeconds > 0 && stats.AudioSeconds < 60)
            metrics.Add((Math.Max(1, Math.Round(stats.AudioSeconds)).ToString("N0"), "Seconds dictated", "Captured speech", "Total captured speech duration"));
        else if (stats.AudioSeconds >= 60)
            metrics.Add((TimeSpan.FromSeconds(stats.AudioSeconds).TotalMinutes.ToString("N1"), "Minutes dictated", "Captured speech", "Total captured speech duration"));
        if (stats.Edits > 0)
            metrics.Add((stats.Edits.ToString("N0"), "Cleanup edits", "Individual text fixes", "Individual formatting, dictionary, and cleanup fixes applied across saved dictations"));

        var totals = new Grid { ColumnSpacing = 0, RowSpacing = 12 };
        bool? compactTotals = null;
        void ArrangeTotals(double width)
        {
            bool compact = width < 590;
            if (compactTotals == compact) return;
            compactTotals = compact;
            totals.Children.Clear();
            totals.ColumnDefinitions.Clear();
            totals.RowDefinitions.Clear();
            totals.ColumnSpacing = 0;
            totals.RowSpacing = 0;
            int columns = compact ? Math.Min(2, metrics.Count) : metrics.Count;
            for (int i = 0; i < columns; i++) totals.ColumnDefinitions.Add(new());
            for (int i = 0; i < metrics.Count; i++)
            {
                if (i % columns == 0) totals.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var metric = metrics[i];
                int rowIndex = i / columns;
                int colIndex = i % columns;
                var label = Secondary(metric.Label, compact ? 12.5 : 13);
                label.TextWrapping = TextWrapping.NoWrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var value = Heading(metric.Value, compact ? 21 : 26);
                var inner = new StackPanel
                {
                    Spacing = 2,
                    Children = { label, value }
                };
                if (!string.IsNullOrWhiteSpace(metric.Caption))
                {
                    var cap = Secondary(metric.Caption, 11.5);
                    cap.TextWrapping = TextWrapping.NoWrap;
                    cap.TextTrimming = TextTrimming.CharacterEllipsis;
                    inner.Children.Add(cap);
                }
                var cell = new Border
                {
                    BorderBrush = ResolveBrush("ShrutiBorderSubtleBrush"),
                    BorderThickness = new Thickness(colIndex > 0 ? 1 : 0, compact && rowIndex > 0 ? 1 : 0, 0, 0),
                    Padding = compact
                        ? new Thickness(colIndex > 0 ? 14 : 0, rowIndex > 0 ? 6 : 0, colIndex == 0 ? 10 : 0, rowIndex == 0 ? 6 : 0)
                        : new Thickness(colIndex > 0 ? 18 : 0, 0, 12, 0),
                    Child = inner
                };
                AutomationProperties.SetName(cell, $"{metric.Label}, {metric.Value}");
                if (!string.IsNullOrWhiteSpace(metric.Hint))
                {
                    AutomationProperties.SetHelpText(cell, metric.Hint);
                    ToolTipService.SetToolTip(cell, metric.Hint);
                }
                Grid.SetRow(cell, rowIndex);
                Grid.SetColumn(cell, colIndex);
                totals.Children.Add(cell);
            }
        }
        ArrangeTotals(_content.ActualWidth);
        totals.SizeChanged += (_, e) => ArrangeTotals(e.NewSize.Width);
        var metricsCard = Card(totals);
        metricsCard.Padding = new Thickness(18, 12, 18, 12);
        _content.Children.Add(metricsCard);

        var activity = CreateActivity(stats);
        activity.VerticalAlignment = VerticalAlignment.Stretch;
        if (stats.Apps.Count == 0)
        {
            _content.Children.Add(activity);
        }
        else
        {
            var apps = CreateApps(stats);
            apps.VerticalAlignment = VerticalAlignment.Stretch;
            var charts = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
            charts.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
            charts.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
            charts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            charts.RowDefinitions.Add(new() { Height = GridLength.Auto });
            charts.Children.Add(activity);
            charts.Children.Add(apps);
            void Arrange(double width)
            {
                bool stack = width < 660;
                Grid.SetColumnSpan(activity, stack ? 2 : 1);
                Grid.SetColumn(apps, stack ? 0 : 1);
                Grid.SetColumnSpan(apps, stack ? 2 : 1);
                Grid.SetRow(apps, stack ? 1 : 0);
            }
            Arrange(_content.ActualWidth);
            charts.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
            _content.Children.Add(charts);
        }
        var footnote = Secondary("Deleting a transcript in History updates these totals.", 12.5);
        footnote.MaxWidth = 640;
        footnote.HorizontalAlignment = HorizontalAlignment.Left;
        footnote.Margin = new Thickness(0, -4, 0, 0);
        _content.Children.Add(footnote);
    });

    private (Brush Background, Brush Foreground) HeatmapColors(int count) => count switch
    {
        1 => (ResolveBrush("ShrutiCalendarLevel1Brush"), ResolveBrush("ShrutiCalendarLowCountForeground")),
        2 => (ResolveBrush("ShrutiCalendarLevel2Brush"), ResolveBrush("ShrutiCalendarLowCountForeground")),
        _ => (ResolveBrush("ShrutiCalendarLevel3Brush"), ResolveBrush("ShrutiCalendarHighCountForeground"))
    };

    private StackPanel CreateHeatmapLegend()
    {
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        var legendLabel = Secondary("Dictations/day", 12.5);
        legendLabel.VerticalAlignment = VerticalAlignment.Center;
        legendLabel.Margin = new Thickness(0, 0, 2, 0);
        legend.Children.Add(legendLabel);
        (int Tier, string Label, string Tip)[] steps =
        [
            (0, "0", "0 dictations"),
            (1, "1", "1 dictation"),
            (2, "2", "2 dictations"),
            (3, "3+", "3 or more dictations")
        ];
        foreach (var step in steps)
        {
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(step.Tier <= 1 ? 1 : 0),
                BorderBrush = step.Tier == 0 ? ResolveBrush("ShrutiCalendarEmptyBorderBrush")
                    : step.Tier == 1 ? ResolveBrush("ShrutiCalendarLevel1BorderBrush") : null,
                Background = step.Tier == 0 ? ResolveBrush("ShrutiCalendarEmptyBrush") : HeatmapColors(step.Tier).Background
            };
            ToolTipService.SetToolTip(swatch, step.Tip);
            AutomationProperties.SetAccessibilityView(swatch, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            pair.Children.Add(swatch);
            pair.Children.Add(Secondary(step.Label, 12.5));
            legend.Children.Add(pair);
        }
        return legend;
    }

    private Border CreateActivity(TranscriptInsights stats)
    {
        var content = new Grid();
        var card = Card(content);
        card.Padding = new Thickness(18, 16, 18, 16);
        bool? compact = null;
        bool expanded = false;
        Button? range = null;
        void Render()
        {
            content.Children.Clear();
            var header = Heading(compact == true && !expanded ? "Last 7 days" : "Daily activity", 19);
            UIElement title = header;
            if (compact == true)
            {
                var icon = new FontIcon
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Glyph = expanded ? "\uE8BF" : "\uE787",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                range = new Button
                {
                    Name = "ExpandActivityCalendar",
                    Height = 32,
                    Padding = new Thickness(12, 0, 12, 0),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { icon, new TextBlock { Text = expanded ? "Show 7 days" : "Show 13 weeks", FontSize = 13, VerticalAlignment = VerticalAlignment.Center } }
                    }
                };
                AutomationProperties.SetName(range, expanded ? "Show last 7 days" : "Show 13-week activity calendar");
                range.Click += (sender, _) =>
                {
                    var focus = ((Button)sender).FocusState;
                    expanded = !expanded;
                    Render();
                    range.Focus(focus == FocusState.Unfocused ? FocusState.Programmatic : focus);
                };
                title = Row(header, range);
            }
            content.Children.Add(compact == true && !expanded
                ? ActivityWeek(stats, title)
                : ActivityCalendar(stats, compact == true ? 8 : 13, title));
        }
        void Arrange(double width)
        {
            bool narrow = _content.ActualWidth > 0 && _content.ActualWidth < 660 || width < 370;
            if (compact == narrow) return;
            compact = narrow;
            Render();
        }
        Arrange(_content.ActualWidth > 0 && _content.ActualWidth < 660 ? 300 : 400);
        content.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        return card;
    }

    private UIElement ActivityWeek(TranscriptInsights stats, UIElement title)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly start = today.AddDays(-6);
        var days = stats.Activity.Where(day => day.Date >= start && day.Date <= today).ToDictionary(day => day.Date);
        int weekTotal = days.Values.Sum(day => day.Dictations);
        var activity = new StackPanel { Spacing = 8 };
        activity.Children.Add(title);
        activity.Children.Add(Secondary($"{start:MMM d} – {today:MMM d} · {weekTotal:N0} {(weekTotal == 1 ? "dictation" : "dictations")}", 12.5));
        var week = new Grid { Name = "ActivityWeek", ColumnSpacing = 4 };
        for (int i = 0; i < 7; i++)
        {
            week.ColumnDefinitions.Add(new());
            DateOnly date = start.AddDays(i);
            bool isToday = date == today;
            int count = days.GetValueOrDefault(date)?.Dictations ?? 0;
            var day = Secondary(isToday ? "Today" : date.ToString("ddd"), 12.5);
            if (isToday)
            {
                day.FontWeight = FontWeights.SemiBold;
                day.Foreground = ResolveBrush("ShrutiTextPrimaryBrush");
            }
            day.TextAlignment = TextAlignment.Center;
            day.TextWrapping = TextWrapping.NoWrap;
            var dateNum = Secondary(date.Day.ToString(CultureInfo.CurrentCulture), 11.5);
            dateNum.TextAlignment = TextAlignment.Center;
            Border pill;
            if (count > 0)
            {
                var (bg, fg) = HeatmapColors(count);
                pill = new Border
                {
                    Background = bg,
                    BorderBrush = isToday
                        ? ResolveBrush("ShrutiTextPrimaryBrush")
                        : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(0, 4, 0, 4),
                    Child = new TextBlock
                    {
                        Text = count.ToString("N0"),
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = fg,
                        TextAlignment = TextAlignment.Center
                    }
                };
            }
            else
            {
                pill = new Border
                {
                    Background = ResolveBrush("ShrutiCalendarEmptyBrush"),
                    BorderBrush = ResolveBrush(isToday ? "ShrutiTextPrimaryBrush" : "ShrutiCalendarEmptyBorderBrush"),
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(0, 4, 0, 4),
                    Child = new TextBlock
                    {
                        Text = "0",
                        FontSize = 14,
                        Foreground = ResolveBrush("ShrutiTextTertiaryBrush"),
                        TextAlignment = TextAlignment.Center
                    }
                };
            }
            var column = new StackPanel { Spacing = 3 };
            column.Children.Add(day);
            column.Children.Add(dateNum);
            column.Children.Add(pill);
            string detail = $"{(isToday ? "Today, " : "")}{date:D}, {count} {(count == 1 ? "dictation" : "dictations")}";
            AutomationProperties.SetName(column, detail);
            ToolTipService.SetToolTip(column, detail);
            Grid.SetColumn(column, i);
            week.Children.Add(column);
        }
        activity.Children.Add(week);
        return activity;
    }

    private UIElement ActivityCalendar(TranscriptInsights stats, int weeks, UIElement title)
    {
        bool compact = weeks == 8;
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly end = today.AddDays(6 - (int)today.DayOfWeek);
        DateOnly start = end.AddDays(1 - weeks * 7);
        var days = stats.Activity.Where(a => a.Date >= start && a.Date <= today).ToDictionary(a => a.Date);

        var activity = new StackPanel { Spacing = 8 };
        string frequency = days.Count == 1 ? "1 active day" : $"{days.Count:N0} active days";
        if (compact)
        {
            activity.Children.Add(title);
            activity.Children.Add(Row(Secondary($"{frequency} · {start:MMM d} – {today:MMM d}", 12.5), CreateHeatmapLegend()));
        }
        else
        {
            activity.Children.Add(Row(title, CreateHeatmapLegend()));
            activity.Children.Add(Secondary($"Last {weeks} weeks · {frequency} · Today outlined", 12.5));
        }
        var grid = new Grid { ColumnSpacing = 4, RowSpacing = compact ? 3 : 4, Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(36) });
        grid.RowDefinitions.Add(new() { Height = new GridLength(20) });
        grid.RowDefinitions.Add(new() { Height = new GridLength(16) });
        for (int week = 0; week < weeks; week++)
        {
            grid.ColumnDefinitions.Add(new());
            var first = start.AddDays(week * 7);
            var weekStart = Secondary(first.Day.ToString(CultureInfo.CurrentCulture), 11.5);
            weekStart.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(weekStart, first.ToString("D"));
            Grid.SetColumn(weekStart, week + 1);
            Grid.SetRow(weekStart, 1);
            grid.Children.Add(weekStart);
            if ((week == 0 || first.Month != first.AddDays(-7).Month) && (week + 2 >= weeks || first.Month == first.AddDays(7).Month))
            {
                var month = Text(first.ToString("MMM"), 13);
                month.FontWeight = FontWeights.SemiBold;
                month.TextWrapping = TextWrapping.NoWrap;
                Grid.SetColumn(month, week + 1);
                Grid.SetColumnSpan(month, Math.Min(2, weeks - week));
                grid.Children.Add(month);
            }
        }
        for (int day = 0; day < 7; day++)
        {
            grid.RowDefinitions.Add(new() { Height = new GridLength(compact ? 22 : 24) });
            var label = Secondary(start.AddDays(day).ToString("ddd"), 12);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, day + 2);
            grid.Children.Add(label);
        }
        for (int i = 0; i < weeks * 7; i++)
        {
            DateOnly date = start.AddDays(i);
            if (date > today) break;
            bool isToday = date == today;
            int count = days.GetValueOrDefault(date)?.Dictations ?? 0;
            Border cell;
            if (count > 0)
            {
                var (bg, fg) = HeatmapColors(count);
                var number = new TextBlock
                {
                    Text = count.ToString("N0"),
                    Foreground = fg,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                cell = new Border
                {
                    Background = bg,
                    BorderBrush = isToday ? ResolveBrush("ShrutiTextPrimaryBrush")
                        : count == 1 ? ResolveBrush("ShrutiCalendarLevel1BorderBrush") : null,
                    BorderThickness = new Thickness(isToday ? 1.5 : count == 1 ? 1 : 0),
                    CornerRadius = new CornerRadius(4),
                    Child = number
                };
            }
            else
            {
                cell = new Border
                {
                    Style = (Style)Application.Current.Resources["LibraryChartTrack"],
                    BorderBrush = isToday ? ResolveBrush("ShrutiTextPrimaryBrush") : ResolveBrush("ShrutiCalendarEmptyBorderBrush"),
                    BorderThickness = new Thickness(isToday ? 1.5 : 1)
                };
            }
            string detail = $"{(isToday ? "Today, " : "")}{date:D}, {count} {(count == 1 ? "dictation" : "dictations")}";
            ToolTipService.SetToolTip(cell, detail);
            AutomationProperties.SetName(cell, detail);
            Grid.SetColumn(cell, i / 7 + 1);
            Grid.SetRow(cell, i % 7 + 2);
            grid.Children.Add(cell);
        }
        activity.Children.Add(grid);
        return activity;
    }

    private Border CreateApps(TranscriptInsights stats)
    {
        var layout = new Grid { RowSpacing = 12 };
        layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var apps = new StackPanel { Spacing = 8 };
        apps.Children.Add(Heading("Where you dictate", 19));
        apps.Children.Add(Secondary("Share of saved dictations by app", 12.5));
        var list = new StackPanel { Spacing = 11, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var app in stats.Apps)
        {
            var name = Text(FormatAppName(app.Name), 14);
            name.FontWeight = FontWeights.SemiBold;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.MaxLines = 1;
            double share = (double)app.Dictations / stats.Dictations;
            var count = Secondary($"{app.Dictations:N0} of {stats.Dictations:N0} · {share:P0}", 12.5);
            count.VerticalAlignment = VerticalAlignment.Center;
            var meter = new Grid { Height = 7, Margin = new Thickness(0, 4, 0, 0) };
            meter.ColumnDefinitions.Add(new() { Width = new GridLength(app.Dictations, GridUnitType.Star) });
            meter.ColumnDefinitions.Add(new() { Width = new GridLength(Math.Max(0, stats.Dictations - app.Dictations), GridUnitType.Star) });
            var track = new Border { Style = (Style)Application.Current.Resources["LibraryChartTrack"], CornerRadius = new CornerRadius(3.5) };
            Grid.SetColumnSpan(track, 2);
            meter.Children.Add(track);
            meter.Children.Add(new Border { Style = (Style)Application.Current.Resources["LibraryChartInk"] });
            AutomationProperties.SetName(meter, $"{FormatAppName(app.Name)}, {app.Dictations} of {stats.Dictations} dictations ({share:P0})");
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(Row(name, count));
            row.Children.Add(meter);
            list.Children.Add(row);
        }
        apps.Children.Add(list);
        layout.Children.Add(apps);
        var summaryFooter = new Border
        {
            BorderBrush = ResolveBrush("ShrutiBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0),
            Child = Secondary($"{stats.Apps.Count:N0} {(stats.Apps.Count == 1 ? "app" : "apps")} · Rounded to nearest whole %", 12)
        };
        Grid.SetRow(summaryFooter, 1);
        layout.Children.Add(summaryFooter);
        var card = Card(layout);
        card.Padding = new Thickness(18, 16, 18, 16);
        return card;
    }
}
