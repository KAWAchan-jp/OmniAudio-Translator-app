namespace OmniAudioTranslator.Core.Orchestration;

/// <summary>
/// 発話検出（VAD）ゲートの集計。効果音・BGMだけのチャンクをどれだけ捨てられたかを
/// 一度限りのステータス文言ではなく常設表示で確認できるようにするためのもの。
/// </summary>
public readonly record struct SpeechCheckStats(int Checked, int Skipped)
{
    /// <summary>判定したチャンクのうち非発話としてスキップした割合(%)。</summary>
    public double SkippedPercent => Checked == 0 ? 0 : Skipped * 100.0 / Checked;
}
