using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OmniAudioTranslator.Core.Groq;
using OmniAudioTranslator.Core.Localization;

namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// OpenAI互換のチャット補完API(<c>/chat/completions</c>)を翻訳に使うプロバイダ。
/// Groqを既定のプリセットとして、既存のGroq APIキーをそのまま再利用できる。
/// 専用の翻訳APIではなく、LLMに「訳文だけを出せ」と指示する方式なので、
/// 品質はモデルとプロンプトに依存する。
/// </summary>
public sealed class OpenAiCompatibleTranslationProvider : ITranslationProvider, IGroqRateLimitSource, IDisposable
{
    /// <summary>GroqのOpenAI互換APIのベースURL。</summary>
    public const string GroqBaseUrl = "https://api.groq.com/openai/v1";

    /// <summary>Groqの無料枠(30 RPM)を超えないための最小チャンク間隔(2秒=毎分30リクエスト)。</summary>
    public const int GroqMinimumChunkMillis = 2000;

    private const int MaxErrorBodyLength = 2000;
    private const int MaxOutputTokens = 300;

    private static readonly IReadOnlyDictionary<string, string> LanguageNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ja"] = "Japanese",
            ["en"] = "English",
            ["zh"] = "Chinese",
            ["ko"] = "Korean",
            ["es"] = "Spanish",
            ["fr"] = "French",
            ["de"] = "German",
            ["ru"] = "Russian",
            ["pt"] = "Portuguese",
            ["it"] = "Italian",
        };

    private readonly string _baseUrl;
    private readonly string _model;
    private readonly string _apiKey;
    private readonly string _glossary;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public OpenAiCompatibleTranslationProvider(
        string baseUrl,
        string model,
        string apiKey,
        HttpClient? httpClient = null,
        string? glossary = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        _baseUrl = baseUrl.TrimEnd('/');
        _model = model;
        _apiKey = apiKey;
        _glossary = TranslationGlossary.Normalize(glossary);
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
    }

    public int MinimumChunkMillis => GroqMinimumChunkMillis;

    public GroqRateLimitSnapshot? LastRateLimit { get; private set; }

    public GroqTokenUsage SessionUsage { get; private set; }

    public event Action<GroqRateLimitSnapshot>? RateLimitUpdated;

    public event Action<GroqTokenUsage>? UsageUpdated;

    /// <summary>接続先とモデルが変わると別の訳として扱う。用語集もキャッシュキーに含める。</summary>
    public string CacheKey => $"OpenAICompatible:{_baseUrl}:{_model}:{_glossary}";

    public async Task<string> TranslateAsync(string text, string targetLanguage, CancellationToken cancellationToken = default)
    {
        string language = LanguageNames.TryGetValue(targetLanguage, out string? name)
            ? name
            : targetLanguage;

        string systemPrompt =
            "You are a professional subtitle translator. " +
            $"Translate the user's text into {language}. " +
            "Output only the translation, with no explanations, quotes, or notes. " +
            "Preserve names, numbers, and tone.";

        string glossaryInstruction = TranslationGlossary.BuildSystemInstruction(_glossary);
        if (glossaryInstruction.Length > 0)
        {
            systemPrompt += "\n\n" + glossaryInstruction;
        }

        var payload = new
        {
            model = _model,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = text },
            },
            temperature = 0.2,
            max_tokens = MaxOutputTokens,
            stream = false,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            // 429でもヘッダーは付くため、ステータス判定より先に残量を拾う。
            GroqRateLimitSnapshot? rateLimit = GroqRateLimitSnapshot.FromHeaders(response.Headers);
            if (rateLimit is not null)
            {
                LastRateLimit = rateLimit;
                RateLimitUpdated?.Invoke(rateLimit.Value);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new TranslationProviderException(
                    Strings.Format("translation.groq_error", (int)response.StatusCode, Truncate(body)),
                    RateLimitClassifier.IsRateLimitError(response.StatusCode, body));
            }

            using JsonDocument document = JsonDocument.Parse(body);
            string translated = document.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;

            GroqTokenUsage usage = GroqTokenUsage.FromJson(document.RootElement);
            if (usage.TotalTokens > 0 || usage.AudioSeconds > 0)
            {
                SessionUsage = SessionUsage.Add(usage);
                UsageUpdated?.Invoke(SessionUsage);
            }

            return translated.Trim();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 停止処理によるキャンセルはそのまま伝える。
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new TranslationProviderException(
                Strings.Format("translation.groq_network_error", ex.Message),
                isRateLimited: false);
        }
        catch (OperationCanceledException ex)
        {
            // キャンセル指定のないOperationCanceledExceptionはHttpClientのタイムアウト。
            throw new TranslationProviderException(
                Strings.Format("translation.groq_network_error", ex.Message),
                isRateLimited: false);
        }
        catch (Exception ex) when (ex is JsonException
            or KeyNotFoundException
            or InvalidOperationException
            or IndexOutOfRangeException
            or ArgumentOutOfRangeException)
        {
            throw new TranslationProviderException(
                Strings.Format("translation.groq_invalid_response", ex.Message),
                isRateLimited: false);
        }
    }

    private static string Truncate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= MaxErrorBodyLength ? value : value[..MaxErrorBodyLength] + "…";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
