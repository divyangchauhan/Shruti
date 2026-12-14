using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shruti.Storage;
using Shruti.Transcription.CloudApi;

namespace Shruti.App.WinUI;

public sealed partial class CloudApiProvidersControl : UserControl
{
    private CloudTranscriptionAdapterRegistry? _registry;
    private ICloudApiKeyStore? _keyStore;
    private Func<IReadOnlyDictionary<string, CloudProviderPreference>>? _getPreferences;
    private Func<string, CloudProviderPreference, Task>? _savePreferenceAsync;
    private bool _isPopulating;

    public CloudApiProvidersControl() => InitializeComponent();

    public event EventHandler? ConfigurationChanged;

    internal void Configure(
        CloudTranscriptionAdapterRegistry registry,
        ICloudApiKeyStore keyStore,
        Func<IReadOnlyDictionary<string, CloudProviderPreference>> getPreferences,
        Func<string, CloudProviderPreference, Task> savePreferenceAsync)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
        _getPreferences = getPreferences ?? throw new ArgumentNullException(nameof(getPreferences));
        _savePreferenceAsync = savePreferenceAsync ?? throw new ArgumentNullException(nameof(savePreferenceAsync));

        _isPopulating = true;
        try
        {
            ProviderComboBox.Items.Clear();
            foreach (ICloudTranscriptionAdapter adapter in _registry.Adapters)
            {
                ProviderComboBox.Items.Add(new ComboBoxItem
                {
                    Content = adapter.Definition.DisplayName,
                    Tag = adapter.Definition.Id
                });
            }

            if (ProviderComboBox.Items.Count > 0)
            {
                ProviderComboBox.SelectedIndex = 0;
            }
        }
        finally
        {
            _isPopulating = false;
        }

        LoadSelectedProviderFields();
    }

    internal void SelectProvider(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return;
        }

        for (int index = 0; index < ProviderComboBox.Items.Count; index++)
        {
            if (ProviderComboBox.Items[index] is ComboBoxItem { Tag: string tag } &&
                string.Equals(tag, providerId, StringComparison.OrdinalIgnoreCase))
            {
                ProviderComboBox.SelectedIndex = index;
                return;
            }
        }
    }

    private void ProviderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_isPopulating)
        {
            StatusText.Text = string.Empty;
            LoadSelectedProviderFields();
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs args)
    {
        CloudProviderDefinition? provider = GetSelectedProvider();
        if (provider is null || _keyStore is null || _savePreferenceAsync is null)
        {
            return;
        }

        string baseUrl = BaseUrlBox.Text.Trim();
        if (!string.IsNullOrEmpty(baseUrl) &&
            (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? parsed) ||
             (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)))
        {
            StatusText.Text = "Base URL must be a valid http:// or https:// URL.";
            return;
        }

        string enteredKey = ApiKeyBox.Password.Trim();
        if (!string.IsNullOrEmpty(enteredKey))
        {
            _keyStore.SetApiKey(provider.Id, enteredKey);
            ApiKeyBox.Password = string.Empty;
        }

        string customModelId = CustomModelIdBox.Text.Trim();
        var preference = new CloudProviderPreference(
            BaseUrlOverride: string.IsNullOrEmpty(baseUrl) ? null : baseUrl,
            CustomModelId: string.IsNullOrEmpty(customModelId) ? null : customModelId);

        await _savePreferenceAsync(provider.Id, preference);
        UpdateKeyStatus(provider);
        StatusText.Text = $"Saved {provider.DisplayName} configuration. Select a {provider.DisplayName} model above to use it.";
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearKeyButton_Click(object sender, RoutedEventArgs args)
    {
        CloudProviderDefinition? provider = GetSelectedProvider();
        if (provider is null || _keyStore is null)
        {
            return;
        }

        _keyStore.DeleteApiKey(provider.Id);
        ApiKeyBox.Password = string.Empty;
        UpdateKeyStatus(provider);
        StatusText.Text = $"Removed saved API key for {provider.DisplayName}.";
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    private CloudProviderDefinition? GetSelectedProvider()
    {
        if (_registry is null || ProviderComboBox.SelectedItem is not ComboBoxItem { Tag: string providerId })
        {
            return null;
        }

        return _registry.FindByProviderId(providerId)?.Definition;
    }

    private void LoadSelectedProviderFields()
    {
        CloudProviderDefinition? provider = GetSelectedProvider();
        if (provider is null)
        {
            return;
        }

        ApiKeyBox.Password = string.Empty;
        ApiKeyBox.PlaceholderText = provider.ApiKeyHint ?? "Enter API key";

        IReadOnlyDictionary<string, CloudProviderPreference>? prefs = _getPreferences?.Invoke();
        CloudProviderPreference? pref = prefs is not null && prefs.TryGetValue(provider.Id, out CloudProviderPreference? found)
            ? found
            : null;

        BaseUrlBox.IsEnabled = provider.SupportsCustomBaseUrl;
        BaseUrlBox.PlaceholderText = provider.DefaultBaseUrl;
        BaseUrlBox.Text = pref?.BaseUrlOverride ?? string.Empty;

        CustomModelIdBox.IsEnabled = provider.SupportsCustomModelId;
        CustomModelIdBox.PlaceholderText = provider.Models.Count > 0
            ? $"Default: {provider.Models[0].RemoteModelId}"
            : "Model ID";
        CustomModelIdBox.Text = pref?.CustomModelId ?? string.Empty;

        UpdateKeyStatus(provider);
    }

    private void UpdateKeyStatus(CloudProviderDefinition provider)
    {
        bool hasKey = _keyStore?.HasApiKey(provider.Id) ?? false;
        ClearKeyButton.IsEnabled = hasKey;
        KeyStatusText.Text = hasKey
            ? "API key saved"
            : provider.RequiresApiKey
                ? "API key required"
                : "API key optional";
    }
}
