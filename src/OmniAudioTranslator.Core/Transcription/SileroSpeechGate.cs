using Whisper.net;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// VADが検出した発話区間。<see cref="Whisper.net.VadSegmentData"/>をそのまま公開すると
/// Core層の外へWhisper.netの型が漏れるため、自前の型に変換して返す。
/// </summary>
public readonly record struct SpeechSegment(TimeSpan Start, TimeSpan End)
{
    /// <summary>区間の長さ。</summary>
    public TimeSpan Length => End - Start;
}

/// <summary>
/// Silero VAD(Whisper.net内蔵)による発話区間検出。ASRへ渡す前にチャンクへ発話が含まれるかを判定する。
/// 振幅ピークだけを見る<see cref="Capture.LevelMeter"/>では、爆発音や銃声のような「大きい非音声」を
/// 発話と誤判定してしまう。Whisperは非音声を渡されても何かを出力するため、ゲーム音やBGMだけの区間が
/// 無意味な字幕・訳文になっていた。そこで実際の音声特徴から発話らしさを判定し、非発話チャンクを捨てる。
///
/// チャンク全体を捨てるだけでは「発話0.5秒＋BGM5.5秒」のチャンクが通過してしまうため、
/// 検出した区間を<see cref="SpeechSegmentExtractor"/>へ渡し、発話部分だけをASRへ切り出せるようにしている。
/// </summary>
public sealed class SileroSpeechGate : IDisposable
{
    /// <summary>Silero VADの発話判定しきい値(確率)。</summary>
    public const float DefaultThreshold = 0.5f;

    /// <summary>
    /// これ未満しか発話が無いチャンクは非発話として扱う。300msでは「はい」「うん」等の短い相づちや
    /// 語頭の一音が落ちていたため150msへ下げる。誤検出(効果音の一瞬の破裂音)は後段の
    /// <see cref="HallucinationFilter"/>と正規化で抑える方針。
    /// </summary>
    public static readonly TimeSpan DefaultMinimumSpeechDuration = TimeSpan.FromMilliseconds(150);

    private readonly WhisperVadFactory _factory;
    private readonly WhisperVadProcessor _processor;

    /// <summary>
    /// VADモデル(GGML)を読み込む。モデルの取得は<see cref="WhisperModelManager.EnsureVadModelAsync"/>が行う。
    /// </summary>
    public SileroSpeechGate(string modelPath, float threshold = DefaultThreshold)
    {
        _factory = WhisperVadFactory.FromPath(modelPath);
        _processor = _factory.CreateBuilder()
            .WithThreshold(threshold)
            .WithMinSpeechDuration(TimeSpan.FromMilliseconds(100))
            .Build();
    }

    /// <summary>16kHzのWAVに含まれる発話区間を返す。区間が空なら発話なし。</summary>
    public async Task<IReadOnlyList<SpeechSegment>> DetectSpeechSegmentsAsync(
        Stream wavStream16k,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<VadSegmentData> segments =
            await _processor.DetectSpeechAsync(wavStream16k, cancellationToken).ConfigureAwait(false);

        var result = new List<SpeechSegment>(segments.Count);
        foreach (VadSegmentData segment in segments)
        {
            result.Add(new SpeechSegment(segment.Start, segment.End));
        }

        return result;
    }

    /// <summary>検出された発話区間の合計長が最小長以上かどうかを判定する。</summary>
    public static bool HasSufficientSpeech(IReadOnlyList<SpeechSegment> segments, TimeSpan minimumSpeechDuration)
    {
        double totalMilliseconds = 0;
        foreach (SpeechSegment segment in segments)
        {
            totalMilliseconds += segment.Length.TotalMilliseconds;
        }

        return totalMilliseconds >= minimumSpeechDuration.TotalMilliseconds;
    }

    public void Dispose()
    {
        _processor.Dispose();
        _factory.Dispose();
    }
}
