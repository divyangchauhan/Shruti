using System.Text.Json;
using Shruti.Core.TranscriptQuality;
using Shruti.Models;
using Shruti.TranscriptQuality;
using Xunit;

namespace Shruti.Tests;

public sealed class LocalCleanupModelTests
{
    [Theory]
    [InlineData("utter-mini-v1-q4_0.gguf", "utter-mini-v1-q4_0.gguf", LocalCleanupProtocol.Utter, 5)]
    [InlineData("UTTER-MINI-V1-Q4_0.GGUF", "utter-mini-v1-q4_0.gguf", LocalCleanupProtocol.Utter, 5)]
    [InlineData("utter-quality-v2-q4_0.gguf", "utter-quality-v2-q4_0.gguf", LocalCleanupProtocol.Utter, 30)]
    [InlineData("whispernow-qwen3.5-4b-q8_0.gguf", "whispernow-qwen3.5-4b-q8_0.gguf", LocalCleanupProtocol.WhisperNow, 30)]
    [InlineData("qwen3.5-2b-q4_k_m.gguf", "qwen3.5-2b-q4_k_m.gguf", LocalCleanupProtocol.QwenJson, 5)]
    [InlineData("legacy.gguf", "qwen3.5-2b-q4_k_m.gguf", LocalCleanupProtocol.QwenJson, 5)]
    public void SavedPathSelectsTheModelProtocol(string filename, string expectedFileName, LocalCleanupProtocol protocol, int timeoutSeconds)
    {
        var model = LocalCleanupModel.FromPath(Path.Combine("Cleanup", filename));
        Assert.Equal(expectedFileName, model.FileName);
        Assert.Equal(protocol, model.Protocol);
        Assert.Equal(TimeSpan.FromSeconds(timeoutSeconds), model.GetRefinementTimeout(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void UtterUsesTheLiteralTextAndQwenReadsTheTextField()
    {
        var choice = Choice("stop", """{"text":"Keep this."}""");
        Assert.Equal("""{"text":"Keep this."}""", LocalTranscriptEditor.ReadReplacement(choice, LocalCleanupProtocol.Utter));
        Assert.Equal("Keep this.", LocalTranscriptEditor.ReadReplacement(choice, LocalCleanupProtocol.QwenJson));
    }

    [Theory]
    [InlineData(LocalCleanupProtocol.Utter, "length", "Half a sentence")]
    [InlineData(LocalCleanupProtocol.Utter, "stop", "  ")]
    [InlineData(LocalCleanupProtocol.WhisperNow, "length", "Half a sentence")]
    [InlineData(LocalCleanupProtocol.WhisperNow, "stop", "  ")]
    public void IncompletePlainTextOutputCannotBecomeAProposedEdit(LocalCleanupProtocol protocol, string reason, string content)
    {
        Assert.Throws<InvalidDataException>(() => LocalTranscriptEditor.ReadReplacement(Choice(reason, content), protocol));
    }

    [Fact]
    public async Task UtterQualityUsesTheNativePromptAndRelevantDictionaryTerms()
    {
        using var editor = new LocalTranscriptEditor();
        using var request = editor.CreateRequestContent("Send this to Ana", ["Ana", "hasta mañana", "A", "na"],
            TranscriptAppCategory.Other, LocalCleanupModel.UtterQuality);
        using var payload = JsonDocument.Parse(await request.ReadAsStringAsync());
        var messages = payload.RootElement.GetProperty("messages");
        Assert.EndsWith("in the speaker's own words.\n", messages[0].GetProperty("content").GetString());
        Assert.Equal("Dictionary: Ana\nDictated: Send this to Ana", messages[1].GetProperty("content").GetString());
        Assert.False(payload.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public async Task WhisperNowUsesOneTranscriptMessageAndReturnsPlainText()
    {
        using var editor = new LocalTranscriptEditor();
        using var request = editor.CreateRequestContent("  Send this to Ana  ", ["Ana"],
            TranscriptAppCategory.Other, LocalCleanupModel.WhisperNow);
        using var payload = JsonDocument.Parse(await request.ReadAsStringAsync());
        var root = payload.RootElement;
        var message = Assert.Single(root.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal("Send this to Ana", message.GetProperty("content").GetString());
        Assert.False(root.TryGetProperty("response_format", out _));
        Assert.Equal(1.05, root.GetProperty("repeat_penalty").GetDouble());
        Assert.Equal(64, root.GetProperty("max_tokens").GetInt32());
        Assert.EndsWith("/model-Q8_0.gguf", LocalCleanupModel.WhisperNow.DownloadUri.AbsolutePath);
        Assert.Equal("Send this to Ana.", LocalTranscriptEditor.ReadReplacement(Choice("stop", "Send this to Ana."), LocalCleanupProtocol.WhisperNow));
        Assert.Null(LocalTranscriptEditor.ReadReplacement(Choice("stop", "EMPTY"), LocalCleanupProtocol.WhisperNow));
    }

    private static JsonElement Choice(string reason, string content) =>
        JsonSerializer.SerializeToElement(new { finish_reason = reason, message = new { content } });
}
