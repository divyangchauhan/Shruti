using Shruti.Models;
using Shruti.Transcription.Abstractions;
using Shruti.Transcription.CloudApi.Adapters;

namespace Shruti.Transcription.CloudApi;

/// <summary>
/// Central registry of Cloud API speech-to-text adapters.
/// Registering a new <see cref="ICloudTranscriptionAdapter"/> automatically exposes its
/// models to the catalog, readiness checks, settings UI, and routing provider.
/// </summary>
public sealed class CloudTranscriptionAdapterRegistry
{
    private readonly Dictionary<string, ICloudTranscriptionAdapter> _adaptersByProviderId;
    private readonly Dictionary<string, (ICloudTranscriptionAdapter Adapter, CloudModelDefinition Model)> _modelsByCatalogId;

    public CloudTranscriptionAdapterRegistry(IEnumerable<ICloudTranscriptionAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        _adaptersByProviderId = new Dictionary<string, ICloudTranscriptionAdapter>(StringComparer.OrdinalIgnoreCase);
        _modelsByCatalogId = new Dictionary<string, (ICloudTranscriptionAdapter, CloudModelDefinition)>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ICloudTranscriptionAdapter>();

        foreach (ICloudTranscriptionAdapter adapter in adapters)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            string providerId = adapter.Definition.Id;
            if (string.IsNullOrWhiteSpace(providerId))
            {
                throw new ArgumentException("Cloud adapter provider ID cannot be empty.", nameof(adapters));
            }

            if (!_adaptersByProviderId.TryAdd(providerId, adapter))
            {
                throw new ArgumentException($"Duplicate cloud adapter provider ID '{providerId}'.", nameof(adapters));
            }

            foreach (CloudModelDefinition model in adapter.Definition.Models)
            {
                if (!_modelsByCatalogId.TryAdd(model.CatalogId, (adapter, model)))
                {
                    throw new ArgumentException($"Duplicate cloud catalog model ID '{model.CatalogId}'.", nameof(adapters));
                }
            }

            list.Add(adapter);
        }

        Adapters = list;
    }

    public IReadOnlyList<ICloudTranscriptionAdapter> Adapters { get; }

    public static CloudTranscriptionAdapterRegistry CreateDefault() => new(
    [
        new ElevenLabsTranscriptionAdapter(),
        OpenAiCompatibleTranscriptionAdapter.CreateOpenAi(),
        new DeepgramTranscriptionAdapter(),
        new AssemblyAiTranscriptionAdapter(),
        OpenAiCompatibleTranscriptionAdapter.CreateCustom()
    ]);

    public ICloudTranscriptionAdapter? FindByProviderId(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return null;
        }

        return _adaptersByProviderId.TryGetValue(providerId, out ICloudTranscriptionAdapter? adapter)
            ? adapter
            : null;
    }

    public bool TryResolveModel(
        string catalogModelId,
        out ICloudTranscriptionAdapter adapter,
        out CloudModelDefinition model)
    {
        if (!string.IsNullOrWhiteSpace(catalogModelId) &&
            _modelsByCatalogId.TryGetValue(catalogModelId, out var resolved))
        {
            adapter = resolved.Adapter;
            model = resolved.Model;
            return true;
        }

        adapter = null!;
        model = null!;
        return false;
    }

    public IReadOnlyList<ModelCatalogEntry> CreateModelCatalogEntries()
    {
        var entries = new List<ModelCatalogEntry>();
        foreach (ICloudTranscriptionAdapter adapter in Adapters)
        {
            foreach (CloudModelDefinition model in adapter.Definition.Models)
            {
                entries.Add(new ModelCatalogEntry(
                    Id: model.CatalogId,
                    DisplayName: model.DisplayName,
                    ProviderId: CloudApiTranscriptionProvider.ProviderId,
                    LocalFileName: $"{model.CatalogId}.cloud",
                    FileFormat: ModelFileFormat.RemoteApi,
                    LanguageHint: model.LanguageHint,
                    SizeBytes: 0,
                    DownloadUri: null,
                    Integrity: null,
                    SupportedBackends: [ComputeBackend.Cloud],
                    IsRecommended: false));
            }
        }

        return entries;
    }
}
