using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shruti.Storage.Analytics;

/// <summary>
/// Persisted local UTC calendar markers (<c>Settings/analytics.json</c>).
/// Stores only coarse UTC period strings and never a user or device identifier.
/// </summary>
public sealed record AnalyticsState
{
    public static AnalyticsState Empty { get; } = new();

    [JsonPropertyName("last_day")]
    public string? LastDay { get; init; }

    [JsonPropertyName("last_week")]
    public string? LastWeek { get; init; }

    [JsonPropertyName("last_month")]
    public string? LastMonth { get; init; }
}

public sealed class AnalyticsStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;

    public AnalyticsStateStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public async Task<AnalyticsState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return AnalyticsState.Empty;
        }

        try
        {
            await using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            AnalyticsState? state = await JsonSerializer
                .DeserializeAsync<AnalyticsState>(stream, SerializerOptions, cancellationToken)
                .ConfigureAwait(false);
            return state ?? AnalyticsState.Empty;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return AnalyticsState.Empty;
        }
    }

    public async Task SaveAsync(AnalyticsState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);

        string? parentDirectory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        string temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, state, SerializerOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
