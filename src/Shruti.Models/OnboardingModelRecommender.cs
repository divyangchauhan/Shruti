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

public enum OnboardingNonNativeRegion
{
    SouthAsian,
    EastAsian,
    European,
    LatinAmerican,
    GlobalOther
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
        bool hasNpu,
        OnboardingNonNativeRegion nonNativeRegion = OnboardingNonNativeRegion.SouthAsian,
        bool preferTinyAsr = true)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        const int maxPicks = 3;
        var picks = new List<OnboardingModelOption>(maxPicks);

        void TryAdd(string modelId, string title, string subtitle, bool isTopPick = false)
        {
            if (picks.Count == maxPicks) return;

            ModelCatalogEntry? entry = catalog.Models.FirstOrDefault(model =>
                !model.IsRemoteApi &&
                string.Equals(model.Id, modelId, StringComparison.Ordinal));
            if (entry is not null && picks.All(existing => existing.Model.Id != entry.Id))
            {
                picks.Add(new OnboardingModelOption(entry, title, subtitle, isTopPick && picks.Count == 0));
            }
        }

        if (preferTinyAsr)
        {
            TryAdd("tinyasr-en", "Quick setup", "Telegram's English speech model runs offline on your CPU", isTopPick: true);
        }

        if (profile == OnboardingEnglishProfile.NonNative)
        {
            AddNonNativeRecommendations(TryAdd, nonNativeRegion, hasGpu);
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
                        "Lightweight Whisper",
                        "Small English model for quick notes on any PC");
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

    private static void AddNonNativeRecommendations(
        Action<string, string, string, bool> tryAdd,
        OnboardingNonNativeRegion nonNativeRegion,
        bool hasGpu)
    {
        switch (nonNativeRegion)
        {
            case OnboardingNonNativeRegion.SouthAsian:
                if (hasGpu)
                {
                    tryAdd(
                        "qwen3-asr-1.7b-q4k",
                        "Best for Indian accents",
                        "Strong recognition of Indian & South Asian English cadence and names",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Fast & accurate",
                        "Proven accuracy across South Asian accents in a smaller download",
                        false);
                    tryAdd(
                        "granite-speech-4.1-2b-q4k",
                        "Workplace & technical",
                        "Great for engineering, business terms, and longer dictation",
                        false);
                }
                else
                {
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Best balance on CPU",
                        "Fast, reliable accuracy for Indian & South Asian English",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Higher accuracy",
                        "Extra precision for regional names and fast speech",
                        false);
                    tryAdd(
                        "qwen3-asr-0.6b-q8",
                        "Compact accent specialist",
                        "Strong multilingual accuracy in a mid-sized download",
                        false);
                }

                break;

            case OnboardingNonNativeRegion.EastAsian:
                if (hasGpu)
                {
                    tryAdd(
                        "qwen3-asr-1.7b-q4k",
                        "Best for Chinese & East Asian accents",
                        "Leading accuracy for Mandarin, Cantonese, Japanese & Korean English",
                        true);
                    tryAdd(
                        "qwen3-asr-0.6b-q8",
                        "Faster & lighter",
                        "Same model family in a smaller download with quick startup",
                        false);
                    tryAdd(
                        "cohere-transcribe-2-q8",
                        "High-accuracy alternative",
                        "Strong multilingual model covering Chinese, Japanese, Korean & English",
                        false);
                }
                else
                {
                    tryAdd(
                        "qwen3-asr-0.6b-q8",
                        "Best for East Asian accents",
                        "Built for Chinese & East Asian speech patterns on CPU",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Fast all-rounder",
                        "Quick CPU transcription with solid global accent support",
                        false);
                    tryAdd(
                        "cohere-transcribe-2-nano-q8",
                        "Compact & fast",
                        "Smallest download with strong East Asian & English coverage",
                        false);
                }

                break;

            case OnboardingNonNativeRegion.European:
                if (hasGpu)
                {
                    tryAdd(
                        "cohere-transcribe-2-q8",
                        "Best for European accents",
                        "Top accuracy for French, German, Spanish, Italian, Dutch & Polish English",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Fast & compact",
                        "Smaller download with reliable accuracy across all European accents",
                        false);
                    tryAdd(
                        "granite-speech-4.1-2b-q4k",
                        "Workplace & technical",
                        "Strong on European English in meetings, docs, and technical dictation",
                        false);
                }
                else
                {
                    tryAdd(
                        "cohere-transcribe-2-nano-q8",
                        "Fast & compact",
                        "Lightweight model tuned for European languages and English",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Broadest coverage",
                        "Strong accuracy across Western, Central & Eastern European accents",
                        false);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Higher precision",
                        "Extra precision for names and technical vocabulary",
                        false);
                }

                break;

            case OnboardingNonNativeRegion.LatinAmerican:
                if (hasGpu)
                {
                    tryAdd(
                        "cohere-transcribe-2-q8",
                        "Best for Spanish & Portuguese accents",
                        "High accuracy for Latin American Spanish & Brazilian Portuguese English",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Fast & accurate",
                        "Smaller download with strong Spanish & Portuguese accent handling",
                        false);
                    tryAdd(
                        "qwen3-asr-1.7b-q4k",
                        "Strong all-rounder",
                        "Handles natural speaking pace and mixed phrasing cleanly",
                        false);
                }
                else
                {
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Best balance on CPU",
                        "Fast and accurate for Latin American & Spanish-accented English",
                        true);
                    tryAdd(
                        "cohere-transcribe-2-nano-q8",
                        "Compact & fast",
                        "Lighter download trained on Spanish, Portuguese & English",
                        false);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Higher precision",
                        "Extra accuracy for names and longer dictation",
                        false);
                }

                break;

            case OnboardingNonNativeRegion.GlobalOther:
            default:
                if (hasGpu)
                {
                    tryAdd(
                        "qwen3-asr-1.7b-q4k",
                        "Best for global accents",
                        "Top accuracy across Middle Eastern, African & international English",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Broadest language coverage",
                        "Trained on 99 languages with strong Arabic & African English support",
                        false);
                    tryAdd(
                        "cohere-transcribe-2-q8",
                        "High-accuracy alternative",
                        "Strong multilingual accuracy including Arabic & European-influenced English",
                        false);
                }
                else
                {
                    tryAdd(
                        "whisper-large-v3-turbo-q5",
                        "Best balance on CPU",
                        "Broad 99-language coverage that stays fast on CPU",
                        true);
                    tryAdd(
                        "whisper-large-v3-turbo-q8",
                        "Higher precision",
                        "Extra accuracy for regional pronunciation and names",
                        false);
                    tryAdd(
                        "cohere-transcribe-2-nano-q8",
                        "Compact & fast",
                        "Smallest multilingual download with Arabic & European coverage",
                        false);
                }

                break;
        }
    }
}
