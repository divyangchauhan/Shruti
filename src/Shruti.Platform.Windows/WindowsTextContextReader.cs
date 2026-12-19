using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;

namespace Shruti.Platform.Windows;

public interface IWindowsTextContextSource
{
    TranscriptContext? Read(FocusTarget target);
}

public sealed class WindowsTextContextReader(IWindowsTextContextSource? source = null) : ITextContextReader
{
    private readonly IWindowsTextContextSource _source = source ?? new AutomationTextContextSource();
    public async Task<TranscriptContext?> ReadAsync(FocusTarget target, CancellationToken cancellationToken)
    {
        if (IsExcluded(target)) return null;
        try
        {
            var context = await Task.Run(() => _source.Read(target), cancellationToken)
                .WaitAsync(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
            return context is null || (context.BeforeCaret?.Length ?? 0) > 512 ||
                (context.AfterCaret?.Length ?? 0) > 512 || (context.SelectedText?.Length ?? 0) > 512 ? null : context;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    public static bool IsExcluded(FocusTarget target)
    {
        if (target.ProcessId == Environment.ProcessId || target.ProcessName.Contains("shruti", StringComparison.OrdinalIgnoreCase)) return true;
        string description = target.ProcessName + " " + target.WindowTitle;
        string[] sensitive = ["bank", "payment", "paypal", "paytm", "phonepe", "gpay", "hdfc", "icici", "netbanking", "stripe", "checkout", "upi", "yono"];
        return sensitive.Any(term => description.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    public static TranscriptAppCategory Classify(string processName) => processName.ToLowerInvariant().Replace(".exe", "") switch
    {
        "outlook" or "olk" or "gmail" => TranscriptAppCategory.Email,
        "slack" or "teams" or "ms-teams" => TranscriptAppCategory.WorkMessaging,
        "whatsapp" or "telegram" => TranscriptAppCategory.PersonalMessaging,
        "winword" or "word" or "notepad" or "notion" => TranscriptAppCategory.Document,
        _ => TranscriptAppCategory.Other
    };

    internal static TextPattern? GetSafeTextPattern(FocusTarget target, AutomationElement element)
    {
        if (element.Current.ProcessId != target.ProcessId || !element.Current.HasKeyboardFocus ||
            element.Current.IsPassword || !element.Current.IsEnabled) return null;
        if (target.AutomationElementId is { Length: > 0 } id && element.Current.AutomationId != id) return null;
        AutomationElement? ancestor = element;
        bool belongs = false;
        for (int depth = 0; ancestor is not null && depth < 32; depth++)
        {
            if (ancestor.Current.NativeWindowHandle == unchecked((int)target.WindowHandle.ToInt64())) { belongs = true; break; }
            ancestor = TreeWalker.ControlViewWalker.GetParent(ancestor);
        }
        if (!belongs) return null;
        string identity = (element.Current.AutomationId + " " + element.Current.Name).ToLowerInvariant();
        if (new[] { "address", "omnibox", "urlbar", "url bar", "search or enter", "numeric", "pin", "credit card", "otp", "cvv", "passcode", "security code", "verification code" }
            .Any(identity.Contains)) return null;
        if (element.TryGetCurrentPattern(RangeValuePattern.Pattern, out _)) return null;
        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out object patternObject) || patternObject is not TextPattern pattern) return null;
        if (pattern.SupportedTextSelection == SupportedTextSelection.None) return null;
        return pattern;
    }

    private const int MaxContextLength = 512;

    internal interface ITextRangeAdapter
    {
        ITextRangeAdapter Clone();
        int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeAdapter targetRange, TextPatternRangeEndpoint targetEndpoint);
        void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeAdapter targetRange, TextPatternRangeEndpoint targetEndpoint);
        int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count);
        string GetText(int maxLength);
    }

