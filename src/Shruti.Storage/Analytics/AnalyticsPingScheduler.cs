using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Shruti.Storage.Analytics;

public sealed class PostHogAnalyticsClient : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public PostHogAnalyticsClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient
            {
                Timeout = DefaultTimeout
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
    }

    public async Task<bool> SendAsync(
        AnalyticsEndpointConfig endpoint,
        JsonObject payload,
        string appVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(payload);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.CaptureUri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };

        string safeVersion = string.IsNullOrWhiteSpace(appVersion) ? "0.0.0" : appVersion.Trim();
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Shruti", safeVersion));

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

/// <summary>
/// Non-blocking scheduler that sends at most one anonymous <c>app_active</c> event per UTC day.
/// </summary>
public sealed class AnalyticsPingScheduler : IDisposable
{
    public static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultRecheckInterval = TimeSpan.FromHours(1);

    private readonly AnalyticsEndpointConfig? _endpoint;
    private readonly AnalyticsStateStore _stateStore;
    private readonly PostHogAnalyticsClient _client;
    private readonly Func<bool> _isEnabled;
    private readonly Func<AnalyticsPingMetadata> _collectMetadata;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _recheckInterval;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly CancellationTokenSource _cancellation = new();
    private int _started;
    private int _inFlight;
    private int _disposed;

    public AnalyticsPingScheduler(
        AnalyticsEndpointConfig? endpoint,
        AnalyticsStateStore stateStore,
        PostHogAnalyticsClient client,
        Func<bool> isEnabled,
        Func<AnalyticsPingMetadata> collectMetadata,
        TimeSpan? initialDelay = null,
        TimeSpan? recheckInterval = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _endpoint = endpoint;
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _collectMetadata = collectMetadata ?? throw new ArgumentNullException(nameof(collectMetadata));
        _initialDelay = initialDelay ?? DefaultInitialDelay;
        _recheckInterval = recheckInterval ?? DefaultRecheckInterval;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsConfigured => _endpoint is not null;

    public void Start()
    {
        if (_endpoint is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() => RunLoopAsync(_cancellation.Token));
    }

    public async Task<bool> TrySendPendingPingAsync(CancellationToken cancellationToken)
    {
        if (_endpoint is null || Volatile.Read(ref _disposed) != 0 || !_isEnabled())
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            AnalyticsState state = await _stateStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            AnalyticsCalendarPeriods now = AnalyticsCalendarPeriods.FromUtcTimestamp(_utcNowProvider());
            AnalyticsPingPlan? plan = AnalyticsPingPlanner.PlanPing(state, now);
            if (plan is null)
            {
                return false;
            }

            if (!_isEnabled())
            {
                return false;
            }

            AnalyticsPingMetadata metadata = _collectMetadata();
            string distinctId = PostHogPayloadBuilder.CreateRandomDistinctId();
            JsonObject payload = PostHogPayloadBuilder.BuildPayload(_endpoint.Token, distinctId, plan, metadata);

            bool accepted = await _client
                .SendAsync(_endpoint, payload, metadata.AppVersion, cancellationToken)
                .ConfigureAwait(false);
            if (!accepted)
            {
                return false;
            }

            AnalyticsState updated = AnalyticsPingPlanner.ApplyPing(state, plan);
            await _stateStore.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            // Network/IO failures are dropped without storing a backlog or surfacing errors.
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _inFlight, 0);
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_initialDelay > TimeSpan.Zero)
            {
                await Task.Delay(_initialDelay, cancellationToken).ConfigureAwait(false);
            }

            await TrySendPendingPingAsync(cancellationToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(_recheckInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await TrySendPendingPingAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
