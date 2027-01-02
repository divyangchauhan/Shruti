using System.Threading.Channels;
using Shruti.Transcription.Abstractions;
using Xunit;

namespace Shruti.Tests;

public sealed class PhraseTranscriptionTests
{
    [Fact]
    public async Task ContinuousSpeechIsDecodedDuringCaptureAndOverlappingWordsAppearOnce()
    {
        await using var session = new Decoder("Schedule the review for next Monday.",
            "For next Monday at noon.");
        var input = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var completion = session.TranscribeStreamingAsync(input.Reader.ReadAllAsync(), default);
        input.Writer.TryWrite(Speech(19));
        await session.FirstDecode.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(completion.IsCompleted);
        input.Writer.TryWrite(Speech(2));
        input.Writer.Complete();
        var result = await completion;
        Assert.Equal("Schedule the review for next Monday at noon.", result.Text);
        Assert.Equal(TimeSpan.FromSeconds(21), result.Segments.Last().End);
        Assert.Equal(2, session.Lengths.Count);
    }

    [Fact]
    public async Task MatchingSignedDecimalKeepsItsValueAndTheFollowingPunctuation()
    {
        await using var session = new Decoder("Set the offset to -1.25.", "To -1.25, then confirm.");
        var result = await session.TranscribeStreamingAsync(Frames(Speech(21)), default);
        Assert.Equal("Set the offset to -1.25, then confirm.", result.Text);
    }

    [Theory]
    [InlineData("Please confirm the account is not", "confirm the account is active.")]
    [InlineData("The total required payment is fifteen", "total required payment is fifty dollars.")]
    [InlineData("Please transfer the funds tomorrow", "Please transfer the funds.")]
    [InlineData("Please transfer the funds", "Please transfer the funds.")]
    [InlineData("They confirmed the account is active", "not confirmed the account is active today.")]
    [InlineData("Use a value of -15", "a value of 15 today.")]
    [InlineData("Use a value of 1.25", "a value of 125 today.")]
    [InlineData("Please wait ...", "wait ... until tomorrow.")]
    [InlineData("Send the next version to everyone who volunteered to help us test the rest of the day.",
        "Version to everyone who volunteered to help us test the release on Friday afternoon.")]
    public async Task ConflictingOrIncompleteOverlapRequestsFullRecording(string left, string right)
    {
        await using var session = new Decoder(left, right);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            session.TranscribeStreamingAsync(Frames(Speech(21)), default));
    }

    [Fact]
    public async Task RepeatedWordsWithTwoPossibleAlignmentsTriggerAFullRetry()
    {
        await using var session = new Decoder("Please go now go now.", "Go now go now to the station.");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            session.TranscribeStreamingAsync(Frames(Speech(22)), default));
    }

    [Fact]
    public async Task ARealPauseKeepsIntentionalRepetitionsAndOffsetsSegmentTimes()
    {
        await using var session = new Decoder("Try again.", "Try again.");
        var result = await session.TranscribeStreamingAsync(Frames(Speech(7), new byte[32_000], Speech(2)), default);
        Assert.Equal("Try again. Try again.", result.Text);
        Assert.Equal(10 * 32000, session.Lengths.Sum());
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(result.Segments[0].End, result.Segments[1].Start);
        Assert.Equal(1, result.Segments[1].Index);
        Assert.Equal(TimeSpan.FromSeconds(10), result.Segments[1].End);
    }

    [Fact]
    public async Task UnmatchedOverlapFailsSoCoordinatorCanRetryInsteadOfInsertingSpeculativeText()
    {
        await using var session = new Decoder("There is a meeting", "Bring the notes.");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            session.TranscribeStreamingAsync(Frames(Speech(22)), default));
    }

    [Fact]
    public async Task StreamCancellationInterruptsAnIdleInputWithoutPublishingEarlierPhrases()
    {
        await using var session = new Decoder("Do not insert this.");
        var input = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        var completion = session.TranscribeStreamingAsync(input.Reader.ReadAllAsync(), default);
        input.Writer.TryWrite(Speech(7));
        input.Writer.TryWrite(new byte[32_000]);
        await session.FirstDecode.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task EmptyAndSilentFramesDoNotCreateTranscripts()
    {
        await using var session = new Decoder();
        var result = await session.TranscribeStreamingAsync(Frames([], new byte[10 * 32_000]), default);
        Assert.Empty(session.Lengths);
        Assert.Empty(result.Text);
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Frames(params byte[][] frames)
    {
        foreach (var frame in frames)
        {
            await Task.Yield();
            yield return frame;
        }
    }

    private static byte[] Speech(int seconds)
    {
        var bytes = new byte[seconds * 32_000];
        for (int i = 1; i < bytes.Length; i += 4) bytes[i] = 64;
        return bytes;
    }

    private sealed class Decoder(params string[] captions) : PcmTranscriptionSession(
        new TranscriptionSessionOptions(new TranscriptionModelDescriptor("example", "example", "example", "model",
            "en", 1, new HashSet<ComputeBackend> { ComputeBackend.Cpu }), ComputeBackend.Cpu, "en", TranscriptionMode.Balanced), null)
    {
        public List<int> Lengths { get; } = [];
        public TaskCompletionSource FirstDecode { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<TranscriptResult> DecodeAsync(ReadOnlyMemory<byte> pcmAudio, CancellationToken token)
        {
            string text = captions[Lengths.Count];
            Lengths.Add(pcmAudio.Length);
            FirstDecode.TrySetResult();
            var duration = TimeSpan.FromSeconds(pcmAudio.Length / 32000d);
            return Task.FromResult(new TranscriptResult(text, [new TranscriptSegment(0, TimeSpan.Zero, duration, text)]));
        }
    }
}
