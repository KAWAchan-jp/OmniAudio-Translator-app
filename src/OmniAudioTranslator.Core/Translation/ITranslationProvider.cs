namespace OmniAudioTranslator.Core.Translation;

/// <summary>翻訳プロバイダの抽象。認識済みテキストを受け取り、指定言語への翻訳結果を返す。</summary>
public interface ITranslationProvider
{
    /// <summary>
    /// レート制限の有無に関わらず、過度な連投を避けるための翻訳リクエスト最小間隔の既定値(ミリ秒)。
    /// 発話終了検知による早期チャンク確定(<see cref="Capture.AudioChunker"/>)の頻度上限として使う。
    /// </summary>
    public const int DefaultMinimumChunkMillis = 2000;

    Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken = default);

    /// <summary>
    /// レート制限を避けるため翻訳リクエストを送れる最小間隔(ミリ秒)。
    /// 発話終了検知による早期チャンク確定は、この間隔を下回る頻度では確定しない。
    /// Google翻訳(無料)の非公式エンドポイントやGemini無料枠のように、レート制限が厳しい
    /// プロバイダほど大きい値を返す。
    /// </summary>
    int MinimumChunkMillis => DefaultMinimumChunkMillis;

    /// <summary>
    /// 翻訳キャッシュの同一性判定に使う識別子。同じ型でもモデルやエンドポイントが変わる実装は
    /// 上書きして区別する(例: Gemini のモデル名)。既定は型名。
    /// </summary>
    string CacheKey => GetType().Name;
}
