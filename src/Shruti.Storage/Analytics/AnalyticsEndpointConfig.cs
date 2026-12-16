using System.Reflection;

namespace Shruti.Storage.Analytics;

public sealed record AnalyticsEndpointConfig(string Host, string Token)
{
    public const string DefaultHost = "https://t.divyang.dev";
    public const string TokenEnvironmentVariable = "SHRUTI_POSTHOG_TOKEN";
    public const string HostEnvironmentVariable = "SHRUTI_POSTHOG_HOST";
    public const string TokenMetadataKey = "ShrutiPostHogToken";
    public const string LegacyTokenMetadataKey = "PostHogProjectToken";
    public const string HostMetadataKey = "ShrutiPostHogHost";

    public Uri CaptureUri => new($"{Host.TrimEnd('/')}/i/v0/e/");

    public static bool IsValidToken(string? token)
    {
        return !string.IsNullOrWhiteSpace(token) &&
            token.StartsWith("phc_", StringComparison.Ordinal) &&
            token.Length > 4;
    }

    public static AnalyticsEndpointConfig? ResolveFromAssembly(
        Assembly assembly,
        bool allowRuntimeEnvironment,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        string? compiledToken = null;
        string? legacyToken = null;
        string? compiledHost = null;

        foreach (AssemblyMetadataAttribute metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(metadata.Key, TokenMetadataKey, StringComparison.Ordinal))
            {
                compiledToken = metadata.Value;
            }
            else if (string.Equals(metadata.Key, LegacyTokenMetadataKey, StringComparison.Ordinal))
            {
                legacyToken = metadata.Value;
            }
            else if (string.Equals(metadata.Key, HostMetadataKey, StringComparison.Ordinal))
            {
                compiledHost = metadata.Value;
            }
        }

        return Resolve(compiledToken ?? legacyToken, compiledHost, allowRuntimeEnvironment, getEnvironmentVariable);
    }

    public static AnalyticsEndpointConfig? Resolve(
        string? compiledToken,
        string? compiledHost,
        bool allowRuntimeEnvironment,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        Func<string, string?> readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? token = ResolveToken(compiledToken, allowRuntimeEnvironment, readEnv);
        if (!IsValidToken(token))
        {
            return null;
        }

        string host = ResolveHost(compiledHost, allowRuntimeEnvironment, readEnv);
        if (!Uri.TryCreate($"{host}/i/v0/e/", UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return null;
        }

        return new AnalyticsEndpointConfig(host, token!);
    }

    private static string? ResolveToken(
        string? compiledToken,
        bool allowRuntimeEnvironment,
        Func<string, string?> readEnv)
    {
        string? trimmedCompiled = compiledToken?.Trim();
        if (!string.IsNullOrEmpty(trimmedCompiled))
        {
            return trimmedCompiled;
        }

        if (allowRuntimeEnvironment)
        {
            string? runtimeToken = readEnv(TokenEnvironmentVariable)?.Trim();
            if (!string.IsNullOrEmpty(runtimeToken))
            {
                return runtimeToken;
            }
        }

        return null;
    }

    private static string ResolveHost(
        string? compiledHost,
        bool allowRuntimeEnvironment,
        Func<string, string?> readEnv)
    {
        if (allowRuntimeEnvironment)
        {
            string? runtimeHost = NormalizeHost(readEnv(HostEnvironmentVariable));
            if (!string.IsNullOrEmpty(runtimeHost))
            {
                return runtimeHost;
            }
        }

        string? normalizedCompiled = NormalizeHost(compiledHost);
        if (!string.IsNullOrEmpty(normalizedCompiled))
        {
            return normalizedCompiled;
        }

        return DefaultHost;
    }

    private static string? NormalizeHost(string? host)
    {
        string? trimmed = host?.Trim().TrimEnd('/');
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
