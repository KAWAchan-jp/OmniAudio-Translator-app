namespace OmniAudioTranslator.Core.Capture;

/// <summary>
/// PCMストリームを一定間隔(既定6秒)ごとにチャンク化し、無音チャンクを破棄してWAVとして通知する。
/// Stream-Speech-Layerの offscreen.js の startRecorderCycle()/resetChunkState() を、
/// MediaRecorderの開始/停止サイクルから<see cref="Timer"/>ベースのバッファスワップへ置き換えたもの。
/// 発話が検出されたチャンクは<see cref="AudioNormalizer"/>でピーク正規化してからWAV化する。
/// 配信側の音量が小さくても認識できるようにするための処理(詳細は<see cref="AudioNormalizer"/>)。
///
/// 6秒周期のタイマーに加え、発話が終わって末尾無音が一定時間(既定900ms)続いた時点で
/// チャンクを早期確定する。発話がチャンク途中で終わってもタイマーを待たずにASRへ渡せるため、
/// 字幕表示までの遅延を数秒削れる(WhisperXの速さをリアルタイムストリーミング向けに移植したもの)。
/// 翻訳APIのレート制限対策として、最終確定から最小チャンク間隔(<see cref="SetMinimumChunkMillis"/>)
/// が経過するまで早期確定は行わない。
/// </summary>
public sealed class AudioChunker : IDisposable
{
    /// <summary>チャンク間隔の既定値(ミリ秒)。UIの「初期値に戻す」でも使う。</summary>
    public const int DefaultChunkMillis = 6000;

    /// <summary>発話終了と判定する末尾無音の既定値(ミリ秒)。0で早期確定を無効化する(従来のタイマー周期のみ)。</summary>
    public const int DefaultEndOfSpeechSilenceMillis = 900;

    /// <summary>
    /// 早期確定を許可する最短チャンク長の既定値(ミリ秒)。誤検出によるマイクロチャンクの発生と、
    /// 翻訳API(特にレート制限のあるGoogle無料・Gemini)の呼び出し頻度増加を防ぐ。
    /// </summary>
    public const int DefaultMinimumChunkMillis = 2000;

    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly int _bitsPerSample;
    private int _endOfSpeechSilenceMillis;
    private int _chunkMillis;
    private int _minimumChunkMillis;
    private long _lastFlushTick;
    private readonly LevelMeter _levelMeter;
    private readonly object _lock = new();
    private readonly List<byte> _buffer = [];
    private Timer? _timer;

    public AudioChunker(
        int sampleRate,
        int channels,
        int bitsPerSample,
        int chunkMillis = DefaultChunkMillis,
        int vadThresholdPercent = AudioNormalizer.DefaultVadThresholdPercent,
        int endOfSpeechSilenceMillis = DefaultEndOfSpeechSilenceMillis)
    {
        _sampleRate = sampleRate;
        _channels = channels;
        _bitsPerSample = bitsPerSample;
        _chunkMillis = chunkMillis;
        _minimumChunkMillis = DefaultMinimumChunkMillis;
        _endOfSpeechSilenceMillis = Math.Max(0, endOfSpeechSilenceMillis);
        _levelMeter = new LevelMeter(vadThresholdPercent, sampleRate, channels);
    }

    /// <summary>
    /// 発話が検出されたチャンクが確定した際に発火する(wavBytes, peakLevel, gainDb)。
    /// peakLevelは正規化前の生のピーク(%)で入力レベルの確認用、gainDbは適用した増幅量。
    /// </summary>
    public event Action<byte[], int, double>? ChunkReady;

    /// <summary>無音のため破棄されたチャンクの際に発火する(peakLevel)。</summary>
    public event Action<int>? ChunkSkipped;

    public void Start()
    {
        lock (_lock)
        {
            _buffer.Clear();
            _levelMeter.Reset();
            // セッション開始直後は直前の確定が存在しないため、早期確定を即許可する扱いにする。
            _lastFlushTick = Environment.TickCount64 - _minimumChunkMillis;
            _timer = new Timer(_ => Flush(), null, _chunkMillis, _chunkMillis);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>
    /// チャンク間隔を変更する。実行中でも停止・再開始なしで次のタイマー周期から適用される。
    /// 変更時点でバッファに溜まっている音声は次回のFlushで通常どおり出力される。
    /// </summary>
    public void SetChunkMillis(int chunkMillis)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkMillis);

        lock (_lock)
        {
            _chunkMillis = chunkMillis;
            _timer?.Change(chunkMillis, chunkMillis);
        }
    }

