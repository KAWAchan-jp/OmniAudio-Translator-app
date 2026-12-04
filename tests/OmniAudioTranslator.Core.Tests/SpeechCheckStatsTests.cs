using OmniAudioTranslator.Core.Orchestration;

namespace OmniAudioTranslator.Core.Tests;

public class SpeechCheckStatsTests
{
    [Fact]
    public void NoChunks_SkippedPercentIsZero()
    {
        Assert.Equal(0, new SpeechCheckStats(0, 0).SkippedPercent);
    }

    [Fact]
    public void HalfSkipped_ReturnsFiftyPercent()
    {
        // VADの効果を一目で分かるようにする表示値。12/47 のような端数もそのまま割合にする。
        Assert.Equal(50, new SpeechCheckStats(10, 5).SkippedPercent);
    }

    [Fact]
    public void FractionalRatio_IsNotRoundedAway()
    {
        Assert.Equal(12 * 100.0 / 47, new SpeechCheckStats(47, 12).SkippedPercent);
    }

    [Fact]
    public void NothingSkipped_ReturnsZeroPercent()
    {
        Assert.Equal(0, new SpeechCheckStats(8, 0).SkippedPercent);
    }
}
