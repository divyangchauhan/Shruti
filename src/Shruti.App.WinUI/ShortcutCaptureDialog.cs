using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shruti.Core.Diagnostics;
using Shruti.Platform.Windows;

namespace Shruti.App.WinUI;

internal sealed class ShortcutCaptureDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly IntPtr _handle;
    private readonly bool _allowSingleKey;
    private readonly Func<string, Task> _save;
    private readonly StackPanel _keys = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
    private readonly Button _record = new() { Content = "Record again", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _captureBorder;
    private WindowsShortcutCapture? _capture;
    private string? _gesture;
    private bool _isOpen;

    public ShortcutCaptureDialog(Window owner, IntPtr handle, XamlRoot root, string current, bool holdToTalk, Func<string, Task> save)
    {
        _owner = owner;
        _handle = handle;
        _allowSingleKey = holdToTalk;
        _save = save;
        XamlRoot = root;
        RequestedTheme = ((FrameworkElement)owner.Content).ActualTheme;
        Title = holdToTalk ? "Hold-to-dictate shortcut" : "Press-to-toggle shortcut";
        PrimaryButtonText = "Save shortcut";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.None;
        PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
        LibraryPage.ApplyDialogAccent(this);
        Resources["ContentDialogMinWidth"] = 440d;
        IsPrimaryButtonEnabled = false;

        var body = new StackPanel { Spacing = 8, MinWidth = 340, MaxWidth = 440 };
        var currentRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        currentRow.Children.Add(new TextBlock
        {
            Text = "Current",
            FontSize = 13.5,
            Style = (Style)Application.Current.Resources["LibraryMutedText"],
            VerticalAlignment = VerticalAlignment.Center
        });
        var currentKeys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        SetKeycaps(currentKeys, current);
        currentRow.Children.Add(currentKeys);
        body.Children.Add(currentRow);

        var captureArea = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        captureArea.Children.Add(_keys);
        var statusRow = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Style = (Style)Application.Current.Resources["LibraryMutedText"];
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_record);
        captureArea.Children.Add(statusRow);

        _captureBorder = new Border
        {
            Background = ResolveBrush("ShrutiSunkenBrush"),
            BorderBrush = ResolveBrush("ShrutiBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(10),
            Child = captureArea
        };
        AutomationProperties.SetName(_captureBorder, "Shortcut capture area");
        AutomationProperties.SetLiveSetting(_captureBorder, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        body.Children.Add(_captureBorder);
        body.Children.Add(_error);
        body.Children.Add(new TextBlock
        {
            Text = holdToTalk
                ? "Press a modifier and a key, such as Ctrl\u00A0+\u00A0Shift\u00A0+\u00A0Space.\nYou can also hold Right\u00A0Ctrl by itself."
                : "Press a modifier and a key, such as Ctrl\u00A0+\u00A0Shift\u00A0+\u00A0Space.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Style = (Style)Application.Current.Resources["LibraryMutedText"]
        });
        body.Children.Add(new TextBlock
        {
            Text = "Press Esc to cancel.",
            FontSize = 12.5,
            Foreground = ResolveBrush("ShrutiTextTertiaryBrush")
        });
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetLiveSetting(_status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_record, "RecordShortcutAgain");
        _record.Click += (_, _) => StartCapture();
        Opened += (_, _) =>
        {
            _isOpen = true;
            _owner.Activated += OwnerActivated;
            StartCapture();
        };
        Closed += (_, _) =>
        {
            _isOpen = false;
            StopCapture();
            _owner.Activated -= OwnerActivated;
        };
        PrimaryButtonClick += SaveClicked;
    }

    private Brush ResolveBrush(string key)
    {
        string themeKey = RequestedTheme == ElementTheme.Dark ? "Dark" : "Light";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dict) &&
            dict is ResourceDictionary themeDict &&
            themeDict.TryGetValue(key, out object? value) &&
            value is Brush brush)
        {
            return brush;
        }
        return (Brush)Application.Current.Resources[key];
    }

    private void SetCaptureHighlight(bool listening)
    {
        _captureBorder.BorderBrush = ResolveBrush(listening ? "ShrutiAccentBrush" : "ShrutiBorderSubtleBrush");
        _captureBorder.BorderThickness = new Thickness(listening ? 1.5 : 1);
    }

    internal static void SetKeycaps(StackPanel panel, string gesture, bool emphasize = false, bool isError = false)
    {
        panel.Children.Clear();
        string themeKey = panel.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        ResourceDictionary? palette = Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dict)
            ? dict as ResourceDictionary
            : null;
        Brush bg = palette?["ShrutiSunkenBrush"] as Brush ?? (Brush)Application.Current.Resources["ShrutiSunkenBrush"];
        Brush border = isError
            ? (palette?["ShrutiDangerBrush"] as Brush ?? (Brush)Application.Current.Resources["ShrutiDangerBrush"])
            : (palette?["ShrutiBorderStrongBrush"] as Brush ?? (Brush)Application.Current.Resources["ShrutiBorderStrongBrush"]);

        foreach (string key in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            panel.Children.Add(new Border
            {
                Background = bg,
                BorderBrush = border,
                Padding = emphasize ? new Thickness(10, 4, 10, 4) : new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1, 1, 1, 2),
                Child = new TextBlock
                {
                    Text = key == "RightControl" ? "Right Ctrl" : key,
                    FontSize = emphasize ? 16 : 12.5,
                    FontWeight = FontWeights.SemiBold
                }
            });
        }
        AutomationProperties.SetName(panel, gesture.Replace("+", " + ", StringComparison.Ordinal));
    }

    private void StartCapture()
    {
        StopCapture();
        _gesture = null;
        IsPrimaryButtonEnabled = false;
        _error.IsOpen = false;
        _keys.Children.Clear();
        var prompt = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
        var keyIcon = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Glyph = "\uE765",
            FontSize = 19,
            Foreground = ResolveBrush("ShrutiLinkBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(keyIcon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        prompt.Children.Add(keyIcon);
        prompt.Children.Add(new TextBlock { Text = "Press and release your new shortcut", FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _keys.Children.Add(prompt);
        _status.Text = "Waiting for keys…";
        _status.Foreground = ResolveBrush("ShrutiTextPrimaryBrush");
        _status.Opacity = 0.82;
        _record.Visibility = Visibility.Collapsed;
        _record.IsEnabled = false;
        SetCaptureHighlight(listening: true);
        try
        {
            _capture = new WindowsShortcutCapture(_handle, _allowSingleKey);
            _capture.Changed += CaptureChanged;
        }
        catch (Exception exception)
        {
            SetCaptureHighlight(listening: false);
            ShowError(exception.Message);
            _record.Visibility = Visibility.Visible;
            _record.IsEnabled = true;
        }
    }

    private void CaptureChanged(object? sender, EventArgs args)
    {
        // Keep the native hook callback short. It only records key state.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isOpen || sender is not WindowsShortcutCapture capture || capture != _capture) return;
            WindowsShortcutRecorder recorder = capture.Recorder;
            SetKeycaps(_keys, recorder.DisplayText, emphasize: true);
            _status.Text = "Release all keys to finish.";
            if (!recorder.IsComplete) return;
            StopCapture();
            SetCaptureHighlight(listening: false);
            if (recorder.IsCancelled)
            {
                Hide();
                return;
            }
            _gesture = recorder.Gesture;
            _record.Visibility = Visibility.Visible;
            _record.IsEnabled = true;
            IsPrimaryButtonEnabled = _gesture is not null;
            _status.Text = _gesture is null ? "Try another shortcut." : "Ready to save";
            _status.Foreground = ResolveBrush("ShrutiTextSecondaryBrush");
            if (_gesture is not null) SetKeycaps(_keys, _gesture, emphasize: true);
            if (recorder.Error is not null) ShowError(recorder.Error);
        });
    }

    private void OwnerActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated || _capture is null) return;
        StopCapture();
        SetCaptureHighlight(listening: false);
        _gesture = null;
        IsPrimaryButtonEnabled = false;
        _keys.Children.Clear();
        _status.Text = "Capture paused. Select Record again to continue.";
        _record.Visibility = Visibility.Visible;
        _record.IsEnabled = true;
    }

    private void StopCapture()
    {
        if (_capture is null) return;
        _capture.Changed -= CaptureChanged;
        _capture.Dispose();
        _capture = null;
    }

    private async void SaveClicked(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_gesture is null) { args.Cancel = true; return; }
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        _record.IsEnabled = false;
        try
        {
            await _save(_gesture);
        }
        catch (Exception exception)
        {
            args.Cancel = true;
            ShowError(exception.Message);
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            _record.IsEnabled = true;
            deferral.Complete();
        }
    }

    private void ShowError(string message)
    {
        _error.Message = DiagnosticTextRedactor.Redact(message);
        _error.IsOpen = true;
    }
}
