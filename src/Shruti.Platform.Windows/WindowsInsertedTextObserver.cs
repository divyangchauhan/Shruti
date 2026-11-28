using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Shruti.Core.Platform;
using static System.Windows.Automation.Text.TextPatternRangeEndpoint;

namespace Shruti.Platform.Windows;

public static class WindowsInsertedTextObserver
{
    private const int MaxTextLength = 4096;
    private const int GuardLength = 24;

    // UI Automation subscriptions and reads run on a worker thread, away from WinUI.
    public static void Observe(FocusTarget target, int[] runtimeId, string inserted, TimeSpan duration,
        Action<string?> onChange, CancellationToken cancellationToken)
    {
        if (target.IsElevated || WindowsTextContextReader.IsExcluded(target) ||
            inserted.Length is 0 or > MaxTextLength || cancellationToken.IsCancellationRequested) return;

        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null || !runtimeId.SequenceEqual(element.GetRuntimeId())) return;
            var pattern = WindowsTextContextReader.GetSafeTextPattern(target, element);
            if (pattern is null) return;
            var span = InsertedSpan.TryCapture(pattern, inserted);
            if (span is null) return;

            var timer = Stopwatch.StartNew();
            int focusLost = 0;
            long lastEdit = 0;
            AutomationFocusChangedEventHandler focusHandler = (sender, _) =>
            {
                if (!element.Equals(sender)) Interlocked.Exchange(ref focusLost, 1);
            };
            AutomationEventHandler textHandler = (_, _) => Interlocked.Exchange(ref lastEdit, Stopwatch.GetTimestamp());
            Automation.AddAutomationFocusChangedEventHandler(focusHandler);
            try
            {
                Automation.AddAutomationEventHandler(TextPattern.TextChangedEvent, element, TreeScope.Element, textHandler);
                try
                {
                    // Read once after subscribing to catch an edit made while the handlers were attached.
                    long lastRead = -1;
                    while (!cancellationToken.IsCancellationRequested && timer.Elapsed < duration &&
                           Volatile.Read(ref focusLost) == 0)
                    {
                        long current = Interlocked.Read(ref lastEdit);
                        // A single replacement can raise an event for every letter typed.
                        if (current != lastRead && (current == 0 || Stopwatch.GetElapsedTime(current).TotalMilliseconds >= 200))
                        {
                            lastRead = current;
                            if (!element.Equals(AutomationElement.FocusedElement) ||
                                WindowsTextContextReader.GetSafeTextPattern(target, element) is null) break;
                            string? edited = span.Read();
                            if (Volatile.Read(ref focusLost) != 0 || cancellationToken.IsCancellationRequested ||
                                timer.Elapsed >= duration) break;
                            onChange(edited);
                            if (edited is null) break;
                        }
                        cancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(100));
                    }
                }
                finally { Automation.RemoveAutomationEventHandler(TextPattern.TextChangedEvent, element, textHandler); }
            }
            finally { Automation.RemoveAutomationFocusChangedEventHandler(focusHandler); }
        }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Providers may destroy the element or invalidate its ranges during a text edit.
        }
    }

    private sealed record InsertedSpan(TextPattern Pattern, TextPatternRange Bounds, bool AtStart, bool AtEnd,
        string Prefix, string Suffix)
    {
        public static InsertedSpan? TryCapture(TextPattern pattern, string inserted)
        {
            var selections = pattern.GetSelection();
            if (selections.Length != 1 || selections[0].CompareEndpoints(Start, selections[0], End) != 0) return null;
            var range = selections[0].Clone();
            range.MoveEndpointByUnit(Start, TextUnit.Character, -inserted.Length);
            if (range.GetText(inserted.Length + 1) != inserted) return null;

            // Keep both endpoints outside the edited words. At document edges fetch a fresh endpoint
            // on every read, since providers differ on how a bookmark moves when typing at an edge.
            var bounds = range.Clone();
            bounds.MoveEndpointByUnit(Start, TextUnit.Character, -GuardLength);
            bounds.MoveEndpointByUnit(End, TextUnit.Character, GuardLength);
            var prefix = bounds.Clone();
            prefix.MoveEndpointByRange(End, range, Start);
            var suffix = bounds.Clone();
            suffix.MoveEndpointByRange(Start, range, End);
            var document = pattern.DocumentRange;
            var span = new InsertedSpan(pattern, bounds, bounds.CompareEndpoints(Start, document, Start) == 0,
                bounds.CompareEndpoints(End, document, End) == 0, prefix.GetText(GuardLength * 4),
                suffix.GetText(GuardLength * 4));
            return span.Read() == inserted ? span : null;
        }

        public string? Read()
        {
            var range = Bounds.Clone();
            var document = Pattern.DocumentRange;
            if (AtStart) range.MoveEndpointByRange(Start, document, Start);
            if (AtEnd) range.MoveEndpointByRange(End, document, End);
            int limit = MaxTextLength + 256 + Prefix.Length + Suffix.Length;
            string value = range.GetText(limit + 1);
            if (value.Length > limit || value.Length < Prefix.Length + Suffix.Length ||
                !value.StartsWith(Prefix, StringComparison.Ordinal) ||
                !value.EndsWith(Suffix, StringComparison.Ordinal)) return null;
            return value.Substring(Prefix.Length, value.Length - Prefix.Length - Suffix.Length);
        }
    }
}