    /// <summary>
    /// 早期確定(発話終了検知)を許可する最短間隔(ミリ秒)を変更する。最終チャンク確定(タイマー・早期の
    /// いずれも)からこの時間が経過するまで早期確定は行わない。タイマー周期(<see cref="SetChunkMillis"/>)
    /// には影響しない。Geminiなどレート制限のある翻訳プロバイダの下限を反映するために使う。
    /// </summary>
    public void SetMinimumChunkMillis(int minimumChunkMillis)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumChunkMillis);

        lock (_lock)
        {
            _minimumChunkMillis = minimumChunkMillis;
        }
    }

    public void AddSamples(ReadOnlySpan<byte> buffer)
    {
        ChunkSnapshot? earlyFlush = null;

        lock (_lock)
        {
            _levelMeter.ProcessSamples(buffer);
            _buffer.AddRange(buffer);

            // 発話が終わって末尾無音が一定時間続いたら、タイマー周期を待たずにチャンクを確定する。
            // 最終確定からの経過が最小チャンク間隔に満たない場合は確定しない(翻訳APIのレート制限対策)。
            // 条件を満たさない間はバッファに溜め続け、後続のサンプルで再判定する。
            if (_endOfSpeechSilenceMillis > 0
                && _levelMeter.HadSpeech
                && _levelMeter.TrailingSilenceMillis >= _endOfSpeechSilenceMillis
                && Environment.TickCount64 - _lastFlushTick >= _minimumChunkMillis)
            {
                earlyFlush = TakeSnapshotLocked();
            }
        }

        // 正規化・WAV化・イベント通知は重いため、キャプチャのコールバックスレッドを止めないよう
        // スレッドプールへ逃がす(タイマー経由のFlushはタイマースレッドなので従来どおり即実行)。
        if (earlyFlush is not null)
        {
            ChunkSnapshot snapshot = earlyFlush.Value;
            Task.Run(() => RaiseChunk(snapshot));
        }
    }

    /// <summary>
    /// 発話ありと判定するピーク閾値(%)を変更する。小さい音声を拾いたいときにキャプチャ中でも変更できる。
    /// 次に処理されるサンプルから適用され、停止や再開始は不要。
    /// </summary>
    public void SetVadThresholdPercent(int thresholdPercent) => _levelMeter.ThresholdPercent = thresholdPercent;

    /// <summary>
    /// 発話終了と判定する末尾無音の時間(ミリ秒)を変更する。0で早期確定を無効化する
    /// (従来のタイマー周期のみ)。キャプチャ中でも変更でき、次のサンプルから適用される。
    /// 短くするほど字幕は早く出るが、文の途中で区切られやすくなる。
    /// </summary>
    public void SetEndOfSpeechSilenceMillis(int endOfSpeechSilenceMillis)
    {
        lock (_lock)
        {
            _endOfSpeechSilenceMillis = Math.Max(0, endOfSpeechSilenceMillis);
        }
    }

    private void Flush()
    {
        ChunkSnapshot snapshot;

        lock (_lock)
        {
            snapshot = TakeSnapshotLocked();
        }

        RaiseChunk(snapshot);
    }

    /// <summary>バッファを確定させて空にする。呼び出し側は<see cref="_lock"/>を保持していること。</summary>
    private ChunkSnapshot TakeSnapshotLocked()
    {
        var snapshot = new ChunkSnapshot([.. _buffer], _levelMeter.MaxLevel, _levelMeter.HadSpeech);
        _buffer.Clear();
        _levelMeter.Reset();
        _lastFlushTick = Environment.TickCount64;
        return snapshot;
    }

    private void RaiseChunk(ChunkSnapshot snapshot)
    {
        if (!snapshot.HadSpeech || snapshot.Pcm.Length == 0)
        {
            ChunkSkipped?.Invoke(snapshot.PeakLevel);
            return;
        }

        // ここでは正規化しない。チャンク全体のピークにはBGM・効果音も含まれるため、
        // ここで増幅するとラウドな効果音1つでゲインが決まってしまい、本命の発話だけが
        // 小さいまま後段(VAD・ASR)へ渡る。正規化は「発話区間だけを切り出した後」に
        // 行う(SpeechSegmentExtractor)か、VADで抽出できなかった場合のフォールバックとして
        // チャンク全体へかける(TranslationSessionService)。生PCMのまま渡す。
        byte[] wav = WavEncoder.Encode(snapshot.Pcm, _sampleRate, _channels, _bitsPerSample);
        ChunkReady?.Invoke(wav, snapshot.PeakLevel, 0);
    }

    /// <summary>確定時点のバッファ内容と発話判定。正規化・WAV化をロックの外へ出すために分離した。</summary>
    private readonly record struct ChunkSnapshot(byte[] Pcm, int PeakLevel, bool HadSpeech);

    public void Dispose() => Stop();
}
