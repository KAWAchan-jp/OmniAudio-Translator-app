using System.Net;
using System.Text;
using NAudio.Wave;
using OmniAudioTranslator.Core.Capture;
using OmniAudioTranslator.Core.Localization;
using OmniAudioTranslator.Core.Transcription;
using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Orchestration;

/// <summary>
/// Capture→Chunker→ASR→翻訳の一連のパイプラインを制御する。
/// 翻訳プロバイダが未指定の場合は認識結果をそのまま通知する(Phase4の社内MVPラインとの後方互換)。
/// </summary>
public sealed class TranslationSessionService : IDisposable
{
    private readonly IProcessAudioCapture _capture;
    private readonly AudioChunker _chunker;
    private readonly ITranscriptionProvider _transcriptionProvider;
    // 発話が含まれないチャンク(効果音・BGMのみ)をASRへ渡さないためのゲート。
    private readonly SileroSpeechGate? _speechGate;
    private ITranslationProvider? _translationProvider;
    // レート制限(429)後の連続リクエストを止める。実測で短時間の連打はブロックを長引かせるだけだった。
    private readonly TranslationCooldown _translationCooldown = new();
    // 同じ文が再登場したときに翻訳APIを呼び直さないためのセッション内キャッシュ。
    private readonly TranslationCache _translationCache = new();
    // 直前のチャンクで実際に表示した認識結果。連続する同一字幕を二重に出さないために使う。
    private string? _lastEmittedText;
    // UIから変更される。各チャンクの処理開始時に読み取ることで、進行中の認識を中断せず次のチャンクから反映する。
    private string _targetLanguage;
    private string _sourceLanguage;

    // ASRエンジン(WhisperNetProvider)は1回に1リクエストずつ処理する前提のため、チャンクの認識を直列化する。
    // 未直列化のままだと新しいチャンクが次々にASR呼び出しへ流れ込み、ネイティブ実装側の同時アクセスにより
    // 応答が返らなくなる不具合を実機で確認した。処理が追いつかない場合は新しいチャンクを間引いて破棄する
    // (ライブ字幕用途では古いチャンクを溜め込むより、間引いて最新に追従する方が望ましい)。
    private readonly SemaphoreSlim _transcriptionGate = new(1, 1);

    // Dispose後に遅れて届いたチャンクを処理しないための印。
    private volatile bool _stopped;

    // 発話検出（VAD）ゲートの効果を常設表示で確認するための集計。
    // スキップ時の文言はすぐ次のチャンクの文言に上書きされて読めないため、回数と割合を別途通知する。
    private int _speechCheckedCount;
    private int _speechSkippedCount;

    public TranslationSessionService(
        IProcessAudioCapture capture,
        AudioChunker chunker,
        ITranscriptionProvider transcriptionProvider,
        ITranslationProvider? translationProvider = null,
        string targetLanguage = "ja",
        string sourceLanguage = "auto",
        SileroSpeechGate? speechGate = null)
    {
        _capture = capture;
        _chunker = chunker;
        _transcriptionProvider = transcriptionProvider;
        _speechGate = speechGate;
        _translationProvider = translationProvider;
        _targetLanguage = targetLanguage;
        _sourceLanguage = sourceLanguage;

        _capture.DataAvailable += OnDataAvailable;
        _capture.CaptureFailed += OnCaptureFailed;
        _chunker.ChunkReady += OnChunkReady;
        _chunker.ChunkSkipped += peakLevel => StatusChanged?.Invoke(Strings.Format("session.silence_skipped", peakLevel));

        // 発話終了検知による早期チャンク確定が、初期プロバイダのレート制限を超えないよう下限を反映する。
        ApplyMinimumChunkInterval(translationProvider);
    }

    /// <summary>
    /// 認識結果のテキストが確定するたびに発火する。第1引数は認識結果(元言語)、第2引数は翻訳結果
    /// (翻訳プロバイダ未指定または翻訳失敗時はnull)。
    /// </summary>
    public event Action<string, string?>? TranscriptReady;

    /// <summary>状態文言が変化するたびに発火する(UIのステータス表示用)。</summary>
    public event Action<string>? StatusChanged;

