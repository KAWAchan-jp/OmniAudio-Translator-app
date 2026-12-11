using NAudio.Wave;
using OmniAudioTranslator.Core.Capture;
using OmniAudioTranslator.Core.Transcription;

namespace OmniAudioTranslator.Core.Tests;

public class WavResamplerTests
{
    [Fact]
    public void To16k_ResamplesAndPreservesChannelCount()
    {
        // 0.1秒ぶんの44.1kHzステレオPCM。キャプチャ層と同じ形式。
        const int sourceRate = 44100;
        const int channels = 2;
        int frames = sourceRate / 10;
        byte[] wav = WavEncoder.Encode(new byte[frames * channels * 2], sourceRate, channels, bitsPerSample: 16);

        using Stream resampled = WavResampler.To16k(new MemoryStream(wav));
        using var reader = new WaveFileReader(resampled);

        Assert.Equal(WavResampler.RequiredSampleRate, reader.WaveFormat.SampleRate);
        Assert.Equal(channels, reader.WaveFormat.Channels);
        Assert.Equal(WavResampler.RequiredSampleRate / 10, reader.SampleCount);
    }

    [Fact]
    public void To16k_Already16k_PreservesRiffHeader()
    {
        // 既に16kHzの入力はリサンプルせず素通しする。WaveFileReader.Positionはdataチャンク相対の
        // ため、これを使ってコピーするとRIFFヘッダが落ちる。Whisper.netが
        // "Invalid wave file RIFF header"で全チャンクを失敗させた不具合の再発防止。
        const int channels = 1;
        byte[] wav = WavEncoder.Encode(new byte[16000 * channels * 2], 16000, channels, bitsPerSample: 16);

        using Stream resampled = WavResampler.To16k(new MemoryStream(wav));

        Assert.Equal("RIFF"u8.ToArray(), ReadBytes(resampled, 4));
        using var reader = new WaveFileReader(resampled);
        Assert.Equal(16000, reader.WaveFormat.SampleRate);
        Assert.Equal(16000, reader.SampleCount);
    }

    [Fact]
    public void To16k_ExtractedSpeech_ProducesReadableWav()
    {
        // 発話区間の抽出結果(16kHzモノラル)をASRへ渡す経路。抽出→再リサンプルの往復で
        // 壊れないことを確認する(実機で全チャンクが認識失敗した経路そのもの)。
        byte[] source = WavEncoder.Encode(new byte[16000 * 5 * 2], 16000, channels: 1, bitsPerSample: 16);
        ExtractedSpeech extracted = SpeechSegmentExtractor
            .Extract(source, [new SpeechSegment(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))])!.Value;

        using Stream resampled = WavResampler.To16k(new MemoryStream(extracted.Wav));

        using var reader = new WaveFileReader(resampled);
        Assert.Equal(16000, reader.WaveFormat.SampleRate);
        // 1.0s + 余白200ms x 2 = 1.4s
        Assert.InRange(reader.TotalTime.TotalSeconds, 1.39, 1.41);
    }

    private static byte[] ReadBytes(Stream stream, int count)
    {
        var buffer = new byte[count];
        stream.Position = 0;
        int read = stream.Read(buffer, 0, count);
        Assert.Equal(count, read);
        stream.Position = 0;
        return buffer;
    }
}
