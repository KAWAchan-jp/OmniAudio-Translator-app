namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// Whisper.net(whisper.cpp)のデコード既定値。意図と根拠を1箇所に集約し、調整時はここだけを見る。
/// いずれも「通常チャンクは1回のgreedy推論のまま、失敗したチャンクだけ高温へフォールバックする」方針。
/// </summary>
public static class WhisperDecodeDefaults
{
    /// <summary>
    /// 無音を幻聴として捨てるno_speech確率のしきい値。whisper.cppの既定は0.6f。
    /// チャンクはVADで発話区間のみに抽出済みのため、0.5fまで厳しくすると小声の実発話を
    /// 取りこぼす側に振れる。whisper.cpp既定へ戻し、残った幻聴はentropy/logprobゲートと
    /// <see cref="HallucinationFilter"/>で抑える。
    /// </summary>
    public const float NoSpeechThreshold = 0.6f;

    /// <summary>初回デコードの温度。0はgreedy(決定的)デコード。</summary>
    public const float Temperature = 0.0f;

    /// <summary>
    /// entropy/logprobしきい値に引っかかったチャンクを再デコードする際の温度上昇幅。
    /// 0より大きくすると、反復・崩壊したチャンクだけを高温で引き直せる。
    /// </summary>
    public const float TemperatureIncrement = 0.2f;

    /// <summary>再デコードを発火させる圧縮率(エントロピー)しきい値。whisper.cpp既定相当。</summary>
    public const float EntropyThreshold = 2.4f;

    /// <summary>再デコードを発火させる平均対数確率のしきい値。whisper.cpp既定相当。</summary>
    public const float LogProbThreshold = -1.0f;
}