    /// <summary>
    /// 発話検出（VAD）の集計が更新されるたびに発火する。スキップ有無が一目で分かるよう、
    /// UI側でステータス欄とは別に常設表示するために使う。
    /// </summary>
    public event Action<SpeechCheckStats>? SpeechCheckStatsChanged;

    /// <summary>
    /// デバッグ用の詳細エラーが発生するたびに発火する。HTTPステータスや応答本文など、
    /// ステータス欄には収まらない情報を含む(UIの詳細欄・ログファイル用)。
    /// </summary>
    public event Action<string>? ErrorDetailRaised;

    /// <summary>
    /// 利用者が対処すべき異常(レート制限・翻訳エラー等)が発生したときに発火する。
    /// ステータス文言は次のチャンクですぐ上書きされるため、消えない警告表示用に別経路で通知する。
    /// 正常終了時にnullを渡して解除する。
    /// </summary>
    public event Action<string?>? WarningChanged;

    public async Task StartAsync(int processId, CancellationToken cancellationToken = default)
    {
        // 前回のセッションの字幕・キャッシュを持ち越さない。
        _lastEmittedText = null;
        _translationCache.Clear();

        StatusChanged?.Invoke(Strings.Get("session.starting_capture"));
        await _capture.StartAsync(processId, cancellationToken: cancellationToken).ConfigureAwait(false);
        _chunker.Start();
        StatusChanged?.Invoke(Strings.Get("session.recognizing"));
    }

    public void Stop()
    {
        _chunker.Stop();
        _capture.Stop();
        _lastEmittedText = null;
        _translationCache.Clear();
        StatusChanged?.Invoke(Strings.Get("session.stopped"));
    }

