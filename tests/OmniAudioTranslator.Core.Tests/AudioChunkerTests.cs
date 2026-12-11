using OmniAudioTranslator.Core.Capture;

namespace OmniAudioTranslator.Core.Tests;

public class AudioChunkerTests
{
    [Fact]
    public async Task SilentChunk_IsSkipped()
    {
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 50, vadThresholdPercent: 10);
        var skippedTcs = new TaskCompletionSource<int>();
        chunker.ChunkSkipped += level => skippedTcs.TrySetResult(level);
        chunker.ChunkReady += (_, _, _) => skippedTcs.TrySetException(new InvalidOperationException("無音チャンクなのにChunkReadyが発火した"));

        chunker.Start();
        chunker.AddSamples(new byte[3200]); // 全て無音

        int level = await skippedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, level);
    }

    [Fact]
    public async Task LoudChunk_ProducesWavChunk()
    {
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 50, vadThresholdPercent: 10);
        var readyTcs = new TaskCompletionSource<(byte[] Wav, int Level)>();
        chunker.ChunkReady += (wav, level, _) => readyTcs.TrySetResult((wav, level));

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));

        (byte[] wav, int level) = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(level >= 10);
        Assert.True(wav.Length > 44);
        Assert.Equal((byte)'R', wav[0]);
        Assert.Equal((byte)'I', wav[1]);
        Assert.Equal((byte)'F', wav[2]);
        Assert.Equal((byte)'F', wav[3]);
    }

    [Fact]
    public async Task QuietChunk_BelowDefaultThreshold_IsStillRecognized()
    {
        // 既定の閾値(2%)をわずかに超える小さい音声。以前の固定10%閾値では捨てられていたケース。
        // 正規化は「発話区間の切り出し後」に行う設計へ移したため、チャンカーは生PCMのWAVを渡すだけでよい。
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 50);
        var readyTcs = new TaskCompletionSource<int>();
        chunker.ChunkReady += (_, level, _) => readyTcs.TrySetResult(level);
        chunker.ChunkSkipped += _ => readyTcs.TrySetException(new InvalidOperationException("小さいが発話ありのチャンクが無音扱いされた"));

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: (short)(short.MaxValue * 0.04)));

        int level = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.InRange(level, 3, 5);
    }

    [Fact]
    public async Task ChunkReady_GainIsAlwaysZero_AmplificationHappensDownstream()
    {
        // 増幅は発話区間の切り出し後(SpeechSegmentExtractor)またはVAD失敗時のフォールバックへ移した。
        // チャンカー自身はゲインを持たない(常に0)。
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 50);
        var readyTcs = new TaskCompletionSource<double>();
        chunker.ChunkReady += (_, _, gainDb) => readyTcs.TrySetResult(gainDb);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: (short)(short.MaxValue * 0.95)));

        double gainDb = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, gainDb);
    }

    [Fact]
    public async Task SetVadThresholdPercent_WhileRunning_TakesEffectForNextChunk()
    {
        // 起動時は既定の2%。ピーク1%相当の音声は一度目は無音として捨てられる。
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 50);
        var firstResult = new TaskCompletionSource<bool>();
        chunker.ChunkSkipped += _ => firstResult.TrySetResult(true);
        chunker.ChunkReady += (_, _, _) => firstResult.TrySetResult(false);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: (short)(short.MaxValue * 0.01)));

        Assert.True(await firstResult.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // 実行中に1%へ下げると、次のチャンクから発話として扱われる(停止・再開始は不要)。
        chunker.SetVadThresholdPercent(1);
        var secondResult = new TaskCompletionSource<int>();
        chunker.ChunkReady += (_, level, _) => secondResult.TrySetResult(level);
        chunker.ChunkSkipped += _ => secondResult.TrySetException(new InvalidOperationException("しきい値を下げたのに無音扱いされた"));

        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: (short)(short.MaxValue * 0.01)));

        int level = await secondResult.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.InRange(level, 1, 2);
    }

    [Fact]
    public async Task SetChunkMillis_WhileRunning_ChangesTimerPeriod()
    {
        // 60秒周期で開始し、実行中に50msへ短縮しても停止・再開始なしでチャンクが出ることを確認する。
        using var chunker = new AudioChunker(sampleRate: 16000, channels: 1, bitsPerSample: 16, chunkMillis: 60000);
        var readyTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => readyTcs.TrySetResult(true);
        chunker.ChunkSkipped += _ => readyTcs.TrySetResult(false);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.SetChunkMillis(50);

        Assert.True(await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SpeechEndedMidChunk_FlushesEarly_BeforeTimerPeriod()
    {
        // タイマー周期60秒に対し、発話の後に末尾無音100msが続いた時点で早期確定する。
        // リアルタイム字幕のレイテンシ削減(発話終了検知)の中核となる動作。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 100);
        var readyTcs = new TaskCompletionSource<byte[]>();
        chunker.ChunkReady += (wav, _, _) => readyTcs.TrySetResult(wav);
        chunker.ChunkSkipped += _ => readyTcs.TrySetException(new InvalidOperationException("発話ありなのに無音扱いされた"));

        chunker.Start();
        chunker.SetMinimumChunkMillis(100); // テスト即実行のため既定2000msだと経過時間不足になる
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000)); // 発話50ms
        chunker.AddSamples(new byte[3200]); // 無音100ms

        byte[] wav = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(wav.Length > 44);
    }

    [Fact]
    public async Task NoEarlyFlush_WhenTrailingSilenceShorterThanThreshold()
    {
        // 末尾無音が発話終了判定(既定900ms)に満たない間は、タイマー周期まで確定しない。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 900);
        var readyTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => readyTcs.TrySetResult(true);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000)); // 発話50ms
        chunker.AddSamples(new byte[3200]); // 無音100ms(判定閾値900ms未満)

        await Task.Delay(300);
        Assert.False(readyTcs.Task.IsCompleted);
    }

    [Fact]
    public async Task MinimumInterval_AllowsEarlyFlushAgain_AfterIntervalElapsed()
    {
        // 最小チャンク間隔が経過すれば、抑制中に溜めた発話を早期確定できる。
        // これがGeminiなどの下限(8秒)でも「次の確定が発話終了に寄る」効果の正体。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 100);
        chunker.SetMinimumChunkMillis(100);
        var firstTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => firstTcs.TrySetResult(true);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]);

        Assert.True(await firstTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // 直後の発話→無音は最小間隔(1000ms)未満なので確定しない。
        chunker.SetMinimumChunkMillis(1000);
        var secondTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => secondTcs.TrySetResult(true);
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]);
        await Task.Delay(1100);

        // 間隔が経過した後のサンプルで条件が再評価され、早期確定できる。
        chunker.AddSamples(new byte[3200]);

        Assert.True(await secondTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task NoEarlyFlush_WhenEndOfSpeechSilenceMillisIsZero()
    {
        // EndOfSpeechSilenceMillis=0は早期確定の無効化(従来のタイマー周期のみ)。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 0);
        var readyTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => readyTcs.TrySetResult(true);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]);

        await Task.Delay(300);
        Assert.False(readyTcs.Task.IsCompleted);
    }

    [Fact]
    public async Task MinimumInterval_SuppressesSecondEarlyFlush()
    {
        // 早期確定の直後は最小チャンク間隔が経過するまで次の早期確定を行わない。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 100);
        chunker.SetMinimumChunkMillis(1000);
        var firstTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => firstTcs.TrySetResult(true);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]);

        Assert.True(await firstTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // 直後に再度発話→無音としても、最小間隔未満なので確定しない。
        var secondTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => secondTcs.TrySetResult(true);
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]);

        await Task.Delay(300);
        Assert.False(secondTcs.Task.IsCompleted);
    }

    [Fact]
    public async Task SetEndOfSpeechSilenceMillis_WhileRunning_AppliesToNextSamples()
    {
        // 900msで開始する。発話後に無音500msを溜めても確定しないが、
        // 実行中に100msへ短縮すると、次の無音サンプルで早期確定する(停止・再開始は不要)。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 900);
        chunker.SetMinimumChunkMillis(100);

        var readyTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => readyTcs.TrySetResult(true);

        chunker.Start();
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000)); // 発話50ms
        chunker.AddSamples(new byte[16000]); // 無音500ms(判定900ms未満)

        await Task.Delay(200);
        Assert.False(readyTcs.Task.IsCompleted);

        chunker.SetEndOfSpeechSilenceMillis(100);
        chunker.AddSamples(new byte[16000]); // 無音を追加で500ms(累計1000ms)

        Assert.True(await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SetEndOfSpeechSilenceMillis_Zero_DisablesEarlyFlushWhileRunning()
    {
        // 実行中に0へ変更すると早期確定が無効になる(従来のタイマー周期のみ)。
        using var chunker = new AudioChunker(
            sampleRate: 16000, channels: 1, bitsPerSample: 16,
            chunkMillis: 60000, vadThresholdPercent: 10,
            endOfSpeechSilenceMillis: 100);
        chunker.SetMinimumChunkMillis(100);

        var readyTcs = new TaskCompletionSource<bool>();
        chunker.ChunkReady += (_, _, _) => readyTcs.TrySetResult(true);

        chunker.Start();
        chunker.SetEndOfSpeechSilenceMillis(0);
        chunker.AddSamples(BuildConstantSamples(sampleCount: 800, amplitude: 20000));
        chunker.AddSamples(new byte[3200]); // 無音100ms(以前なら確定する量)

        await Task.Delay(300);
        Assert.False(readyTcs.Task.IsCompleted);
    }

    private static byte[] BuildConstantSamples(int sampleCount, short amplitude)
    {
        var buffer = new byte[sampleCount * 2];
        for (int i = 0; i < sampleCount; i++)
        {
            buffer[i * 2] = (byte)(amplitude & 0xFF);
            buffer[(i * 2) + 1] = (byte)((amplitude >> 8) & 0xFF);
        }

        return buffer;
    }
}
