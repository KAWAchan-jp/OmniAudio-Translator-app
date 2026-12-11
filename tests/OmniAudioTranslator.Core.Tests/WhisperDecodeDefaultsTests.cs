using OmniAudioTranslator.Core.Transcription;
using Xunit;

namespace OmniAudioTranslator.Core.Tests;

public sealed class WhisperDecodeDefaultsTests
{
    [Fact]
    public void TemperatureIncrement_EnablesFallbackButStaysBounded()
    {
        // 0より大きいと失敗チャンクの再デコードが有効になり、1以下なら温度上昇が発散しない。
        Assert.True(WhisperDecodeDefaults.TemperatureIncrement > 0f);
        Assert.True(WhisperDecodeDefaults.TemperatureIncrement <= 1f);
    }

    [Fact]
    public void InitialTemperature_IsGreedyBelowFirstIncrement()
    {
        // 初回は決定的(greedy)にデコードし、しきい値に引っかかった時だけ温度を上げる。
        Assert.True(WhisperDecodeDefaults.Temperature >= 0f);
        Assert.True(WhisperDecodeDefaults.Temperature < WhisperDecodeDefaults.TemperatureIncrement);
    }

    [Fact]
    public void Thresholds_AreInExpectedRanges()
    {
        Assert.True(WhisperDecodeDefaults.EntropyThreshold > 0f);
        Assert.True(WhisperDecodeDefaults.LogProbThreshold < 0f);
    }

    [Fact]
    public void NoSpeechThreshold_MatchesWhisperCppDefault()
    {
        // VADで発話抽出済みのため、whisper.cpp既定(0.6)より厳しくしない。
        Assert.InRange(WhisperDecodeDefaults.NoSpeechThreshold, 0f, 1f);
        Assert.Equal(0.6f, WhisperDecodeDefaults.NoSpeechThreshold);
    }
}
