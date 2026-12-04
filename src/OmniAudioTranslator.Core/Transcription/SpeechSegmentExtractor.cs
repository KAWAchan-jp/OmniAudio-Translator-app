using NAudio.Wave;
using OmniAudioTranslator.Core.Capture;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// 発話区間だけを連結した音声。<paramref name="Wav"/>は16kHzモノラルのWAV、
/// <paramref name="Offset"/>は「抽出後音声の0秒が元チャンクの何秒か」を表す。
/// 現状のオーバーレイはテキストのみ表示のため未使用だが、単語タイムスタンプ対応時に
/// 元チャンク基準へ補正するために必要になる。
/// </summary>
public readonly record struct ExtractedSpeech(byte[] Wav, TimeSpan Offset);

/// <summary>
/// VADが検出した発話区間だけを切り出して1本のWAVに連結する。
/// VADゲートはこれまで「チャンク全体を捨てるか」の二値判定しかできず、発話0.5秒＋BGM5.5秒の
/// チャンクは発話ありとして通過し、BGMが混ざったまま認識されていた。発話部分だけをASRへ渡すことで、
/// 非発話音(効果音・BGM)を物理的に排除する。WhisperXのVAD前処理と同じ発想。
/// </summary>
public static class SpeechSegmentExtractor
{
    /// <summary>区間の前後に足す余白。語頭・語尾の子音が切れるのを防ぐ。</summary>
    public static readonly TimeSpan DefaultPadding = TimeSpan.FromMilliseconds(150);

    /// <summary>この間隔より近い区間は1つに結合する(息継ぎで細切れになった区間をまとめる)。</summary>
    public static readonly TimeSpan DefaultMergeGap = TimeSpan.FromMilliseconds(200);

    private const int SampleRate = 16000;
    private const int BitsPerSample = 16;

    /// <summary>
    /// <paramref name="wav16kBytes"/>から<paramref name="segments"/>の区間だけを切り出して連結する。
    /// 区間が無い・読めない・形式が想定外の場合は<c>null</c>を返す(呼び出し側は元の音声で続行する)。
    /// </summary>
    public static ExtractedSpeech? Extract(
        ReadOnlySpan<byte> wav16kBytes,
        IReadOnlyList<SpeechSegment> segments,
        TimeSpan? padding = null,
        TimeSpan? mergeGap = null)
    {
        if (segments.Count == 0)
        {
            return null;
        }

        TimeSpan pad = padding ?? DefaultPadding;
        TimeSpan gap = mergeGap ?? DefaultMergeGap;

        using var source = new MemoryStream(wav16kBytes.ToArray(), writable: false);
        using var reader = new WaveFileReader(source);
        WaveFormat format = reader.WaveFormat;
        if (format.BitsPerSample != BitsPerSample || format.Channels <= 0 || format.BlockAlign <= 0)
        {
            return null;
        }

        byte[] data = new byte[reader.Length];
        int totalBytes = 0;
        while (totalBytes < data.Length)
        {
            int read = reader.Read(data, totalBytes, data.Length - totalBytes);
            if (read <= 0)
            {
                break;
            }

            totalBytes += read;
        }

        int channels = format.Channels;
        int blockAlign = format.BlockAlign;
        int totalFrames = totalBytes / blockAlign;
        if (totalFrames == 0)
        {
            return null;
        }

        List<(int Start, int End)> ranges = MergeRanges(segments, pad, gap, totalFrames);
        if (ranges.Count == 0)
        {
            return null;
        }

        using var output = new MemoryStream();
        foreach ((int start, int end) in ranges)
        {
            for (int frame = start; frame < end; frame++)
            {
                int frameOffset = frame * blockAlign;
                long sum = 0;
                for (int channel = 0; channel < channels; channel++)
                {
                    int index = frameOffset + channel * 2;
                    if (index + 1 >= totalBytes)
                    {
                        break;
                    }

                    sum += (short)(data[index] | (data[index + 1] << 8));
                }

                // Whisperはモノラルを前提とするため、複数チャンネルは平均してダウンミックスする。
                short mono = (short)Math.Clamp(sum / channels, short.MinValue, short.MaxValue);
                output.WriteByte((byte)(mono & 0xFF));
                output.WriteByte((byte)((mono >> 8) & 0xFF));
            }
        }

        if (output.Length == 0)
        {
            return null;
        }

        byte[] wav = WavEncoder.Encode(output.ToArray(), SampleRate, channels: 1, BitsPerSample);
        return new ExtractedSpeech(wav, TimeSpan.FromSeconds((double)ranges[0].Start / SampleRate));
    }

    /// <summary>
    /// 各区間に余白を足してフレーム範囲へ変換し、近接する区間を結合する。
    /// <paramref name="segments"/>はVADが返す昇順を前提とする。
    /// </summary>
    private static List<(int Start, int End)> MergeRanges(
        IReadOnlyList<SpeechSegment> segments,
        TimeSpan padding,
        TimeSpan mergeGap,
        int totalFrames)
    {
        var merged = new List<(int Start, int End)>();
        int mergeGapFrames = (int)Math.Round(mergeGap.TotalSeconds * SampleRate);

        foreach (SpeechSegment segment in segments)
        {
            long startFrame = (long)Math.Round((segment.Start - padding).TotalSeconds * SampleRate);
            long endFrame = (long)Math.Round((segment.End + padding).TotalSeconds * SampleRate);

            int start = (int)Math.Clamp(startFrame, 0, totalFrames);
            int end = (int)Math.Clamp(endFrame, 0, totalFrames);
            if (end <= start)
            {
                continue;
            }

            if (merged.Count > 0 && start - merged[^1].End <= mergeGapFrames)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
                continue;
            }

            merged.Add((start, end));
        }

        return merged;
    }
}
