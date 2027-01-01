using Shruti.Models;
using Xunit;

namespace Shruti.Tests;

public sealed class OnboardingModelRecommenderTests
{
    private readonly ModelCatalog _catalog = RecommendedModelCatalog.Create();

    [Theory]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.SouthAsian, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.SouthAsian, false, true)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UkCommonwealth, OnboardingNonNativeRegion.SouthAsian, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.EuropeOther, OnboardingNonNativeRegion.SouthAsian, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.EuropeOther, OnboardingNonNativeRegion.SouthAsian, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.SouthAsian, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.SouthAsian, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.EastAsian, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.EastAsian, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.European, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.European, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.LatinAmerican, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.LatinAmerican, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.GlobalOther, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, OnboardingNonNativeRegion.GlobalOther, false, false)]
    public void Recommend_FirstRunOffersTinyAsrEnglishFirstForEveryProfile(
        OnboardingEnglishProfile profile,
        OnboardingNativeRegion region,
        OnboardingNonNativeRegion nonNativeRegion,
        bool hasGpu,
        bool hasNpu)
    {
        IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
            _catalog,
            profile,
            region,
            hasGpu,
            hasNpu,
            nonNativeRegion);

        Assert.Equal(3, options.Count);
        Assert.Single(options, option => option.IsTopPick);
        Assert.True(options[0].IsTopPick);
        Assert.Equal("tinyasr-en", options[0].Model.Id);
        Assert.Equal(3, options.Select(option => option.Model.Id).Distinct().Count());
        Assert.All(options, option =>
        {
            Assert.False(string.IsNullOrWhiteSpace(option.FriendlyTitle));
            Assert.False(string.IsNullOrWhiteSpace(option.FriendlySubtitle));
            Assert.False(string.IsNullOrWhiteSpace(option.Model.DisplayName));
            Assert.False(option.Model.IsRemoteApi);
        });
    }

    [Theory]
    [InlineData(OnboardingNonNativeRegion.SouthAsian, true, "qwen3-asr-1.7b-q4k")]
    [InlineData(OnboardingNonNativeRegion.SouthAsian, false, "whisper-large-v3-turbo-q5")]
    [InlineData(OnboardingNonNativeRegion.EastAsian, true, "qwen3-asr-1.7b-q4k")]
    [InlineData(OnboardingNonNativeRegion.EastAsian, false, "qwen3-asr-0.6b-q8")]
    [InlineData(OnboardingNonNativeRegion.European, true, "cohere-transcribe-2-q8")]
    [InlineData(OnboardingNonNativeRegion.European, false, "cohere-transcribe-2-nano-q8")]
    [InlineData(OnboardingNonNativeRegion.LatinAmerican, true, "cohere-transcribe-2-q8")]
    [InlineData(OnboardingNonNativeRegion.LatinAmerican, false, "whisper-large-v3-turbo-q5")]
    [InlineData(OnboardingNonNativeRegion.GlobalOther, true, "qwen3-asr-1.7b-q4k")]
    [InlineData(OnboardingNonNativeRegion.GlobalOther, false, "whisper-large-v3-turbo-q5")]
    public void Recommend_NonNativeNeverSuggestsEnglishOnlyWhisperModelsAndAdaptsByAccentRegion(
        OnboardingNonNativeRegion nonNativeRegion,
        bool hasGpu,
        string expectedTopId)
    {
        IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
            _catalog,
            OnboardingEnglishProfile.NonNative,
            OnboardingNativeRegion.UsCanada,
            hasGpu,
            hasNpu: false,
            nonNativeRegion: nonNativeRegion,
            preferTinyAsr: false);

        Assert.All(options, option =>
            Assert.DoesNotContain(".en", option.Model.LocalFileName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expectedTopId, options.Single(option => option.IsTopPick).Model.Id);
    }

    [Fact]
    public void Recommend_NativeUsCanadaPrefersNpuModelWhenNpuIsAvailable()
    {
        IReadOnlyList<OnboardingModelOption> withNpu = OnboardingModelRecommender.Recommend(
            _catalog,
            OnboardingEnglishProfile.Native,
            OnboardingNativeRegion.UsCanada,
            hasGpu: false,
            hasNpu: true);
        IReadOnlyList<OnboardingModelOption> withoutNpu = OnboardingModelRecommender.Recommend(
            _catalog,
            OnboardingEnglishProfile.Native,
            OnboardingNativeRegion.UsCanada,
            hasGpu: false,
            hasNpu: false);

        Assert.Contains(withNpu, option => option.Model.Id == "openvino-whisper-base-int8");
        Assert.Contains(withoutNpu, option => option.Model.Id == "whisper-tiny-en");
    }
}
