using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OmniAudioTranslator.Core.Groq;

/// <summary>
/// Groqのレート制限ヘッダーのスナップショット。
/// Groqには専用のUsage APIがなく、各APIレスポンスの<c>x-ratelimit-*</c>ヘッダーが
/// 残量を知る唯一の手段。値は組織単位・モデル単位で、ドル残高や履歴は取得できない。
/// </summary>
public readonly record struct GroqRateLimitSnapshot(
    int? LimitRequests,
    int? RemainingRequests,
    TimeSpan? ResetRequests,
    int? LimitTokens,
    int? RemainingTokens,
    TimeSpan? ResetTokens)
{
    // Groqのresetヘッダーは "2m59.56s" のようなGo形式の期間文字列。
    private static readonly Regex DurationPattern = new(
        @"(?<value>\d+(?:\.\d+)?)(?<unit>ms|s|m|h)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>ヘッダーが1つも無ければ<c>null</c>。欠けている項目は<c>null</c>のまま保持する。</summary>
    public static GroqRateLimitSnapshot? FromHeaders(HttpResponseHeaders headers)
    {
        int? limitRequests = ReadInt(headers, "x-ratelimit-limit-requests");
        int? remainingRequests = ReadInt(headers, "x-ratelimit-remaining-requests");
        TimeSpan? resetRequests = ReadDuration(headers, "x-ratelimit-reset-requests");
        int? limitTokens = ReadInt(headers, "x-ratelimit-limit-tokens");
        int? remainingTokens = ReadInt(headers, "x-ratelimit-remaining-tokens");
        TimeSpan? resetTokens = ReadDuration(headers, "x-ratelimit-reset-tokens");

        if (limitRequests is null
            && remainingRequests is null
            && resetRequests is null
            && limitTokens is null
            && remainingTokens is null
            && resetTokens is null)
        {
            return null;
        }

        return new GroqRateLimitSnapshot(
            limitRequests,
            remainingRequests,
            resetRequests,
            limitTokens,
            remainingTokens,
            resetTokens);
    }

    private static int? ReadInt(HttpResponseHeaders headers, string name)
    {
        if (!headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return null;
        }

        string? raw = values.FirstOrDefault();
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
    }

    private static TimeSpan? ReadDuration(HttpResponseHeaders headers, string name)
    {
        if (!headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return null;
        }

        string? raw = values.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        MatchCollection matches = DurationPattern.Matches(raw);
        if (matches.Count == 0)
        {
            return null;
        }

        double totalMilliseconds = 0;
        foreach (Match match in matches)
        {
            double amount = double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
            totalMilliseconds += match.Groups["unit"].Value switch
            {
                "ms" => amount,
                "s" => amount * 1000,
                "m" => amount * 60_000,
                "h" => amount * 3_600_000,
                _ => 0,
            };
        }

        return TimeSpan.FromMilliseconds(totalMilliseconds);
    }
}

/// <summary>Groqのレート制限ヘッダーをUIへ通知できるプロバイダ。</summary>
public interface IGroqRateLimitSource
{
    GroqRateLimitSnapshot? LastRateLimit { get; }

    /// <summary>このプロバイダで消費した累計。チャットはトークン、Whisperは音声秒。</summary>
    GroqTokenUsage SessionUsage { get; }

    event Action<GroqRateLimitSnapshot>? RateLimitUpdated;

    event Action<GroqTokenUsage>? UsageUpdated;
}

/// <summary>
/// 1回のGroqレスポンスの実消費。チャット補完はトークン、Whisperは音声秒
/// （レスポンスにusageのトークンがあればそれも）を保持する。
/// </summary>
public readonly record struct GroqTokenUsage(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    double AudioSeconds)
{
    /// <summary>レスポンス本文の<c>usage</c>（とWhisperの<c>duration</c>）から消費量を読む。</summary>
    public static GroqTokenUsage FromJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        int promptTokens = 0;
        int completionTokens = 0;
        int totalTokens = 0;
        double audioSeconds = 0;

        if (root.TryGetProperty("usage", out JsonElement usage)
            && usage.ValueKind == JsonValueKind.Object)
        {
            promptTokens = ReadInt(usage, "prompt_tokens");
            completionTokens = ReadInt(usage, "completion_tokens");
            totalTokens = ReadInt(usage, "total_tokens");
            audioSeconds = ReadDouble(usage, "seconds");
        }

        if (audioSeconds <= 0)
        {
            audioSeconds = ReadDouble(root, "duration");
        }

        if (totalTokens <= 0 && (promptTokens > 0 || completionTokens > 0))
        {
            totalTokens = promptTokens + completionTokens;
        }

        return new GroqTokenUsage(promptTokens, completionTokens, totalTokens, audioSeconds);
    }

    public GroqTokenUsage Add(GroqTokenUsage other) => new(
        PromptTokens + other.PromptTokens,
        CompletionTokens + other.CompletionTokens,
        TotalTokens + other.TotalTokens,
        AudioSeconds + other.AudioSeconds);

    private static int ReadInt(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out JsonElement value)
        && value.TryGetInt32(out int result)
            ? result
            : 0;

    private static double ReadDouble(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out JsonElement value)
        && value.TryGetDouble(out double result)
            ? result
            : 0;
}
