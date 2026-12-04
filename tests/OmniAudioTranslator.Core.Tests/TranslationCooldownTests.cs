using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class TranslationCooldownTests
{
    [Fact]
    public void NotRateLimited_IsNotCoolingDown()
    {
        var cooldown = new TranslationCooldown(new ManualTimeProvider());

        Assert.False(cooldown.IsCoolingDown);
        Assert.Equal(TimeSpan.Zero, cooldown.Remaining);
    }

    [Fact]
    public void FirstRateLimit_WaitsInitialDuration()
    {
        var time = new ManualTimeProvider();
        var cooldown = new TranslationCooldown(time);

        TimeSpan duration = cooldown.BeginCooldown();

        Assert.Equal(TranslationCooldown.InitialDuration, duration);
        Assert.True(cooldown.IsCoolingDown);
    }

    [Fact]
    public void RepeatedRateLimits_DoubleTheWait()
    {
        // 実測では短時間の連打でブロックが20分以上続いた。待機時間は倍々に伸ばす。
        var time = new ManualTimeProvider();
        var cooldown = new TranslationCooldown(time);

        Assert.Equal(TimeSpan.FromSeconds(60), cooldown.BeginCooldown());
        Assert.Equal(TimeSpan.FromSeconds(120), cooldown.BeginCooldown());
        Assert.Equal(TimeSpan.FromSeconds(240), cooldown.BeginCooldown());
    }

    [Fact]
    public void RepeatedRateLimits_AreCappedAtMaximum()
    {
        var time = new ManualTimeProvider();
        var cooldown = new TranslationCooldown(time);

        for (int i = 0; i < 12; i++)
        {
            cooldown.BeginCooldown();
        }

        Assert.Equal(TranslationCooldown.MaxDuration, cooldown.BeginCooldown());
    }

    [Fact]
    public void SuccessfulTranslation_ResetsWait()
    {
        var time = new ManualTimeProvider();
        var cooldown = new TranslationCooldown(time);

        cooldown.BeginCooldown();
        cooldown.BeginCooldown();
        cooldown.Reset();

        Assert.False(cooldown.IsCoolingDown);
        Assert.Equal(TranslationCooldown.InitialDuration, cooldown.BeginCooldown());
    }

    [Fact]
    public void Remaining_DecreasesWithTime_AndReachesZero()
    {
        var time = new ManualTimeProvider();
        var cooldown = new TranslationCooldown(time);
        cooldown.BeginCooldown();

        time.Advance(TimeSpan.FromSeconds(45));
        Assert.Equal(TimeSpan.FromSeconds(15), cooldown.Remaining);

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(cooldown.IsCoolingDown);
        Assert.Equal(TimeSpan.Zero, cooldown.Remaining);
    }

    /// <summary>待機時間の検証用に、時刻を手動で進められる<see cref="TimeProvider"/>。</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 18, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }
}
