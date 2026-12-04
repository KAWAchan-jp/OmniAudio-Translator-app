using NAudio.Wave;
using OmniAudioTranslator.Core.Capture;
using OmniAudioTranslator.Core.Transcription;

namespace OmniAudioTranslator.Core.Tests;

public class SpeechSegmentExtractorTests
{
    private const int SampleRate = 16000;

    [Fact]
    public void SingleSegment_ProducesWavOfExpectedDuration()
    {
        // 5秒の音声から1秒区間を切り出す。前後150msの余白を含む1.3秒になる。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.Equal(SampleRate, reader.WaveFormat.SampleRate);
        // 1.0s + 0.15s x 2 = 1.3s
        Assert.InRange(reader.TotalTime.TotalSeconds, 1.29, 1.31);
    }

    [Fact]
    public void CloseSegments_AreMerged()
    {
        // 100ms間隔の2区間は MergeGap(200ms)未満なので1本に結合される。
        // 結合後は 0.2s + 0.1s + 0.2s + 余白0.3s = 0.8s。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments =
        [
            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.2)),
            new(TimeSpan.FromSeconds(1.3), TimeSpan.FromSeconds(1.5)),
        ];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.79, 0.81);
    }

    [Fact]
    public void Padding_IsClampedAtBoundaries()
    {
        // 先頭0秒〜0.2秒の区間。余白で負の時刻にならないようクランプされる。
        byte[] wav = BuildWav(seconds: 2, channels: 1);
        SpeechSegment[] segments = [new(TimeSpan.Zero, TimeSpan.FromMilliseconds(200))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        Assert.Equal(TimeSpan.Zero, extracted.Value.Offset);

        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        // 0〜0.35s (末尾の余白150msのみ効く)
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.34, 0.36);
    }

    [Fact]
    public void StereoInput_IsDownmixedToMono()
    {
        // VADはチャンネル数を維持するため、ステレオ入力も受け付けてモノラルへ変換する必要がある。
        byte[] wav = BuildWav(seconds: 3, channels: 2);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.Equal(1, reader.WaveFormat.Channels);
        Assert.Equal(SampleRate, reader.WaveFormat.SampleRate);
    }

    [Fact]
    public void NoSegments_ReturnsNull()
    {
        byte[] wav = BuildWav(seconds: 1, channels: 1);

        Assert.Null(SpeechSegmentExtractor.Extract(wav, []));
    }

    [Fact]
    public void Offset_IsFirstSegmentStart()
    {
        // 2秒地点から始まる区間なら、余白150msを引いた1.85秒が抽出音声の先頭になる。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        Assert.InRange(extracted.Value.Offset.TotalSeconds, 1.849, 1.851);
    }

    /// <summary>無音のWAVを作る(切り出しの長さ検証だけが目的なので中身は無音でよい)。</summary>
    private static byte[] BuildWav(int seconds, int channels)
    {
        int frames = SampleRate * seconds;
        return WavEncoder.Encode(new byte[frames * channels * 2], SampleRate, channels, bitsPerSample: 16);
    }
}
