namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// 翻訳プロバイダのレート制限(429)後にリクエストを止めておく時間を管理する。
/// Google翻訳（無料）は非公式エンドポイントで、短時間の連続利用でブロックされる。実測では
/// 1分間隔の再試行でも20分以上429が続いた。429のたびに即リトライすると解除を遅らせるだけなので、
/// 待機時間を倍々に伸ばし、成功したらリセットする。
/// </summary>
public sealed class TranslationCooldown
{
    /// <summary>最初のレート制限で待つ時間。</summary>
    public static readonly TimeSpan InitialDuration = TimeSpan.FromSeconds(60);

    /// <summary>倍々に伸ばす上限。これ以上待っても改善しないため打ち切る。</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _timeProvider;
    private TimeSpan _currentDuration = TimeSpan.Zero;
    private DateTimeOffset _resumeAt;

    public TranslationCooldown(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>429を受けたときに呼ぶ。待機時間を60秒から倍々に伸ばして再開時刻を設定する。</summary>
    public TimeSpan BeginCooldown()
    {
        _currentDuration = _currentDuration == TimeSpan.Zero
            ? InitialDuration
            : TimeSpan.FromTicks(Math.Min(_currentDuration.Ticks * 2, MaxDuration.Ticks));

        _resumeAt = _timeProvider.GetUtcNow() + _currentDuration;
        return _currentDuration;
    }

    /// <summary>待機中なら残り時間、待機不要なら<c>TimeSpan.Zero</c>。</summary>
    public TimeSpan Remaining
    {
        get
        {
            TimeSpan remaining = _resumeAt - _timeProvider.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public bool IsCoolingDown => Remaining > TimeSpan.Zero;

    /// <summary>翻訳が成功したときに呼ぶ。次に429を受けたらまた60秒からやり直す。</summary>
    public void Reset()
    {
        _currentDuration = TimeSpan.Zero;
        _resumeAt = default;
    }
}
