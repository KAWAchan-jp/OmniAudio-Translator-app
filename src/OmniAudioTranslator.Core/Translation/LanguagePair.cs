namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// 元言語・宛先言語・ASRの検出言語から、翻訳を呼ぶ必要があるかを判定する。
/// 元言語が<c>auto</c>の場合は、ASRが返した検出言語と宛先言語を比較する。
/// </summary>
public static class LanguagePair
{
    public static bool IsSameLanguage(
        string sourceLanguage,
        string targetLanguage,
        string? detectedLanguage = null)
    {
        string target = targetLanguage?.Trim() ?? string.Empty;
        if (target.Length == 0 || string.Equals(target, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string source = sourceLanguage?.Trim() ?? string.Empty;
        if (source.Length > 0 && !string.Equals(source, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        }

        string? detected = string.IsNullOrWhiteSpace(detectedLanguage)
            ? null
            : detectedLanguage.Trim();
        return detected is not null
            && string.Equals(detected, target, StringComparison.OrdinalIgnoreCase);
    }
}
