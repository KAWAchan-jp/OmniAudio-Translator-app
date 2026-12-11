using System.Text;
using System.Text.Json;
using OmniAudioTranslator.Core.Localization;

namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// Gemini API (generateContent, REST)にプロンプトで翻訳を依頼する。
/// 翻訳は短い応答で十分なため、thinkingLevel を既定で LOW にして
/// レイテンシとコストを抑える(対応値: LOW/MEDIUM/HIGH/XHIGH。既定はHIGH)。
/// 既定モデルは無料枠が1日500リクエストの Gemini 3.5 Flash-Lite。
/// </summary>
public sealed class GeminiTranslationProvider : ITranslationProvider, IDisposable
{
    public const string DefaultModel = "gemini-3.5-flash-lite";
    public const string DefaultThinkingLevel = "LOW";

    /// <summary>
    /// 無料枠の10 RPM(毎分10リクエスト)を超えないための最小チャンク間隔。
    /// 8秒チャンクなら毎分7.5リクエストになり、再試行分の余裕を残せる。
    /// </summary>
    public const int RateLimitChunkMillis = 8000;

    /// <summary>早期チャンク確定が無料枠のレート制限を超えないようにする下限。<seealso cref="ITranslationProvider.MinimumChunkMillis"/>。</summary>
    public int MinimumChunkMillis => RateLimitChunkMillis;

    /// <summary>キャッシュはモデル・thinkingLevel・用語集が変わると別物として扱う。</summary>
    public string CacheKey => $"Gemini:{_model}:{_thinkingLevel}:{_glossary}";

    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _thinkingLevel;
    private readonly string _glossary;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public GeminiTranslationProvider(
        string apiKey,
        string model = DefaultModel,
        HttpClient? httpClient = null,
        string thinkingLevel = DefaultThinkingLevel,
        string? glossary = null)
    {
        _apiKey = apiKey;
        _model = model;
        _thinkingLevel = string.IsNullOrWhiteSpace(thinkingLevel) ? DefaultThinkingLevel : thinkingLevel;
        _glossary = TranslationGlossary.Normalize(glossary);
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken = default)
    {
        string endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:generateContent?key={Uri.EscapeDataString(_apiKey)}";
        string prompt = $"Translate the following text to {targetLanguage}. Output only the translated text, with no explanation, no quotes, and no additional commentary.\n\n{text}";
        string glossaryInstruction = TranslationGlossary.BuildSystemInstruction(_glossary);
        if (glossaryInstruction.Length > 0)
        {
            prompt = glossaryInstruction + "\n\n" + prompt;
        }

        var payload = new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = prompt } } },
            },
            generationConfig = new
            {
                thinkingConfig = new { thinkingLevel = _thinkingLevel },
            },
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

        using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new TranslationProviderException(
                Strings.Format("translation.gemini_error", (int)response.StatusCode, body),
                RateLimitClassifier.IsRateLimitError(response.StatusCode, body));
        }

        using var document = JsonDocument.Parse(body);
        string translated = document.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? string.Empty;

        return translated.Trim();
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
