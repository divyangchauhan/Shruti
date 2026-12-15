using Shruti.Models;
using Xunit;

namespace Shruti.Tests;

public sealed class OnboardingModelRecommenderTests
{
    private readonly ModelCatalog _catalog = RecommendedModelCatalog.Create();

    [Theory]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UsCanada, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UsCanada, false, true)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.UkCommonwealth, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.EuropeOther, true, false)]
    [InlineData(OnboardingEnglishProfile.Native, OnboardingNativeRegion.EuropeOther, false, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, true, false)]
    [InlineData(OnboardingEnglishProfile.NonNative, OnboardingNativeRegion.UsCanada, false, false)]
    public void Recommend_ReturnsThreeSimpleOptionsWithSingleTopPick(
        OnboardingEnglishProfile profile,
        OnboardingNativeRegion region,
        bool hasGpu,
        bool hasNpu)
    {
        IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
            _catalog,
            profile,
            region,
            hasGpu,
            hasNpu);

        Assert.Equal(3, options.Count);
        Assert.Single(options, option => option.IsTopPick);
        Assert.Equal(3, options.Select(option => option.Model.Id).Distinct().Count());
        Assert.All(options, option =>
        {
            Assert.False(string.IsNullOrWhiteSpace(option.FriendlyTitle));
            Assert.False(string.IsNullOrWhiteSpace(option.FriendlySubtitle));
            Assert.False(option.Model.IsRemoteApi);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Recommend_NonNativeNeverSuggestsEnglishOnlyWhisperModels(bool hasGpu)
    {
        IReadOnlyList<OnboardingModelOption> options = OnboardingModelRecommender.Recommend(
            _catalog,
            OnboardingEnglishProfile.NonNative,
            OnboardingNativeRegion.UsCanada,
            hasGpu,
            hasNpu: false);

        Assert.All(options, option =>
            Assert.DoesNotContain(".en", option.Model.LocalFileName, StringComparison.OrdinalIgnoreCase));
        string expectedTopId = hasGpu ? "qwen3-asr-1.7b-q4k" : "whisper-large-v3-turbo-q5";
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
