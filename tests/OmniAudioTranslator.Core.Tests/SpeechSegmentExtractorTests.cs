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
        // 5秒の音声から1秒区間を切り出す。前後200msの余白を含む1.4秒になる。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.Equal(SampleRate, reader.WaveFormat.SampleRate);
        // 1.0s + 0.2s x 2 = 1.4s
        Assert.InRange(reader.TotalTime.TotalSeconds, 1.39, 1.41);
    }

    [Fact]
    public void CloseSegments_AreMerged()
    {
        // 100ms間隔の2区間は MergeGap(200ms)未満なので1本に結合される。
        // 結合後は 0.2s + 0.1s + 0.2s + 余白0.4s = 0.9s。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments =
        [
            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.2)),
            new(TimeSpan.FromSeconds(1.3), TimeSpan.FromSeconds(1.5)),
        ];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.89, 0.91);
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
        // 0〜0.4s (末尾の余白200msのみ効く)
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.39, 0.41);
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
        // 2秒地点から始まる区間なら、余白200msを引いた1.8秒が抽出音声の先頭になる。
        byte[] wav = BuildWav(seconds: 5, channels: 1);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);

        Assert.NotNull(extracted);
        Assert.InRange(extracted.Value.Offset.TotalSeconds, 1.799, 1.801);
    }

    [Fact]
    public void StereoInput_UsesLouderChannelRatherThanAveraging()
    {
        // 左チャンネルだけに音がある(配信アプリが片側にしか出さない)ステレオ。
        // 単純平均だと半分(-6dB)になるが、ピークの大きいチャンネルを採用すれば振幅を保てる。
        var samples = new short[SampleRate * 2 * 2]; // 2秒 x 2ch
        for (int frame = 0; frame < SampleRate * 2; frame++)
        {
            samples[frame * 2] = 8000;     // Left
            samples[frame * 2 + 1] = 0;    // Right
        }

        byte[] wav = WavEncoder.Encode(ToBytes(samples), SampleRate, channels: 2, bitsPerSample: 16);
        SpeechSegment[] segments = [new(TimeSpan.Zero, TimeSpan.FromSeconds(1))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);
        Assert.NotNull(extracted);

        using var reader = new WaveFileReader(new MemoryStream(extracted.Value.Wav));
        Assert.Equal(1, reader.WaveFormat.Channels);

        byte[] pcm = new byte[reader.Length];
        reader.Read(pcm, 0, pcm.Length);
        int peak = AudioNormalizer.FindPeak(pcm);
        // 正規化後に90%程度まで上がっている(平均だと-6dBで約45%相当にしかならない)
        Assert.True(peak > (int)(short.MaxValue * 0.85));
    }

    [Fact]
    public void ExtractedSpeech_IsRenormalizedAfterExtraction()
    {
        // チャンク全体は小さい発話だけだが、抽出後に区間ピークで正規化され、ゲインが報告される。
        var samples = new short[SampleRate * 3];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(short.MaxValue * 0.05);
        }

        byte[] wav = WavEncoder.Encode(ToBytes(samples), SampleRate, channels: 1, bitsPerSample: 16);
        SpeechSegment[] segments = [new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))];

        ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(wav, segments);
        Assert.NotNull(extracted);
        Assert.True(extracted.Value.GainDb > 15);
    }

    /// <summary>無音のWAVを作る(切り出しの長さ検証だけが目的なので中身は無音でよい)。</summary>
    private static byte[] BuildWav(int seconds, int channels)
    {
        int frames = SampleRate * seconds;
        return WavEncoder.Encode(new byte[frames * channels * 2], SampleRate, channels, bitsPerSample: 16);
    }

    private static byte[] ToBytes(short[] samples)
    {
        var buffer = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            buffer[i * 2] = (byte)(samples[i] & 0xFF);
            buffer[(i * 2) + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }

        return buffer;
    }
}
