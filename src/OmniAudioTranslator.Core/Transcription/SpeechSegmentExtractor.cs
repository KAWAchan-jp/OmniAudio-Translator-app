using NAudio.Wave;
using OmniAudioTranslator.Core.Capture;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// 発話区間だけを連結した音声。<paramref name="Wav"/>は16kHzモノラルのWAV、
/// <paramref name="Offset"/>は「抽出後音声の0秒が元チャンクの何秒か」を表す。
/// 現状のオーバーレイはテキストのみ表示のため未使用だが、単語タイムスタンプ対応時に
/// 元チャンク基準へ補正するために必要になる。
/// <paramref name="GainDb"/>は抽出音声に適用した正規化の増幅量(dB)。
/// </summary>
public readonly record struct ExtractedSpeech(byte[] Wav, TimeSpan Offset, double GainDb = 0);

/// <summary>
/// VADが検出した発話区間だけを切り出して1本のWAVに連結する。
/// VADゲートはこれまで「チャンク全体を捨てるか」の二値判定しかできず、発話0.5秒＋BGM5.5秒の
/// チャンクは発話ありとして通過し、BGMが混ざったまま認識されていた。発話部分だけをASRへ渡すことで、
/// 非発話音(効果音・BGM)を物理的に排除する。WhisperXのVAD前処理と同じ発想。
///
/// 切り出した後、その発話区間のピークで改めて正規化する。チャンク全体のピークで正規化すると
/// ラウドな効果音が1つ混じっただけでゲインが頭打ちになり、本命の発話だけが小さいままASRへ渡るため。
/// 複数チャンネルは「単純平均」ではなく「ピークの大きいチャンネルを採用」してダウンミックスする。
/// 配信アプリが片チャンネルにしか音を出していない場合、平均すると約-6dB損して認識精度が落ちるため。
/// </summary>
public static class SpeechSegmentExtractor
{
    /// <summary>区間の前後に足す余白。語頭・語尾の子音が切れるのを防ぐ。</summary>
    public static readonly TimeSpan DefaultPadding = TimeSpan.FromMilliseconds(200);

    /// <summary>この間隔より近い区間は1つに結合する(息継ぎで細切れになった区間をまとめる)。</summary>
    public static readonly TimeSpan DefaultMergeGap = TimeSpan.FromMilliseconds(200);

    /// <summary>抽出した発話区間へ適用する正規化の目標ピーク(%)。<see cref="Capture.AudioNormalizer"/>と揃える。</summary>
    public const int NormalizeTargetPeakPercent = Capture.AudioNormalizer.DefaultTargetPeakPercent;

    /// <summary>抽出後の正規化で許す増幅量の上限(dB)。無音区間に大きなゲインをかけない。</summary>
    public const double NormalizeMaxGainDb = Capture.AudioNormalizer.DefaultMaxGainDb;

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

        // ピークの大きいチャンネルを採用してダウンミックスする。配信アプリが片側にしか
        // 音を出していない場合に平均で-6dB損するのを避ける。後段で正規化するため、
        // どのチャンネルを選ぶかは「発話の音圧が高い側」という基準で決めてよい。
        int dominantChannel = FindDominantChannel(data, totalBytes, blockAlign, channels);

        using var output = new MemoryStream();
        foreach ((int start, int end) in ranges)
        {
            for (int frame = start; frame < end; frame++)
            {
                int index = frame * blockAlign + dominantChannel * 2;
                short mono = index + 1 < totalBytes ? (short)(data[index] | (data[index + 1] << 8)) : (short)0;
                output.WriteByte((byte)(mono & 0xFF));
                output.WriteByte((byte)((mono >> 8) & 0xFF));
            }
        }

        if (output.Length == 0)
        {
            return null;
        }

        // チャンク全体ではなく、切り出した発話区間のピークで改めて正規化する。
        // ラウドな効果音がチャンクに1つ混じるだけでゲインが頭打ちになり、発話だけが小さいまま
        // ASRへ渡る不具合を避ける(まず粗く正規化しておき、発話区間基準で引き直す)。
        AudioNormalizationResult normalized = AudioNormalizer.Normalize(
            output.ToArray(), NormalizeTargetPeakPercent, NormalizeMaxGainDb);

        byte[] wav = WavEncoder.Encode(normalized.Pcm, SampleRate, channels: 1, BitsPerSample);
        return new ExtractedSpeech(
            wav,
            TimeSpan.FromSeconds((double)ranges[0].Start / SampleRate),
            normalized.GainDb);
    }

    /// <summary>
    /// 発話の音圧が最も大きいチャンネルを返す。モノラル入力なら常に0。
    /// 採用チャンネルは固定(区間ごとには変えない)。区間ごとに切り替えると声の位置が飛び、
    /// ノイズ源の左右比だけで不安定になるため、チャンク単位で1本を選ぶ。
    /// </summary>
    private static int FindDominantChannel(byte[] data, int totalBytes, int blockAlign, int channels)
    {
        if (channels <= 1)
        {
            return 0;
        }

        int bestChannel = 0;
        int bestPeak = -1;
        for (int channel = 0; channel < channels; channel++)
        {
            int peak = 0;
            for (int offset = channel * 2; offset + 1 < totalBytes; offset += blockAlign)
            {
                int abs = Math.Abs((int)(short)(data[offset] | (data[offset + 1] << 8)));
                if (abs > peak)
                {
                    peak = abs;
                }
            }

            if (peak > bestPeak)
            {
                bestPeak = peak;
                bestChannel = channel;
            }
        }

        return bestChannel;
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
