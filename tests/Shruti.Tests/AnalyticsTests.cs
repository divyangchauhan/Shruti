using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shruti.Platform.Windows;
using Shruti.Storage;
using Shruti.Storage.Analytics;
using Xunit;

namespace Shruti.Tests;

public sealed class AnalyticsTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(
        Path.GetTempPath(),
        "Shruti.Tests",
        $"analytics-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(1970, 1, 1, "1970-01-01", "1970-W01", "1970-01")]
    [InlineData(2000, 2, 29, "2000-02-29", "2000-W09", "2000-02")]
    [InlineData(2020, 12, 31, "2020-12-31", "2020-W53", "2020-12")]
    [InlineData(2021, 1, 1, "2021-01-01", "2020-W53", "2021-01")]
    [InlineData(2021, 1, 4, "2021-01-04", "2021-W01", "2021-01")]
    [InlineData(2024, 2, 29, "2024-02-29", "2024-W09", "2024-02")]
    [InlineData(2024, 12, 30, "2024-12-30", "2025-W01", "2024-12")]
    [InlineData(2026, 1, 1, "2026-01-01", "2026-W01", "2026-01")]
    [InlineData(2026, 12, 14, "2026-12-14", "2026-W51", "2026-12")]
    public void CalendarPeriods_ComputesExactIsoWeeksAndDates(
        int year,
        int month,
        int day,
        string expectedDay,
        string expectedWeek,
        string expectedMonth)
    {
        AnalyticsCalendarPeriods periods = PeriodsFor(year, month, day);

        Assert.Equal(expectedDay, periods.Day);
        Assert.Equal(expectedWeek, periods.Week);
        Assert.Equal(expectedMonth, periods.Month);
        Assert.True(AnalyticsCalendarPeriods.TryParseIsoDay(periods.Day, out int parsedDayNumber));
        Assert.Equal(periods.DayNumber, parsedDayNumber);
    }

    [Fact]
    public void PlanPing_ComputesExactDauWauMauRollovers()
    {
        AnalyticsState state = AnalyticsState.Empty;

        // Day 1 (Monday, 2026-12-14): first ever ping -> daily + weekly + monthly + first_seen.
        AnalyticsPingPlan? p1 = AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2026, 12, 14));
        Assert.NotNull(p1);
        Assert.True(p1.Daily);
        Assert.True(p1.Weekly);
        Assert.True(p1.Monthly);
        Assert.True(p1.FirstSeen);
        Assert.Null(p1.DaysSinceLastActive);
        state = AnalyticsPingPlanner.ApplyPing(state, p1);

        // Same UTC day again -> suppressed.
        Assert.Null(AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2026, 12, 14)));

        // Next day in the same week & month (Tuesday, 2026-12-15) -> daily only.
        AnalyticsPingPlan? p2 = AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2026, 12, 15));
        Assert.NotNull(p2);
        Assert.True(p2.Daily);
        Assert.False(p2.Weekly);
        Assert.False(p2.Monthly);
        Assert.False(p2.FirstSeen);
        Assert.Equal(1, p2.DaysSinceLastActive);
        state = AnalyticsPingPlanner.ApplyPing(state, p2);

        // Next week, still December (Monday, 2026-12-21) -> daily + weekly.
        AnalyticsPingPlan? p3 = AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2026, 12, 21));
        Assert.NotNull(p3);
        Assert.True(p3.Daily);
        Assert.True(p3.Weekly);
        Assert.False(p3.Monthly);
        Assert.False(p3.FirstSeen);
        Assert.Equal(6, p3.DaysSinceLastActive);
        state = AnalyticsPingPlanner.ApplyPing(state, p3);

        // Monday 2026-12-28 starts 2026-W53; Friday 2027-01-01 is still 2026-W53 in a new month.
        AnalyticsPingPlan? p4 = AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2026, 12, 28));
        Assert.NotNull(p4);
        Assert.True(p4.Daily);
        Assert.True(p4.Weekly);
        Assert.False(p4.Monthly);
        state = AnalyticsPingPlanner.ApplyPing(state, p4);

        AnalyticsPingPlan? p5 = AnalyticsPingPlanner.PlanPing(state, PeriodsFor(2027, 1, 1));
        Assert.NotNull(p5);
        Assert.True(p5.Daily);
        Assert.False(p5.Weekly);
        Assert.True(p5.Monthly);
        Assert.Equal(4, p5.DaysSinceLastActive);
    }

    [Fact]
    public void BuildPayload_IncludesPrivacyFlagsAndOmitsUnsetOptionals()
    {
        AnalyticsPingPlan plan = AnalyticsPingPlanner.PlanPing(AnalyticsState.Empty, PeriodsFor(2026, 12, 16))!;
        var metadata = new AnalyticsPingMetadata(
            AppVersion: "1.0.1.0",
            Channel: "store",
            Os: "win11",
            ModelId: "whisper-tiny-en",
            Backend: "gpu");

        JsonObject payload = PostHogPayloadBuilder.BuildPayload(
            "phc_test_token",
            "00000000-0000-4000-8000-000000000000",
            plan,
            metadata);

        Assert.Equal("phc_test_token", payload["api_key"]?.GetValue<string>());
        Assert.Equal("app_active", payload["event"]?.GetValue<string>());
        Assert.Equal("00000000-0000-4000-8000-000000000000", payload["distinct_id"]?.GetValue<string>());

        JsonObject props = Assert.IsType<JsonObject>(payload["properties"]);
        Assert.Equal("shruti", props["app"]?.GetValue<string>());
        Assert.Equal("1.0.1.0", props["app_version"]?.GetValue<string>());
        Assert.Equal("store", props["channel"]?.GetValue<string>());
        Assert.Equal("win11", props["os"]?.GetValue<string>());
        Assert.Equal("whisper-tiny-en", props["model_id"]?.GetValue<string>());
        Assert.Equal("gpu", props["backend"]?.GetValue<string>());
        Assert.True(props["daily"]?.GetValue<bool>());
        Assert.True(props["weekly"]?.GetValue<bool>());
        Assert.True(props["monthly"]?.GetValue<bool>());
        Assert.True(props["first_seen"]?.GetValue<bool>());
        Assert.False(props["$process_person_profile"]?.GetValue<bool>());
        Assert.True(props["$geoip_disable"]?.GetValue<bool>());
        Assert.False(props.ContainsKey("days_since_last_active"));

        JsonObject minimalPayload = PostHogPayloadBuilder.BuildPayload(
            "phc_test_token",
            "00000000-0000-4000-8000-000000000000",
            plan,
            new AnalyticsPingMetadata("1.0.1.0", "portable", "win10"));
        JsonObject minimalProps = Assert.IsType<JsonObject>(minimalPayload["properties"]);
        Assert.False(minimalProps.ContainsKey("model_id"));
        Assert.False(minimalProps.ContainsKey("backend"));
    }

    [Fact]
    public void CreateRandomDistinctId_GeneratesUniqueValidUuidV4()
    {
        string first = PostHogPayloadBuilder.CreateRandomDistinctId();
        string second = PostHogPayloadBuilder.CreateRandomDistinctId();

        Assert.Equal(36, first.Length);
        Assert.Equal(36, second.Length);
        Assert.NotEqual(first, second);
        Assert.Equal('4', first[14]);
        Assert.Contains(first[19], new[] { '8', '9', 'a', 'b' });
    }

    [Fact]
    public void EndpointConfig_RespectsBuildModeAndValidatesToken()
    {
        Func<string, string?> env = name => name switch
        {
            AnalyticsEndpointConfig.TokenEnvironmentVariable => "phc_runtime_token",
            AnalyticsEndpointConfig.HostEnvironmentVariable => "https://custom.example.com/",
            _ => null
        };

        // Release mode ignores runtime env vars.
        Assert.Null(AnalyticsEndpointConfig.Resolve(null, null, allowRuntimeEnvironment: false, env));

        // Compiled token uses default host when host is omitted.
        AnalyticsEndpointConfig? compiled = AnalyticsEndpointConfig.Resolve(
            "phc_compiled_token",
            null,
            allowRuntimeEnvironment: false,
            env);
        Assert.NotNull(compiled);
        Assert.Equal(AnalyticsEndpointConfig.DefaultHost, compiled.Host);
        Assert.Equal("phc_compiled_token", compiled.Token);
        Assert.Equal("https://t.divyang.dev/i/v0/e/", compiled.CaptureUri.ToString());

        // Debug mode allows runtime env overrides.
        AnalyticsEndpointConfig? debug = AnalyticsEndpointConfig.Resolve(
            null,
            null,
            allowRuntimeEnvironment: true,
            env);
        Assert.NotNull(debug);
        Assert.Equal("https://custom.example.com", debug.Host);
        Assert.Equal("phc_runtime_token", debug.Token);

        // Invalid token format is rejected.
        Assert.Null(AnalyticsEndpointConfig.Resolve("invalid_token", null, allowRuntimeEnvironment: false));
        Assert.Null(AnalyticsEndpointConfig.Resolve("phc_", null, allowRuntimeEnvironment: false));
    }

    [Fact]
    public void WindowsAnalyticsEnvironment_DetectsChannelsAndOsReleases()
    {
        Assert.Equal("store", WindowsAnalyticsEnvironment.DetectChannel(true, @"C:\Program Files\WindowsApps\Shruti\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", false));
        Assert.Equal("scoop", WindowsAnalyticsEnvironment.DetectChannel(false, @"C:\Users\u\scoop\apps\shruti\current\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", false));
        Assert.Equal("winget", WindowsAnalyticsEnvironment.DetectChannel(false, @"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\Shruti\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", false));
        Assert.Equal("msi", WindowsAnalyticsEnvironment.DetectChannel(false, @"C:\Users\u\AppData\Local\Shruti\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", false));
        Assert.Equal("msi", WindowsAnalyticsEnvironment.DetectChannel(false, @"D:\Apps\Shruti\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", true));
        Assert.Equal("portable", WindowsAnalyticsEnvironment.DetectChannel(false, @"D:\Portable\Shruti\Shruti.App.WinUI.exe", @"C:\Users\u\AppData\Local", false));

        Assert.Equal("win11", WindowsAnalyticsEnvironment.DetectOsFromBuildNumber("22000"));
        Assert.Equal("win11", WindowsAnalyticsEnvironment.DetectOsFromBuildNumber("26100"));
        Assert.Equal("win10", WindowsAnalyticsEnvironment.DetectOsFromBuildNumber("19045"));
        Assert.Equal("windows", WindowsAnalyticsEnvironment.DetectOsFromBuildNumber(null));
        Assert.Equal("windows", WindowsAnalyticsEnvironment.DetectOsFromBuildNumber("not-a-number"));
    }

    [Fact]
    public async Task AnalyticsStateStore_RecoversGracefullyFromCorruptFile()
    {
        var paths = new AppDataPaths(_rootPath);
        paths.EnsureCreated();
        await File.WriteAllTextAsync(paths.AnalyticsStateFilePath, "{ broken json");

        var store = new AnalyticsStateStore(paths.AnalyticsStateFilePath);
        AnalyticsState loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(AnalyticsState.Empty, loaded);

        var updated = new AnalyticsState
        {
            LastDay = "2026-12-16",
            LastWeek = "2026-W51",
            LastMonth = "2026-12"
        };
        await store.SaveAsync(updated, CancellationToken.None);
        Assert.Equal(updated, await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Scheduler_SendsOncePerUtcDayRespectsOptOutAndRetriesAfterFailure()
    {
        var paths = new AppDataPaths(_rootPath);
        var store = new AnalyticsStateStore(paths.AnalyticsStateFilePath);
        var endpoint = new AnalyticsEndpointConfig("https://t.divyang.dev", "phc_unit_test");
        var handler = new StubHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        using var client = new PostHogAnalyticsClient(httpClient);

        bool enabled = false;
        DateTimeOffset currentTime = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        using var scheduler = new AnalyticsPingScheduler(
            endpoint,
            store,
            client,
            isEnabled: () => enabled,
            collectMetadata: () => new AnalyticsPingMetadata("1.0.1.0", "portable", "win11", "whisper-tiny-en", "gpu"),
            utcNowProvider: () => currentTime);

        // Disabled -> no request sent.
        Assert.False(await scheduler.TrySendPendingPingAsync(CancellationToken.None));
        Assert.Empty(handler.Requests);
        Assert.False(File.Exists(paths.AnalyticsStateFilePath));

        // Enabled, but server fails -> no state persisted, so retry is allowed.
        enabled = true;
        handler.NextStatusCode = HttpStatusCode.InternalServerError;
        Assert.False(await scheduler.TrySendPendingPingAsync(CancellationToken.None));
        Assert.Single(handler.Requests);
        Assert.False(File.Exists(paths.AnalyticsStateFilePath));

        // Retry succeeds -> sends once, persists state, suppresses same-day repeat.
        handler.NextStatusCode = HttpStatusCode.OK;
        Assert.True(await scheduler.TrySendPendingPingAsync(CancellationToken.None));
        Assert.Equal(2, handler.Requests.Count);
        Assert.False(await scheduler.TrySendPendingPingAsync(CancellationToken.None));
        Assert.Equal(2, handler.Requests.Count);

        JsonNode? sentJson = JsonNode.Parse(handler.RequestBodies[1]);
        Assert.Equal("app_active", sentJson?["event"]?.GetValue<string>());
        Assert.Equal("shruti", sentJson?["properties"]?["app"]?.GetValue<string>());
        Assert.Equal("whisper-tiny-en", sentJson?["properties"]?["model_id"]?.GetValue<string>());
        Assert.Equal("gpu", sentJson?["properties"]?["backend"]?.GetValue<string>());
        Assert.True(sentJson?["properties"]?["first_seen"]?.GetValue<bool>());

        // Next UTC day -> sends a new ping with a fresh distinct_id and days_since_last_active = 1.
        currentTime = currentTime.AddDays(1);
        Assert.True(await scheduler.TrySendPendingPingAsync(CancellationToken.None));
        Assert.Equal(3, handler.Requests.Count);

        JsonNode? nextDayJson = JsonNode.Parse(handler.RequestBodies[2]);
        Assert.NotEqual(
            sentJson?["distinct_id"]?.GetValue<string>(),
            nextDayJson?["distinct_id"]?.GetValue<string>());
        Assert.False(nextDayJson?["properties"]?["first_seen"]?.GetValue<bool>());
        Assert.Equal(1, nextDayJson?["properties"]?["days_since_last_active"]?.GetValue<int>());
        Assert.False(nextDayJson?["properties"]?["weekly"]?.GetValue<bool>());
        Assert.False(nextDayJson?["properties"]?["monthly"]?.GetValue<bool>());
    }

    [Fact]
    public async Task Client_PostsJsonOverLoopbackHttp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<string> serverTask = Task.Run(async () =>
        {
            using TcpClient tcpClient = await listener.AcceptTcpClientAsync();
            using NetworkStream stream = tcpClient.GetStream();
            byte[] buffer = new byte[8192];
            int read = await stream.ReadAsync(buffer);
            string rawRequest = Encoding.UTF8.GetString(buffer, 0, read);

            byte[] response = Encoding.UTF8.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 15\r\nConnection: close\r\n\r\n{\"status\":\"Ok\"}");
            await stream.WriteAsync(response);
            await stream.FlushAsync();
            return rawRequest;
        });

        using var client = new PostHogAnalyticsClient();
        var endpoint = new AnalyticsEndpointConfig($"http://127.0.0.1:{port}", "phc_loopback_test");
        AnalyticsPingPlan plan = AnalyticsPingPlanner.PlanPing(AnalyticsState.Empty, PeriodsFor(2026, 12, 16))!;
        JsonObject payload = PostHogPayloadBuilder.BuildPayload(
            endpoint.Token,
            PostHogPayloadBuilder.CreateRandomDistinctId(),
            plan,
            new AnalyticsPingMetadata("1.0.1.0", "portable", "win11", "whisper-tiny-en", "cpu"));

        bool accepted = await client.SendAsync(endpoint, payload, "1.0.1.0", CancellationToken.None);
        string rawRequest = await serverTask;

        Assert.True(accepted);
        Assert.StartsWith("POST /i/v0/e/ HTTP/1.", rawRequest, StringComparison.Ordinal);
        Assert.Contains("User-Agent: Shruti/1.0.1.0", rawRequest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("application/json", rawRequest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"app\":\"shruti\"", rawRequest, StringComparison.Ordinal);
    }

    private static AnalyticsCalendarPeriods PeriodsFor(int year, int month, int day)
    {
        return AnalyticsCalendarPeriods.FromUtcTimestamp(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero));
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public HttpStatusCode NextStatusCode { get; set; } = HttpStatusCode.OK;

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> RequestBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            RequestBodies.Add(body);
            return new HttpResponseMessage(NextStatusCode);
        }
    }
}