    /// <summary>
    /// 認識元言語と翻訳先言語を更新する。現在処理中のチャンクは従来設定のまま完了させ、
    /// 次に処理を開始するチャンクから新しい設定を使うため、キャプチャの停止・再開始は不要である。
    /// </summary>
    public void UpdateLanguages(string sourceLanguage, string targetLanguage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceLanguage);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLanguage);
        Volatile.Write(ref _sourceLanguage, sourceLanguage);
        Volatile.Write(ref _targetLanguage, targetLanguage);
        // 宛先言語が変わると同じ原文でも表示すべき訳が変わるため、重複判定をやり直す。
        _lastEmittedText = null;
    }

    /// <summary>翻訳プロバイダを更新する。次に処理を開始するチャンクから新しいプロバイダを使い、
    /// 早期チャンク確定の頻度上限も新しいプロバイダのレート制限に合わせて変わる。</summary>
    public void UpdateTranslationProvider(ITranslationProvider? translationProvider)
    {
        Volatile.Write(ref _translationProvider, translationProvider);
        // プロバイダが変わると同じ原文でも訳が変わるため、重複判定をやり直す。
        _lastEmittedText = null;
        ApplyMinimumChunkInterval(translationProvider);
    }

    /// <summary>
    /// 発話終了検知による早期チャンク確定が翻訳APIのレート制限(Google無料のIPブロック・Geminiの10 RPM)
    /// を超えないよう、プロバイダが宣言する最小間隔をチャンカーへ反映する。
    /// </summary>
    private void ApplyMinimumChunkInterval(ITranslationProvider? provider)
    {
        int floor = Math.Max(
            provider?.MinimumChunkMillis ?? ITranslationProvider.DefaultMinimumChunkMillis,
            AudioChunker.DefaultMinimumChunkMillis);
        _chunker.SetMinimumChunkMillis(floor);
    }

    /// <summary>
    /// 発話ありと判定するピーク閾値(%)を更新する。小さい音声を拾いたいときに実行中でも変更でき、
    /// キャプチャの停止・再開始は不要(次のサンプルから適用される)。
    /// </summary>
    public void UpdateVadThreshold(int thresholdPercent) => _chunker.SetVadThresholdPercent(thresholdPercent);

    /// <summary>
    /// 発話終了と判定する末尾無音時間(ミリ秒)を更新する。0で早期確定を無効化する。
    /// 実行中でも停止・再開始なしで次のサンプルから適用される
    /// (発話が途切れたらすぐ字幕を出すか、文の区切りを優先するかを利用者が選べるようにするため)。
    /// </summary>
    public void UpdateEndOfSpeechSilence(int endOfSpeechSilenceMillis) =>
        _chunker.SetEndOfSpeechSilenceMillis(endOfSpeechSilenceMillis);

    /// <summary>
    /// チャンク間隔を更新する。実行中でも停止・再開始なしで次のタイマー周期から適用される
    /// (Gemini選択時のレート制限対策などで使用)。
    /// </summary>
    public void UpdateChunkMillis(int chunkMillis) => _chunker.SetChunkMillis(chunkMillis);

    private void OnDataAvailable(byte[] buffer, int count) => _chunker.AddSamples(buffer.AsSpan(0, count));

    /// <summary>
    /// VADでチャンクの発話区間を取得し、発話部分だけを切り出したWAVを返す。
    /// 発話が無い(または短すぎる)場合は<c>HasSpeech=false</c>を返してASRを呼ばない。
    /// <paramref name="Wav"/>がnullなら抽出できなかった(またはVADが失敗した)ことを示し、
    /// 呼び出し側は元のチャンク全体で認識する。VAD自体の失敗で字幕は止めない方針のため、
    /// 失敗時は「発話あり・抽出なし」としてASRへ進める(誤検出より取りこぼしを避ける)。
    /// </summary>
    private async Task<ExtractionResult> ExtractSpeechAsync(byte[] wavBytes)
    {
        if (_speechGate is null)
        {
            // VAD無効時は発話区間の切り出しができないため、チャンク全体をここで正規化する
            // (AudioChunkerからは生PCMが届くようになったため)。
            try
            {
                (byte[] normalized, double gainDb) = NormalizeWav(wavBytes);
                return new ExtractionResult(HasSpeech: true, Wav: normalized, GainDb: gainDb);
            }
            catch
            {
                return new ExtractionResult(HasSpeech: true, Wav: wavBytes, GainDb: 0);
            }
        }

        try
        {
            using var rawStream = new MemoryStream(wavBytes);
            using Stream stream16k = WavResampler.To16k(rawStream);
            byte[] wav16k = ReadAllBytes(stream16k);

            // VADは小さい音声だと発話を取りこぼすため、検出前にチャンク全体を粗く正規化する。
            // ただしこの正規化は「チャンク全体のピーク」基準なのでラウドな効果音があると頭打ちになる。
            // 切り出した後の発話区間は改めて区間ピークで正規化し直す(SpeechSegmentExtractor)。
            (byte[] normalized16k, double chunkGainDb) = NormalizeWav(wav16k);

            IReadOnlyList<SpeechSegment> segments =
                await _speechGate.DetectSpeechSegmentsAsync(new MemoryStream(normalized16k)).ConfigureAwait(false);

            if (!SileroSpeechGate.HasSufficientSpeech(segments, SileroSpeechGate.DefaultMinimumSpeechDuration))
            {
                return new ExtractionResult(HasSpeech: false, Wav: null, GainDb: 0);
            }

            try
            {
                // 発話区間だけを連結してASRへ渡す。発話0.5秒＋BGM5.5秒のチャンクからBGMを物理的に除ける。
                ExtractedSpeech? extracted = SpeechSegmentExtractor.Extract(normalized16k, segments);
                if (extracted is null)
                {
                    // 切り出せなかっただけなので、字幕は止めず元のチャンク全体(正規化済み)で認識する。
                    StatusChanged?.Invoke(Strings.Get("session.speech_extraction_failed"));
                    return new ExtractionResult(HasSpeech: true, Wav: normalized16k, GainDb: chunkGainDb);
                }

                return new ExtractionResult(HasSpeech: true, extracted.Value.Wav, extracted.Value.GainDb);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
            {
                ReportError(
                    Strings.Get("session.speech_extraction_failed"),
                    BuildErrorDetail("speech_extraction", ex.ToString(), null));
                return new ExtractionResult(HasSpeech: true, Wav: normalized16k, GainDb: chunkGainDb);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ObjectDisposedException)
        {
            ReportError(Strings.Format("session.vad_failed", ex.Message), BuildErrorDetail("vad", ex.ToString(), null));
            // VAD自体が失敗したら、正規化したチャンク全体で認識する(誤検出より取りこぼしを避ける)。
            try
            {
                (byte[] fallback, double gainDb) = NormalizeWav(wavBytes);
                return new ExtractionResult(HasSpeech: true, Wav: fallback, GainDb: gainDb);
            }
            catch
            {
                return new ExtractionResult(HasSpeech: true, Wav: wavBytes, GainDb: 0);
            }
        }
    }

    /// <summary>
    /// WAVのPCMを<see cref="AudioNormalizer"/>で正規化し、同じ形式のWAVに詰め直す。
    /// チャンネル数・サンプルレート・ビット深度は入力のまま維持する。
    /// </summary>
    private static (byte[] Wav, double GainDb) NormalizeWav(byte[] wavBytes)
    {
        using var stream = new MemoryStream(wavBytes, writable: false);
        using var reader = new WaveFileReader(stream);
        WaveFormat format = reader.WaveFormat;

        byte[] pcm = new byte[reader.Length];
        int total = 0;
        while (total < pcm.Length)
        {
            int read = reader.Read(pcm, total, pcm.Length - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        AudioNormalizationResult normalized = AudioNormalizer.Normalize(pcm.AsSpan(0, total));
        byte[] wav = WavEncoder.Encode(normalized.Pcm, format.SampleRate, format.Channels, format.BitsPerSample);
        return (wav, normalized.GainDb);
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>
    /// VAD判定の結果。<paramref name="HasSpeech"/>がfalseならASRを呼ばない。
    /// <paramref name="Wav"/>はASRへ渡す音声(正規化済み)、<paramref name="GainDb"/>はその増幅量。
    /// </summary>
    private readonly record struct ExtractionResult(bool HasSpeech, byte[]? Wav, double GainDb);

    private void OnCaptureFailed(Exception ex) =>
        StatusChanged?.Invoke(Strings.Format("session.capture_failed", ex.Message));

    // async voidのため、ここから例外が抜けるとプロセスごと落ちる。停止処理と競合して
    // 破棄済みリソースに触れるケース(ObjectDisposedException)で実際にクラッシュしたため、
    // メソッド全体を必ず捕捉する。
    // チャンク確定時の増幅量(第3引数)は現在 AudioChunker 側では常に0(正規化は抽出後へ移動)のため、
    // ここでは受け取るだけで使わない。実際の増幅量は ExtractSpeechAsync の結果から得る。
    private async void OnChunkReady(byte[] wavBytes, int peakLevel, double gainDb)
    {
        try
        {
            await ProcessChunkAsync(wavBytes, peakLevel).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 停止処理と競合しただけなので無視する(セッションは既に終了している)
        }
        catch (Exception ex)
        {
            ReportError(Strings.Format("session.recognition_error", ex.Message), BuildErrorDetail("recognition", ex.ToString(), null));
        }
    }

    private async Task ProcessChunkAsync(byte[] wavBytes, int peakLevel)
    {
        if (_stopped || !await _transcriptionGate.WaitAsync(0).ConfigureAwait(false))
        {
            StatusChanged?.Invoke(Strings.Get("session.chunk_dropped_busy"));
            return;
        }

        try
        {
            // 発話が含まれないチャンク(効果音・BGMのみ)はASRへ渡さない。
            // Whisperは非音声を渡されても何かを出力するため、そのまま流すと無意味な字幕・訳文になる。
            // 発話がある場合も、発話区間だけを切り出して非発話音(効果音・BGM)を物理的に除く。
            ExtractionResult extraction = await ExtractSpeechAsync(wavBytes).ConfigureAwait(false);
            if (_speechGate is not null)
            {
                _speechCheckedCount++;
                if (!extraction.HasSpeech)
                {
                    _speechSkippedCount++;
                }

                SpeechCheckStatsChanged?.Invoke(new SpeechCheckStats(_speechCheckedCount, _speechSkippedCount));
            }

            if (!extraction.HasSpeech)
            {
                return;
            }

            // 発話区間のみ、または(VAD失敗時)正規化したチャンク全体を認識する。
            // 正規化は既に ExtractSpeechAsync 側で済んでいるため、ここでは得られた増幅量を表示に使うだけ。
            byte[] audioToTranscribe = extraction.Wav ?? wavBytes;
            double gainDb = extraction.GainDb;

            // 増幅した場合は入力が小さかったことを併記する。音声が出ていない・小さいままという
            // 相談のときに、どこで減衰しているかを利用者が判断できるようにするため。
            StatusChanged?.Invoke(gainDb >= 1
                ? Strings.Format("session.recognizing_chunk_amplified", audioToTranscribe.Length / 1024, peakLevel, gainDb)
                : Strings.Format("session.recognizing_chunk", audioToTranscribe.Length / 1024));

            // チャンクごとにスナップショットを取る。UI操作と競合しても1チャンク内の設定は一貫させる。
            string sourceLanguage = Volatile.Read(ref _sourceLanguage);
            string targetLanguage = Volatile.Read(ref _targetLanguage);
            ITranslationProvider? translationProvider = Volatile.Read(ref _translationProvider);

            using var stream = new MemoryStream(audioToTranscribe);
            TranscriptionResult result = await _transcriptionProvider.TranscribeAsync(stream, sourceLanguage).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(result.Text))
            {
                StatusChanged?.Invoke(Strings.Get("session.empty_result"));
                return;
            }

            if (HallucinationFilter.IsLikelyHallucination(result.Text))
            {
                StatusChanged?.Invoke(Strings.Get("session.hallucination_discarded"));
                return;
            }

            // 直前と同じ内容なら二重表示せず、翻訳APIも呼ばない。
            // 連続するチャンクや、早期確定とタイマー確定の重なりで同じ文が届くことがある。
            string? previousText = _lastEmittedText;
            if (previousText is not null && HallucinationFilter.AreNearDuplicate(previousText, result.Text))
            {
                StatusChanged?.Invoke(Strings.Get("session.duplicate_skipped"));
                return;
            }

            string? translatedText = null;
            // 元言語が宛先言語と同じなら翻訳APIを呼ばない。autoの場合はASRの検出言語で判定する。
            // 訳文をnullにして、オーバーレイには認識結果の1行だけを出させる。
            bool skipTranslation = translationProvider is not null
                && LanguagePair.IsSameLanguage(sourceLanguage, targetLanguage, result.Language);

            if (translationProvider is not null && !skipTranslation)
            {
                string cacheKey = TranslationCache.CreateKey(
                    translationProvider.CacheKey,
                    targetLanguage,
                    result.Text);

                if (_translationCache.TryGet(cacheKey, out string cachedTranslation))
                {
                    // 同じ原文の訳が既にある。レート制限中でも表示できる。
                    // ただしプロバイダの制限が解除された証拠にはならないため、クールダウンは解除しない。
                    translatedText = cachedTranslation;
                    StatusChanged?.Invoke(Strings.Get("session.translation_cached"));
                }
                else if (_translationCooldown.IsCoolingDown)
                {
                    // レート制限中は送らない。連打するとブロックが長引くだけなので、残り時間を警告に出す。
                    // 毎チャンク秒数が変わると表示がちらつくため、10秒単位に丸める。
                    WarningChanged?.Invoke(Strings.Format(
                        "session.warning_cooldown",
                        RoundUpToTenSeconds(_translationCooldown.Remaining)));
                    StatusChanged?.Invoke(Strings.Get("session.translation_skipped_cooldown"));
                }
                else
                {
                    try
                    {
                        StatusChanged?.Invoke(Strings.Get("session.translating"));
                        translatedText = await translationProvider.TranslateAsync(result.Text, targetLanguage).ConfigureAwait(false);

                        if (!string.IsNullOrEmpty(translatedText))
                        {
                            _translationCache.Set(cacheKey, translatedText);
                        }

                        // 前回まで警告が出ていたなら、翻訳が通った時点で解除する。
                        _translationCooldown.Reset();
                        WarningChanged?.Invoke(null);
                    }
                    catch (TranslationProviderException ex)
                    {
                        if (ex.IsRateLimited)
                        {
                            TimeSpan duration = _translationCooldown.BeginCooldown();
                            WarningChanged?.Invoke(Strings.Format(
                                "session.warning_rate_limited_cooldown",
                                (int)Math.Ceiling(duration.TotalSeconds)));
                        }
                        else
                        {
                            WarningChanged?.Invoke(Strings.Format("session.warning_translation_error", ex.Message));
                        }

                        ReportError(
                            ex.IsRateLimited
                                ? Strings.Get("session.translation_rate_limited")
                                : Strings.Format("session.translation_error", ex.Message),
                            BuildErrorDetail("translation", ex.Message, null));
                    }
                }
            }

            // 訳文が原文と完全一致した場合、オーバーレイは同じ文を二重に出さないよう1行だけ表示する。
            // ただし黙って原文行が消えると「原文が表示されない」不具合に見えるため、宛先言語が音声の言語と
            // 同じ可能性がある旨を明示する(実際にユーザーが誤解した経緯があるため)。
            if (skipTranslation)
            {
                StatusChanged?.Invoke(Strings.Get("session.translation_skipped_same_language"));
            }
            else if (translationProvider is not null
                && !string.IsNullOrEmpty(translatedText)
                && translatedText == result.Text)
            {
                StatusChanged?.Invoke(Strings.Get("session.translation_identical"));
            }
            else
            {
                StatusChanged?.Invoke(Strings.Get("session.result_shown"));
            }

            // 次チャンクの重複判定に使う。翻訳に失敗しても原文は表示するため、ここで更新する。
            _lastEmittedText = result.Text;
            TranscriptReady?.Invoke(result.Text, translatedText);
        }
        catch (TranscriptionProviderException ex)
        {
            ReportTranscriptionError(ex);
        }
        catch (Exception ex)
        {
            ReportError(
                Strings.Format("session.recognition_error", ex.Message),
                BuildErrorDetail("recognition", ex.ToString(), null));
        }
        finally
        {
            _transcriptionGate.Release();
        }
    }

    /// <summary>ステータス欄の要約と、詳細欄・ログ用の詳細を同時に通知する。</summary>
    private void ReportError(string summary, string detail)
    {
        StatusChanged?.Invoke(summary);
        ErrorDetailRaised?.Invoke(detail);
    }

    /// <summary>
    /// クラウドASRの失敗を、レート制限かどうかで文言を分けつつ詳細付きで通知する。
    /// 原因(HTTPステータス・応答本文)を残すことで、キー不正や利用上限の切り分けを容易にする。
    /// </summary>
    private void ReportTranscriptionError(TranscriptionProviderException ex)
    {
        string summary = ex.IsRateLimited
            ? Strings.Get("session.transcription_rate_limited")
            : Strings.Format("session.transcription_error", FormatStatusCode(ex.StatusCode), ex.Message);

        ReportError(summary, BuildErrorDetail("transcription", ex.Message, ex.ResponseBody));
    }

    private static string FormatStatusCode(HttpStatusCode? statusCode) =>
        statusCode is null ? "-" : ((int)statusCode.Value).ToString();

    /// <summary>残り待機時間を10秒単位で切り上げる(警告表示のちらつき防止)。</summary>
    private static int RoundUpToTenSeconds(TimeSpan remaining) =>
        (int)(Math.Ceiling(remaining.TotalSeconds / 10) * 10);

    /// <summary>UIの詳細欄とログに出す複数行テキストを組み立てる。</summary>
    private static string BuildErrorDetail(string context, string message, string? responseBody)
    {
        var builder = new StringBuilder();
        builder.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] [").Append(context).Append(']');
        builder.AppendLine();
        builder.Append(message);

        if (!string.IsNullOrWhiteSpace(responseBody) && !message.Contains(responseBody, StringComparison.Ordinal))
        {
            builder.AppendLine();
            builder.Append(Strings.Get("session.detail_body")).Append(' ').Append(responseBody);
        }

        return builder.ToString();
    }

    public void Dispose()
    {
        _stopped = true;
        Stop();
        _capture.DataAvailable -= OnDataAvailable;
        _capture.CaptureFailed -= OnCaptureFailed;
        _chunker.ChunkReady -= OnChunkReady;
        _chunker.Dispose();
        _capture.Dispose();

        // _transcriptionGateはあえてDispose()しない。停止時にまだ認識中のチャンクが残っていると、
        // その完了時のRelease()がObjectDisposedExceptionになりasync void経由でプロセスごと落ちるため
        // (実機で確認済み)。GC任せで十分な軽量オブジェクトなので破棄しない方が安全。
    }
}
