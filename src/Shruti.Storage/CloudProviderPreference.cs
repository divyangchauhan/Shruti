namespace Shruti.Storage;

/// <summary>
/// Non-secret endpoint overrides for a Cloud API transcription provider.
/// API keys are stored separately using Windows DPAPI encryption.
/// </summary>
public sealed record CloudProviderPreference(
    string? BaseUrlOverride = null,
    string? CustomModelId = null);

/// <summary>
/// Case-insensitive provider preference map with value-based equality so
/// <see cref="ShrutiSettings"/> record equality compares contents.
/// </summary>
public sealed class CloudProviderPreferenceMap :
    Dictionary<string, CloudProviderPreference>,
    IEquatable<CloudProviderPreferenceMap>
{
    public CloudProviderPreferenceMap()
        : base(StringComparer.OrdinalIgnoreCase)
    {
    }

    public CloudProviderPreferenceMap(IDictionary<string, CloudProviderPreference> source)
        : base(source, StringComparer.OrdinalIgnoreCase)
    {
    }

    public bool Equals(CloudProviderPreferenceMap? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || Count != other.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, CloudProviderPreference> pair in this)
        {
            if (!other.TryGetValue(pair.Key, out CloudProviderPreference? otherValue) ||
                !EqualityComparer<CloudProviderPreference>.Default.Equals(pair.Value, otherValue))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as CloudProviderPreferenceMap);

    public override int GetHashCode()
    {
        int hash = 0;
        foreach (KeyValuePair<string, CloudProviderPreference> pair in this)
        {
            hash ^= HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Key),
                pair.Value);
        }

        return hash;
    }
}
