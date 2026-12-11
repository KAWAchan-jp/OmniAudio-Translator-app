namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// Groqのチャットモデル（翻訳用）のカタログ。Groqのモデル一覧は変わるため、採用時に見直す。
/// 2026-12-11時点の無料枠対象モデルを並べている。
/// </summary>
public static class GroqChatModelCatalog
{
    /// <summary>速度優先の既定モデル。</summary>
    public const string DefaultModel = "openai/gpt-oss-20b";

    public static readonly IReadOnlyList<GroqChatModelOption> Options =
    [
        new(DefaultModel, "groq_chat_model.gpt_oss_20b"),
        new("openai/gpt-oss-120b", "groq_chat_model.gpt_oss_120b"),
        new("qwen/qwen3.8-27b", "groq_chat_model.qwen_38_27b"),
    ];

    public static bool IsDefined(string? modelId) =>
        !string.IsNullOrWhiteSpace(modelId)
        && Options.Any(option => string.Equals(option.Id, modelId, StringComparison.Ordinal));

    /// <summary>未知のIDは既定モデルへフォールバックする。</summary>
    public static string Resolve(string? modelId) => IsDefined(modelId) ? modelId! : DefaultModel;
}

/// <summary>GroqのチャットモデルIDと、表示文言のStringsキー。</summary>
public readonly record struct GroqChatModelOption(string Id, string DisplayKey);
