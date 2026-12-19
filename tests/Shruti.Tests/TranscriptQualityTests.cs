using System.Text;
using System.Windows.Automation.Text;
using Shruti.Core.Platform;
using Shruti.Core.TranscriptQuality;
using Shruti.Platform.Windows;
using Shruti.TranscriptQuality;
using Xunit;

namespace Shruti.Tests;

public sealed class TranscriptQualityTests
{
    [Fact]
    public void PreviewCorrection_OnlySuggestsOneSpellingChangeForReview()
    {
        Assert.Equal(new PreviewCorrectionSuggestion("cloud", "Claude"),
            PreviewCorrectionSuggestion.Create("Ask cloud tomorrow.", "Ask Claude tomorrow."));
        Assert.Null(PreviewCorrectionSuggestion.Create("Um send this.", "Send this."));
        Assert.Null(PreviewCorrectionSuggestion.Create("Send 42 files.", "Send 43 files."));
    }
    [Theory]
    [InlineData("hello comma world full stop new paragraph next line", "Hello, world.\n\nNext line")]
    [InlineData("Let's do coffee at two actually three.", "Let's do coffee at 3.")]
    [InlineData("numbered list one apples two oranges three pears", "1. Apples\n2. Oranges\n3. Pears")]
    [InlineData("numbered list one apples two oranges three pears four bananas", "1. Apples\n2. Oranges\n3. Pears\n4. Bananas")]
    [InlineData("I like this actually.", "I like this actually.")]
    [InlineData("We are at one with nature.", "We are at one with nature.")]
    [InlineData("hello, full stop", "Hello.")]
    public void Formatting_IsConservative(string input, string expected)
    {
        Assert.Equal(expected, DeterministicRefiner.Refine(input, [], null, TranscriptCleanupMode.Light, []));
        Assert.Equal(input, DeterministicRefiner.Refine(input, [], null, TranscriptCleanupMode.Off, []));
    }

    [Fact]
    public void Formatting_PreservesNamesQuotedCommandsAndFileNames()
    {
        Assert.Equal("OpenVINO says \"new line\" in Shruti.cs.",
            DeterministicRefiner.Refine("OpenVINO says \"new line\" in Shruti.cs.", ["OpenVINO"], null, TranscriptCleanupMode.Light, []));
        Assert.Equal("Ask Claude about OpenVINO and a dark cloud.",
            DeterministicRefiner.Refine("ask claude about openvino and a dark cloud.", ["Claude", "OpenVINO"], null, TranscriptCleanupMode.Light, []));
        Assert.Equal("Say \"openvino\" exactly.",
            DeterministicRefiner.Refine("say \"openvino\" exactly.", ["OpenVINO"], null, TranscriptCleanupMode.Light, []));
    }

    [Theory]
    [InlineData(TranscriptAppCategory.Email, "Please send the report.")]
    [InlineData(TranscriptAppCategory.Document, "Please send the report.")]
    [InlineData(TranscriptAppCategory.PersonalMessaging, "Please send the report")]
    public void Style_AddsTerminalPunctuationOnlyForStandaloneFormalText(TranscriptAppCategory category, string expected)
        => Assert.Equal(expected, DeterministicRefiner.Refine("please send the report", [],
            new("", null, "", category), TranscriptCleanupMode.Light, []));

    [Theory]
    [InlineData("We should take ", ".", "The next step.", "the next step")]
    [InlineData("Hello", "world", "Again", " again ")]
    [InlineData("Ask ", ".", "Shruti.", "Shruti")]
    [InlineData("Done. ", "", "Next", "Next")]
    [InlineData("Done.\u00A0", "", "Next", "Next")]
    [InlineData("Line\n", "", "Next", "Next")]
    [InlineData("Done", ".", ".", "")]
    [InlineData("\u200B", "", "Hello world.", "Hello world.")]
    [InlineData("\uFEFF", "", "Hello world.", "Hello world.")]
    [InlineData("\u2060", "", "Hello world.", "Hello world.")]
    [InlineData("\uFFFC", "", "Hello world.", "Hello world.")]
    [InlineData("\u0007", "", "Hello world.", "Hello world.")]
    [InlineData("", "\uFFFC", "Hello world.", "Hello world.")]
    [InlineData("", "\u200B", "Hello world.", "Hello world.")]
    [InlineData("Hello\u200B", "", "World.", " world.")]
    [InlineData("Hello \u200B", "", "World.", "world.")]
    [InlineData("Hello\uFFFC", "", "Next", "Next")]
    public void Joining_UsesCaretBoundaries(string before, string after, string input, string expected)
        => Assert.Equal(expected, DeterministicRefiner.Join(input,
            new(before, null, after, TranscriptAppCategory.Document), ["Shruti"]));

