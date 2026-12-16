using System.Net;
using System.Text.Json;
using Shruti.Core;
using Shruti.Core.Dictation;
using Shruti.Workflow.Dictation;
using Xunit;

namespace Shruti.Tests;

public sealed class PostHogAnalyticsTests
{
    [Fact]
    public async Task OnlyRunsStartedAndFinishedUnderTheSameConsentSendEvents()
    {
        var received = new List<JsonElement>();
        using var client = new HttpClient(new Handler(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://t.divyang.dev/i/v0/e/", request.RequestUri!.AbsoluteUri);
            received.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var sender = new PostHogAnalytics(client, "phc_test", new Version(1, 2, 3, 4));
        var old = sender.BeginDictation();
        sender.SetEnabled(true);
        await sender.ReportAsync(old, DictationRunOutcome.Inserted, DictationInsertionMode.AutoInsert);
        var revoked = sender.BeginDictation();
        sender.SetEnabled(false);
        sender.SetEnabled(true);
        await sender.ReportAsync(revoked, DictationRunOutcome.Failed, DictationInsertionMode.AutoInsert);
        Assert.Empty(received);

        var services = MockDictationAppServices.Create();
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture, services.Clipboard, analytics: sender);
        await controller.StartAsync(DictationInsertionMode.PreviewFirst);
        await controller.StopAsync();
        await controller.InsertPreviewAsync("private edited transcript", allowReplacingSelection: false);
        await controller.StartAsync(DictationInsertionMode.CopyOnly);
        await controller.StopAsync();
        Assert.Equal(2, received.Count);
        Assert.Equal("preview_requested", received[0].GetProperty("properties").GetProperty("outcome").GetString());
        Assert.Equal("copy_only", received[1].GetProperty("properties").GetProperty("outcome").GetString());
        Assert.NotEqual(received[0].GetProperty("distinct_id").GetString(), received[1].GetProperty("distinct_id").GetString());
        foreach (var payload in received)
        {
            Assert.Equal(new[] { "api_key", "distinct_id", "event", "properties" }, Keys(payload));
            Assert.Equal("phc_test", payload.GetProperty("api_key").GetString());
            Assert.Equal("dictation_finished", payload.GetProperty("event").GetString());
            Assert.True(Guid.TryParse(payload.GetProperty("distinct_id").GetString(), out _));
            var properties = payload.GetProperty("properties");
            Assert.Equal(new[] { "$geoip_disable", "$process_person_profile", "app", "app_version", "outcome" }, Keys(properties));
            Assert.True(properties.GetProperty("$geoip_disable").GetBoolean());
            Assert.False(properties.GetProperty("$process_person_profile").GetBoolean());
            Assert.Equal("shruti", properties.GetProperty("app").GetString());
            Assert.Equal("1.2.3.4", properties.GetProperty("app_version").GetString());
        }
    }

    [Fact]
    public async Task SlowRequestsDoNotBlockDictationAndOptOutCancelsThem()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { cancelled.SetResult(); }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var sender = new PostHogAnalytics(client, "phc_test", new Version(1, 0));
        sender.SetEnabled(true);
        var services = MockDictationAppServices.Create();
        var controller = new DictationShellController(services.Coordinator, services.AudioCapture, services.Clipboard, analytics: sender);
        await controller.StartAsync(DictationInsertionMode.AutoInsert);
        await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DictationRunOutcome.Inserted, controller.LastResult?.Outcome);
        sender.SetEnabled(false);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MissingTokenAndOfflineOperationAreSafe()
    {
        int attempts = 0;
        using var client = new HttpClient(new Handler((_, _) =>
        {
            attempts++;
            throw new HttpRequestException("Offline");
        }));
        var sender = new PostHogAnalytics(client, null, new Version(1, 0));
        sender.SetEnabled(true);
        await sender.ReportAsync(sender.BeginDictation(), DictationRunOutcome.Failed, DictationInsertionMode.AutoInsert);
        Assert.Equal(0, attempts);
        sender = new PostHogAnalytics(client, "phc_test", new Version(1, 0));
        sender.SetEnabled(true);
        await sender.ReportAsync(sender.BeginDictation(), DictationRunOutcome.Failed, DictationInsertionMode.AutoInsert);
        Assert.Equal(1, attempts);
    }

    private static string[] Keys(JsonElement value) => value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
}
