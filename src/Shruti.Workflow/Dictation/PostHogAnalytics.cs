using System.Net.Http.Json;
using Shruti.Core.Dictation;

namespace Shruti.Workflow.Dictation;

public sealed class PostHogAnalytics(
    HttpClient client,
    string? projectToken,
    Version appVersion,
    string? host = null)
{
    public const string DefaultHost = "https://t.divyang.dev";

    private readonly string _captureUrl =
        $"{(string.IsNullOrWhiteSpace(host) ? DefaultHost : host.Trim().TrimEnd('/'))}/i/v0/e/";
    private readonly object _sync = new();
    private CancellationTokenSource? _consent;
    private int _activeSends;

    public bool IsConfigured { get; } = projectToken?.StartsWith("phc_", StringComparison.Ordinal) == true &&
        projectToken.Length > 4;

    public void SetEnabled(bool enabled)
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            if (enabled && IsConfigured)
            {
                _consent ??= new CancellationTokenSource();
                return;
            }
            previous = _consent;
            _consent = null;
        }
        previous?.Cancel();
        previous?.Dispose();
    }

    // A run started before opt-in, or spanning an opt-out, never becomes eligible later.
    public CancellationToken BeginDictation()
    {
        lock (_sync) return _consent?.Token ?? new CancellationToken(canceled: true);
    }

    public async Task ReportAsync(CancellationToken consent, DictationRunOutcome outcome, DictationInsertionMode mode)
    {
        lock (_sync)
        {
            if (_consent is null || _consent.Token != consent || _activeSends >= 4) return;
            _activeSends++;
        }
        try
        {
            string label = outcome switch
            {
                DictationRunOutcome.Inserted => "inserted",
                DictationRunOutcome.PreviewRequired when mode == DictationInsertionMode.PreviewFirst => "preview_requested",
                DictationRunOutcome.PreviewRequired => "preview_fallback",
                DictationRunOutcome.CopyOnly => "copy_only",
                DictationRunOutcome.NoSpeech => "no_speech",
                DictationRunOutcome.Cancelled => "cancelled",
                DictationRunOutcome.Failed => "failed",
                _ => throw new ArgumentOutOfRangeException(nameof(outcome))
            };
            var payload = new
            {
                api_key = projectToken,
                @event = "dictation_finished",
                distinct_id = Guid.NewGuid().ToString("D"),
                properties = new Dictionary<string, object>
                {
                    ["app"] = "shruti",
                    ["app_version"] = appVersion.ToString(),
                    ["outcome"] = label,
                    ["$process_person_profile"] = false,
                    ["$geoip_disable"] = true
                }
            };
            using var response = await client.PostAsJsonAsync(_captureUrl, payload, consent)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (consent.IsCancellationRequested) { }
        finally
        {
            lock (_sync) _activeSends--;
        }
    }
}