    [Fact]
    public void Style_TreatsInvisibleAndObjectReplacementContextAsEmptyDocument()
        => Assert.Equal("Please send the report.", DeterministicRefiner.Refine("please send the report", [],
            new("\u200B", null, "\uFFFC", TranscriptAppCategory.Document), TranscriptCleanupMode.Light, []));

    [Fact]
    public void Prompt_UsesPersonalTermsFirstAndNeverExceedsTokenUpperBound()
    {
        var hints = RecognitionHintBuilder.Build([new(Guid.NewGuid(), "en", "Shruti", DateTimeOffset.UtcNow)],
            new("OpenVINO", null, "Vulkan", TranscriptAppCategory.Document), [], 16);
        Assert.Equal("Shruti", hints.Terms[0]);
        Assert.True(Encoding.UTF8.GetByteCount(hints.InitialPrompt!) <= 16);
        Assert.Null(RecognitionHintBuilder.Build([], null, [], 128).InitialPrompt);
    }

    [Fact]
    public async Task ContextReader_RejectsExcludedFieldsBeforeReadingAndUnavailableAutomation()
    {
        var source = new Source(new("before", "selection", "after", TranscriptAppCategory.Document));
        var reader = new WindowsTextContextReader(source);
        Assert.Null(await reader.ReadAsync(Target("PayPal"), default));
        Assert.Null(await reader.ReadAsync(Target("Shruti.App.WinUI"), default));
        Assert.Equal(0, source.Reads);
        Assert.Equal("selection", (await reader.ReadAsync(Target("notepad"), default))!.SelectedText);
        source.Context = new(new string('a', 513), "", "", TranscriptAppCategory.Other);
        Assert.Null(await reader.ReadAsync(Target("notepad"), default));
        source.Throw = true;
        Assert.Null(await reader.ReadAsync(Target("notepad"), default));
    }

    [Fact]
    public void ContextReader_ClampsBeforeAndAfterToFocusedDocumentRange()
    {
        // Models Chromium/Electron UIA where selection ranges span the entire page tree
        // and MoveEndpointByUnit crosses out of an empty input into surrounding DOM text.
        const string page = "Previous heading\nNew thread\uFFFC\nSubmit";
        int docStart = page.IndexOf('\n', 20);
        int docEnd = docStart + 1; // empty ProseMirror-like paragraph "\n"

        var doc = new FakeTextRange(page, docStart, docEnd);
        var sel = new FakeTextRange(page, docStart, docStart);
        TranscriptContext? ctx = WindowsTextContextReader.ReadFromSelection(doc, sel, TranscriptAppCategory.Other);

        Assert.NotNull(ctx);
        Assert.Equal(string.Empty, ctx.BeforeCaret);
        Assert.Equal(string.Empty, ctx.SelectedText);
        Assert.Equal("\n", ctx.AfterCaret);
        Assert.Equal("Hello world.", DeterministicRefiner.Join("Hello world.", ctx, []));
    }

    [Fact]
    public void ContextReader_ClampsWhenCaretIsAtStartMiddleOrPastDocumentEnd()
    {
        const string page = "Sidebar\nHello world\nSubmit";
        int docStart = page.IndexOf("Hello world", StringComparison.Ordinal);
        int docEnd = docStart + "Hello world".Length;
        var doc = new FakeTextRange(page, docStart, docEnd);

        var atStart = WindowsTextContextReader.ReadFromSelection(doc, new FakeTextRange(page, docStart, docStart), TranscriptAppCategory.Document);
        Assert.Equal("", atStart!.BeforeCaret);
        Assert.Equal("Hello world", atStart.AfterCaret);

        var inMiddle = WindowsTextContextReader.ReadFromSelection(doc, new FakeTextRange(page, docStart + 5, docStart + 5), TranscriptAppCategory.Document);
        Assert.Equal("Hello", inMiddle!.BeforeCaret);
        Assert.Equal(" world", inMiddle.AfterCaret);

        // Chromium contenteditable places a collapsed end-of-field caret slightly past DocumentRange.End.
        var pastEnd = WindowsTextContextReader.ReadFromSelection(doc, new FakeTextRange(page, docEnd + 1, docEnd + 1), TranscriptAppCategory.Document);
        Assert.Equal("Hello world", pastEnd!.BeforeCaret);
        Assert.Equal("", pastEnd.AfterCaret);
        Assert.Equal(" again", DeterministicRefiner.Join("Again", pastEnd, []));

        var selected = WindowsTextContextReader.ReadFromSelection(doc, new FakeTextRange(page, docStart + 6, docEnd), TranscriptAppCategory.Document);
        Assert.Equal("Hello ", selected!.BeforeCaret);
        Assert.Equal("world", selected.SelectedText);
        Assert.Equal("", selected.AfterCaret);

        Assert.Null(WindowsTextContextReader.ReadFromSelection(doc, new FakeTextRange(page, 2, 2), TranscriptAppCategory.Document));
    }

