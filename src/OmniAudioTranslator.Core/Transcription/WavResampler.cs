using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// Whisper.net(音声認識・VADとも)は16kHzのWAVしか受け付けないため、入力WAVを16kHzへリサンプルする。
/// 公式のNAudioResampleWavサンプルと同じ方式。チャンネル数は入力のまま維持する。
/// </summary>
public static class WavResampler
{
    /// <summary>Whisper.netが要求するサンプルレート。</summary>
    public const int RequiredSampleRate = 16000;

    /// <summary>WAVストリームを16kHzへリサンプルしたWAVストリームを返す(読み出し位置は先頭)。</summary>
    public static Stream To16k(Stream wavStream)
    {
        // WaveFileReader.Positionは「dataチャンク先頭からの相対位置」であり、0はRIFFヘッダの
        // 直前(=PCMの先頭)を指す。そのため素通しのコピー元には使えない(ヘッダが落ちて
        // "Invalid wave file RIFF header"になる)。入力ストリームをそのまま先頭からコピーする。
        var buffered = new MemoryStream();
        wavStream.CopyTo(buffered);
        buffered.Position = 0;

        using var reader = new WaveFileReader(buffered);

        // VADの検出区間は入力の時間軸で返るため、抽出側が期待するフレーム位置とずれないよう
        // 既に16kHzの入力はリサンプルせず素通しする(リサンプルによる数フレームの伸縮を避ける)。
        if (reader.WaveFormat.SampleRate == RequiredSampleRate)
        {
            buffered.Position = 0;
            return buffered;
        }

        var resampler = new WdlResamplingSampleProvider(reader.ToSampleProvider(), RequiredSampleRate);

        var outputStream = new MemoryStream();
        WaveFileWriter.WriteWavFileToStream(outputStream, resampler.ToWaveProvider16());
        outputStream.Position = 0;
        return outputStream;
    }
}