    internal static TranscriptContext? ReadFromSelection(
        ITextRangeAdapter document,
        ITextRangeAdapter selection,
        TranscriptAppCategory category)
    {
        if (selection.CompareEndpoints(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.Start) < 0)
            return null;

        string selected = selection.GetText(MaxContextLength + 1) ?? string.Empty;
        if (selected.Length > MaxContextLength) return null;

        // Clamp before/after ranges to the focused control's DocumentRange.
        // Chromium/Electron UIA TextPatternRanges span the whole page tree, so
        // unclamped MoveEndpointByUnit escapes an empty input into surrounding DOM chrome.
        ITextRangeAdapter before = selection.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
        if (before.CompareEndpoints(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End) > 0)
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End);

        string beforeText;
        if (before.CompareEndpoints(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.Start) <= 0)
        {
            beforeText = string.Empty;
        }
        else
        {
            before.MoveEndpointByRange(TextPatternRangeEndpoint.Start, before, TextPatternRangeEndpoint.End);
            before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -MaxContextLength);
            if (before.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start) < 0)
                before.MoveEndpointByRange(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start);
            beforeText = TakeTail(before.GetText(MaxContextLength * 2) ?? string.Empty, MaxContextLength);
        }

        ITextRangeAdapter after = selection.Clone();
        after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.End);
        if (after.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start) < 0)
            after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start);

        string afterText;
        if (after.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.End) >= 0)
        {
            afterText = string.Empty;
        }
        else
        {
            after.MoveEndpointByRange(TextPatternRangeEndpoint.End, after, TextPatternRangeEndpoint.Start);
            after.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, MaxContextLength);
            if (after.CompareEndpoints(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End) > 0)
                after.MoveEndpointByRange(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End);
            afterText = after.GetText(MaxContextLength) ?? string.Empty;
        }

        return new(beforeText, selected, afterText, category);
    }

    private static string TakeTail(string text, int maxLength)
        => text.Length <= maxLength ? text : text[^maxLength..];

    private static bool IsEmptyEditValue(AutomationElement element)
    {
        try
        {
            // Empty Chromium/Electron Edit controls with aria-label/placeholder can expose
            // placeholder/label characters or U+FFFC in DocumentRange while ValuePattern is "".
            return element.Current.ControlType == ControlType.Edit &&
                element.TryGetCurrentPattern(ValuePattern.Pattern, out object valueObject) &&
                valueObject is ValuePattern valuePattern &&
                string.IsNullOrEmpty(valuePattern.Current.Value);
        }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class UiaTextRangeAdapter(TextPatternRange range) : ITextRangeAdapter
    {
        private readonly TextPatternRange _range = range;
        public ITextRangeAdapter Clone() => new UiaTextRangeAdapter(_range.Clone());
        public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeAdapter targetRange, TextPatternRangeEndpoint targetEndpoint)
            => _range.CompareEndpoints(endpoint, ((UiaTextRangeAdapter)targetRange)._range, targetEndpoint);
        public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeAdapter targetRange, TextPatternRangeEndpoint targetEndpoint)
            => _range.MoveEndpointByRange(endpoint, ((UiaTextRangeAdapter)targetRange)._range, targetEndpoint);
        public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
            => _range.MoveEndpointByUnit(endpoint, unit, count);
        public string GetText(int maxLength) => _range.GetText(maxLength);
    }

    private sealed class AutomationTextContextSource : IWindowsTextContextSource
    {
        public TranscriptContext? Read(FocusTarget target)
        {
            try
            {
                AutomationElement element = AutomationElement.FocusedElement;
                var pattern = GetSafeTextPattern(target, element);
                if (pattern is null) return null;
                if (IsEmptyEditValue(element))
                    return new(string.Empty, string.Empty, string.Empty, Classify(target.ProcessName));
                TextPatternRange[] selections = pattern.GetSelection();
                if (selections.Length != 1) return null;
                return ReadFromSelection(
                    new UiaTextRangeAdapter(pattern.DocumentRange),
                    new UiaTextRangeAdapter(selections[0]),
                    Classify(target.ProcessName));
            }
            catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            { return null; }
        }
    }
}
