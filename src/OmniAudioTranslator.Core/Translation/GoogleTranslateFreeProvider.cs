using System.Text;
using System.Text.Json;
using OmniAudioTranslator.Core.Localization;

namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// Google翻訳の無料・非公式エンドポイント(translate_a/single)による翻訳。
/// APIキー・課金設定は不要。前身のStream-Speech-Layer(background.js)が使っていたのと同じ方式の移植。
/// 非公式・無保証のエンドポイントであり、大量アクセスやGoogle側の仕様変更で動作しなくなる可能性がある点に注意。
///
/// 429(および「自動アクセス」判定のブロックページ)はIP単位で発生しやすい。素の.NETクライアント
/// (既定のUser-Agent無し)は自動アクセス判定に引っかかりやすいため、ブラウザ相当のヘッダを付ける。
/// それでもブロックされた場合は別ホスト(clients5)へ切り替える。ホストごとに判定・制限が独立している
/// 可能性があり、片方が通れば字幕を止めずに済む。一度切り替えたらセッション中はそのホストを使い続ける。
/// </summary>
public sealed class GoogleTranslateFreeProvider : ITranslationProvider, IDisposable
{
    private const string PrimaryEndpoint = "https://translate.googleapis.com/translate_a/single";
    private const string FallbackEndpoint = "https://clients5.google.com/translate_a/t";

    // 素のHttpClient(既定UA無し)はGoogle側で自動アクセス判定に引っかかりやすいため、一般的なブラウザの値を送る。
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    // ブロックページはHTML全体が返る。エラー詳細欄・ログを埋め尽くさないよう短く切る。
    private const int MaxErrorBodyLength = 300;

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    /// <summary>
    /// 非公式エンドポイントの自動アクセス判定を刺激しないための下限。実測では6秒チャンク
    /// (毎分10リクエスト相当)の運用は問題なく、連打(200ms間隔)でも429→IPブロックが発生したため、
    /// 現行運用と同率の6秒を早期チャンク確定の頻度上限にする。
    /// <seealso cref="ITranslationProvider.MinimumChunkMillis"/>
    /// </summary>
    public int MinimumChunkMillis => 6000;

    // プライマリがレート制限・ブロックを受けたら、以降はこのインスタンスではプライマリを試さない。
    // ブロックは数十分単位で続くうえ、毎チャンクで叩き直すとブロックを延長するだけだから。
    // セッションを停止→開始すると新しいインスタンスになり、プライマリを再試行する。
    private bool _preferFallback;

    public GoogleTranslateFreeProvider(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken = default)
    {
        if (!_preferFallback)
        {
            try
            {
                return await RequestAsync(PrimaryEndpoint, "client=gtx&sl=auto&dt=t", text, targetLanguage, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TranslationProviderException ex) when (ex.IsRateLimited)
            {
                // 429・ブロックはホスト単位で判定される可能性があるため、別ホストで1回だけ再試行する。
                _preferFallback = true;
            }
        }

        return await RequestAsync(FallbackEndpoint, "client=dict-chrome-ex&sl=auto", text, targetLanguage, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<string> RequestAsync(
        string endpoint,
        string clientParameters,
        string text,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        string url = $"{endpoint}?{clientParameters}&tl={Uri.EscapeDataString(targetLanguage)}&q={Uri.EscapeDataString(text)}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        request.Headers.TryAddWithoutValidation("Accept-Language", "ja,en-US;q=0.9,en;q=0.8");
        request.Headers.TryAddWithoutValidation("Referer", "https://translate.google.com/");

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // ブロックページはリダイレクト後に200で返ることもあるため、ステータスだけでなく本文も見る。
        bool blocked = IsBlockPage(body);
        if (!response.IsSuccessStatusCode || blocked)
        {
            throw new TranslationProviderException(
                Strings.Format("translation.google_free_error", (int)response.StatusCode, Truncate(body)),
                blocked || RateLimitClassifier.IsRateLimitError(response.StatusCode, body));
        }

        try
        {
            return ParseTranslatedText(body);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IndexOutOfRangeException)
        {
            // 想定外の本文(仕様変更・部分的なブロック等)で字幕全体を止めないよう、翻訳エラーとして扱う。
            throw new TranslationProviderException(
                Strings.Format("translation.google_free_error", (int)response.StatusCode, Truncate(body)),
                isRateLimited: false);
        }
    }

    /// <summary>
    /// 正常応答はJSON配列。ブロック時は「Sorry...」のHTMLページが返り、リダイレクト後はステータス200になることもある。
    /// その場合はJSONパースに失敗する。本文がJSONでないうえGoogleのブロックページ特有の文言を含む場合だけ
    /// ブロックと判定する(HTMLであることだけでは判定しない。想定外のエラーページを一律ブロック扱いにしないため)。
    /// </summary>
    private static bool IsBlockPage(string body)
    {
        if (body.TrimStart().StartsWith('['))
        {
            return false;
        }

        return body.Contains("sorry/index", StringComparison.OrdinalIgnoreCase)
            || body.Contains("automated queries", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 2種類のエンドポイントの応答を同じ形で読む。
    /// translate_a/singleは [[[訳文, 原文, ...], [訳文, 原文, ...], ...], ...] と複数セグメントに分かれる。
    /// translate_a/tは [[訳文, "en"]] の形で1段落だけ返る。
    /// </summary>
    private static string ParseTranslatedText(string body)
    {
        using var document = JsonDocument.Parse(body);
        JsonElement first = document.RootElement[0];

        if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
        {
            return first[0].GetString() ?? string.Empty;
        }

        var builder = new StringBuilder();
        foreach (JsonElement segment in first.EnumerateArray())
        {
            if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0 && segment[0].ValueKind == JsonValueKind.String)
            {
                builder.Append(segment[0].GetString());
            }
        }

        return builder.ToString();
    }

    private static string Truncate(string body) =>
        body.Length <= MaxErrorBodyLength ? body : body[..MaxErrorBodyLength] + "...";

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
