using Shruti.Transcription.Abstractions;

namespace Shruti.Transcription.CloudApi;

public sealed record CloudModelDefinition(
    string CatalogId,
    string RemoteModelId,
    string DisplayName,
    string LanguageHint = "en",
    string Description = "");

public sealed record CloudProviderDefinition(
    string Id,
    string DisplayName,
    string DefaultBaseUrl,
    bool RequiresApiKey,
    bool SupportsCustomBaseUrl,
    bool SupportsCustomModelId,
    IReadOnlyList<CloudModelDefinition> Models,
    string? ApiKeyHint = null);

public sealed record CloudProviderEndpointConfig(
    string? BaseUrlOverride = null,
    string? CustomModelId = null);

public sealed record CloudTranscriptionRequest(
    CloudProviderDefinition Provider,
    CloudModelDefinition Model,
    string EffectiveBaseUrl,
    string EffectiveModelId,
    string? ApiKey,
    string Language,
    byte[] WavAudio,
    TimeSpan AudioDuration,
    RecognitionHints? RecognitionHints);
