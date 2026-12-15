namespace Shruti.Models;

public enum OnboardingEnglishProfile
{
    Native,
    NonNative
}

public enum OnboardingNativeRegion
{
    UsCanada,
    UkCommonwealth,
    EuropeOther
}

public sealed record OnboardingModelOption(
    ModelCatalogEntry Model,
    string FriendlyTitle,
    string FriendlySubtitle,
    bool IsTopPick);

/// <summary>
/// Recommends a small, plain-English shortlist of local speech models during onboarding
/// based on the speaker's English profile, accent region, and detected PC hardware.
/// </summary>
public static class OnboardingModelRecommender
{
    public static IReadOnlyList<OnboardingModelOption> Recommend(
        ModelCatalog catalog,
        OnboardingEnglishProfile profile,
        OnboardingNativeRegion region,
        bool hasGpu,
        bool hasNpu)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var picks = new List<OnboardingModelOption>(3);

        void TryAdd(string modelId, string title, string subtitle, bool isTopPick = false)
        {
            ModelCatalogEntry? entry = catalog.Models.FirstOrDefault(model =>
                !model.IsRemoteApi &&
                string.Equals(model.Id, modelId, StringComparison.Ordinal));
            if (entry is not null && picks.All(existing => existing.Model.Id != entry.Id))
            {
                picks.Add(new OnboardingModelOption(entry, title, subtitle, isTopPick));
            }
        }

        if (profile == OnboardingEnglishProfile.NonNative)
        {
            if (hasGpu)
            {
                TryAdd(
                    "qwen3-asr-1.7b-q4k",
                    "Best for accents",
                    "Top accuracy for non-native and regional English accents",
                    isTopPick: true);
                TryAdd(
                    "whisper-large-v3-turbo-q5",
                    "Fast & accurate",
                    "Smaller download with strong global accent handling");
                TryAdd(
                    "whisper-large-v3-turbo-q8",
                    "Balanced precision",
                    "Higher-precision multilingual model for tricky words");
            }
            else
            {
                TryAdd(
                    "whisper-large-v3-turbo-q5",
                    "Fast & accurate",
                    "Best balance of speed and global accent accuracy on CPU",
                    isTopPick: true);
                TryAdd(
                    "cohere-transcribe-2-nano-q8",
                    "Compact & fast",
                    "Lighter download for everyday non-native English");
                TryAdd(
                    "qwen3-asr-0.6b-q8",
                    "High accent accuracy",
                    "Strong multilingual model for heavier regional accents");
            }

            return picks;
        }

        switch (region)
        {
            case OnboardingNativeRegion.UsCanada:
                TryAdd(
                    "whisper-small-en",
                    "Balanced",
                    "Great mix of speed and accuracy for US & Canadian English",
                    isTopPick: true);
                if (hasNpu)
                {
                    TryAdd(
                        "openvino-whisper-base-int8",
                        "Fastest & battery-friendly",
                        "Tiny download that runs on your PC's NPU");
                }
                else
                {
                    TryAdd(
                        "whisper-tiny-en",
                        "Fastest setup",
                        "Smallest download, works smoothly on any PC");
                }

                TryAdd(
                    "whisper-large-v3-turbo-q5",
                    "Highest accuracy",
                    "Best for technical terms, names, and longer dictation");
                break;

            case OnboardingNativeRegion.UkCommonwealth:
                TryAdd(
                    "whisper-large-v3-turbo-q5",
                    "Best balance",
                    "Strong accuracy for UK, Irish, Australian & NZ accents",
                    isTopPick: true);
                TryAdd(
                    "whisper-small-en",
                    "Fast & light",
                    "Quick download for everyday typing");
                TryAdd(
                    "whisper-large-v3-turbo-q8",
                    "Highest accuracy",
                    "Extra precision for names and subtle pronunciation");
                break;

            case OnboardingNativeRegion.EuropeOther:
            default:
                TryAdd(
                    "whisper-large-v3-turbo-q5",
                    "Best balance",
                    "Reliable accuracy across European and international English",
                    isTopPick: true);
                TryAdd(
                    "cohere-transcribe-2-nano-q8",
                    "Fast & compact",
                    "Lightweight model trained across European languages");
                TryAdd(
                    hasGpu ? "qwen3-asr-1.7b-q4k" : "whisper-large-v3-turbo-q8",
                    "Highest accuracy",
                    "Best for mixed accents and domain-specific vocabulary");
                break;
        }

        return picks;
    }
}
