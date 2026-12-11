namespace OmniAudioTranslator.Core.Capture;

/// <summary>
/// 簡易VAD(発話区間検出)。16bit PCMバッファの絶対値ピークをパーセント換算し、
/// 閾値(既定10%)を超えたら発話ありと判定する。
/// Stream-Speech-Layerの offscreen.js の startLevelMeter() (Web Audio AnalyserNodeによる
/// 周波数ドメインのピーク検出)を、時間ドメインの振幅ピーク検出に置き換えたもの
/// (実装計画の移植方針: AnalyserNodeピーク検出→NAudio/生PCMピーク検出への置換)。
/// </summary>
public sealed class LevelMeter
{
    private readonly int _sampleRate;
    private readonly int _channels;
    private int _thresholdPercent;
    private long _silenceSamples;

    public LevelMeter(int thresholdPercent = 10, int sampleRate = 16000, int channels = 1)
    {
        _sampleRate = sampleRate;
        _channels = Math.Max(1, channels);
        ThresholdPercent = thresholdPercent;
    }

    /// <summary>
    /// 発話ありと判定するピーク閾値(%)。キャプチャ中でも変更できるようプロパティにしている
    /// (変更はUIスレッドから、参照はキャプチャスレッドから行われるがintの読み書きは原子的)。
    /// </summary>
    public int ThresholdPercent
    {
        get => _thresholdPercent;
        set => _thresholdPercent = Math.Clamp(value, 1, 100);
    }

    /// <summary>直近のリセット以降に観測した最大レベル(0-100)。</summary>
    public int MaxLevel { get; private set; }

    /// <summary>直近のリセット以降に閾値以上のレベルを観測したか。</summary>
    public bool HadSpeech { get; private set; }

    /// <summary>
    /// 最後に閾値以上のレベルを観測してからの経過時間(ミリ秒)。発話が終わってどれだけ
    /// 無音が続いているかの判定(<see cref="AudioChunker"/>の早期確定)に使う。
    /// 一度も発話を観測していない場合も、リセットからの無音時間として増え続ける。
    /// </summary>
    public int TrailingSilenceMillis => (int)(_silenceSamples * 1000 / _sampleRate);

    public void Reset()
    {
        MaxLevel = 0;
        HadSpeech = false;
        _silenceSamples = 0;
    }

    /// <summary>リトルエンディアンの16bit PCMバッファを処理し、内部状態を更新する。</summary>
    public void ProcessSamples(ReadOnlySpan<byte> buffer)
    {
        int peakAbs = 0;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            short sample = (short)(buffer[i] | (buffer[i + 1] << 8));
            int abs = Math.Abs((int)sample);
            if (abs > peakAbs)
            {
                peakAbs = abs;
            }
        }

        int level = (int)Math.Round(peakAbs / (double)short.MaxValue * 100);
        if (level > MaxLevel)
        {
            MaxLevel = level;
        }

        if (level >= _thresholdPercent)
        {
            HadSpeech = true;
            _silenceSamples = 0;
        }
        else
        {
            // 16bit PCM想定。バイト数→サンプル数→チャネル数で割ってフレーム数にする。
            // 端数(16bit境界・チャネル境界に満たない末尾)は切り捨ててよい(数ミリ秒の誤差に相当)。
            _silenceSamples += buffer.Length / 2 / _channels;
        }
    }
}