    [Fact]
    public void ContextReader_KeepsCaretAdjacentTailWhenBeforeExceeds512CodeUnits()
    {
        // 300 "\r\n" pairs (600 UTF-16 code units, 300 logical character units) + "End. " right before caret.
        string text = string.Concat(Enumerable.Repeat("\r\n", 300)) + "End. ";
        var doc = new FakeTextRange(text, 0, text.Length, crlfAsSingleUnit: true);
        var sel = new FakeTextRange(text, text.Length, text.Length, crlfAsSingleUnit: true);

        TranscriptContext? ctx = WindowsTextContextReader.ReadFromSelection(doc, sel, TranscriptAppCategory.Document);

        Assert.NotNull(ctx);
        Assert.Equal(512, ctx.BeforeCaret!.Length);
        Assert.EndsWith("End. ", ctx.BeforeCaret);
        Assert.Equal("Next sentence.", DeterministicRefiner.Join("Next sentence.", ctx, []));
    }

    private sealed class FakeTextRange(string buffer, int start, int end, bool crlfAsSingleUnit = false)
        : WindowsTextContextReader.ITextRangeAdapter
    {
        private int _start = start;
        private int _end = end;

        public WindowsTextContextReader.ITextRangeAdapter Clone()
            => new FakeTextRange(buffer, _start, _end, crlfAsSingleUnit);

        public int CompareEndpoints(
            TextPatternRangeEndpoint endpoint,
            WindowsTextContextReader.ITextRangeAdapter targetRange,
            TextPatternRangeEndpoint targetEndpoint)
        {
            var other = (FakeTextRange)targetRange;
            int a = endpoint == TextPatternRangeEndpoint.Start ? _start : _end;
            int b = targetEndpoint == TextPatternRangeEndpoint.Start ? other._start : other._end;
            return a.CompareTo(b);
        }

        public void MoveEndpointByRange(
            TextPatternRangeEndpoint endpoint,
            WindowsTextContextReader.ITextRangeAdapter targetRange,
            TextPatternRangeEndpoint targetEndpoint)
        {
            var other = (FakeTextRange)targetRange;
            int target = targetEndpoint == TextPatternRangeEndpoint.Start ? other._start : other._end;
            if (endpoint == TextPatternRangeEndpoint.Start)
            {
                _start = target;
                if (_start > _end) _end = _start;
            }
            else
            {
                _end = target;
                if (_end < _start) _start = _end;
            }
        }

        public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
        {
            int pos = endpoint == TextPatternRangeEndpoint.Start ? _start : _end;
            int moved = 0;
            if (count > 0)
            {
                while (moved < count && pos < buffer.Length)
                {
                    pos += crlfAsSingleUnit && pos + 1 < buffer.Length && buffer[pos] == '\r' && buffer[pos + 1] == '\n' ? 2 : 1;
                    moved++;
                }
            }
            else if (count < 0)
            {
                while (moved > count && pos > 0)
                {
                    pos -= crlfAsSingleUnit && pos >= 2 && buffer[pos - 2] == '\r' && buffer[pos - 1] == '\n' ? 2 : 1;
                    moved--;
                }
            }

            if (endpoint == TextPatternRangeEndpoint.Start)
            {
                _start = pos;
                if (_start > _end) _end = _start;
            }
            else
            {
                _end = pos;
                if (_end < _start) _start = _end;
            }

            return moved;
        }

        public string GetText(int maxLength)
        {
            if (_end <= _start) return string.Empty;
            int len = _end - _start;
            if (maxLength >= 0 && len > maxLength) len = maxLength;
            return buffer.Substring(_start, len);
        }
    }

    private static FocusTarget Target(string process) => new(new IntPtr(1), -1, process, null);
    private sealed class Source(TranscriptContext? context) : IWindowsTextContextSource
    {
        public TranscriptContext? Context { get; set; } = context;
        public bool Throw { get; set; }
        public int Reads { get; private set; }
        public TranscriptContext? Read(FocusTarget target) { Reads++; if (Throw) throw new InvalidOperationException(); return Context; }
    }
}
