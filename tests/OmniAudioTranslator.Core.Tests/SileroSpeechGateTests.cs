using OmniAudioTranslator.Core.Transcription;

namespace OmniAudioTranslator.Core.Tests;

public class SileroSpeechGateTests
{
    private static readonly TimeSpan DefaultMinimum = SileroSpeechGate.DefaultMinimumSpeechDuration;

    [Fact]
    public void NoSegments_IsNotSpeech()
    {
        Assert.False(SileroSpeechGate.HasSufficientSpeech([], DefaultMinimum));
    }

    [Fact]
    public void SpeechShorterThanMinimum_IsNotSpeech()
    {
        // 効果音の一瞬の破裂音など、発話として扱うには短すぎる区間。
        SpeechSegment[] segments = [new(TimeSpan.Zero, TimeSpan.FromMilliseconds(100))];

        Assert.False(SileroSpeechGate.HasSufficientSpeech(segments, DefaultMinimum));
    }

    [Fact]
    public void ShortBackchannel_IsNowSpeech()
    {
        // 「はい」「うん」等の短い相づち。以前の300ms下限では落ちていた200msを拾えるようにした。
        SpeechSegment[] segments = [new(TimeSpan.Zero, TimeSpan.FromMilliseconds(200))];

        Assert.True(SileroSpeechGate.HasSufficientSpeech(segments, DefaultMinimum));
    }

    [Fact]
    public void SpeechLongerThanMinimum_IsSpeech()
    {
        SpeechSegment[] segments = [new(TimeSpan.Zero, TimeSpan.FromMilliseconds(500))];

        Assert.True(SileroSpeechGate.HasSufficientSpeech(segments, DefaultMinimum));
    }

    [Fact]
    public void MultipleShortSegments_AreSummed()
    {
        // 分割された発話(0.2秒 × 2)は合計0.4秒なので発話ありとして扱う。
        SpeechSegment[] segments =
        [
            new(TimeSpan.Zero, TimeSpan.FromMilliseconds(200)),
            new(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(3200)),
        ];

        Assert.True(SileroSpeechGate.HasSufficientSpeech(segments, DefaultMinimum));
    }
}
