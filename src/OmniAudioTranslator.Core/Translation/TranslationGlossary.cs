namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// 翻訳用の用語集。1行1項目の「原文=訳語」を想定し、LLMのsystemプロンプトへ渡す。
/// 空行・前後の空白を除去し、矢印記法（→）も「=」に正規化する。
/// </summary>
public static class TranslationGlossary
{
    public const int MaxLength = 2000;
    public const int MaxLineLength = 200;

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var lines = new List<string>();
        string[] rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (string rawLine in rawLines)
        {
            string line = rawLine.Trim().Replace("→", "=", StringComparison.Ordinal);
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.Length > MaxLineLength)
            {
                line = line[..MaxLineLength];
            }

            lines.Add(line);
        }

        string normalized = string.Join('\n', lines);
        if (normalized.Length <= MaxLength)
        {
            return normalized;
        }

        // 上限を超えたら行単位で切る（用語の途中で切らない）。
        string truncated = normalized[..MaxLength];
        int lastNewline = truncated.LastIndexOf('\n');
        return lastNewline > 0 ? truncated[..lastNewline] : truncated;
    }

    /// <summary>用語集が空なら空文字。LLM向けの指示文を返す。</summary>
    public static string BuildSystemInstruction(string? glossary)
    {
        string normalized = Normalize(glossary);
        return normalized.Length == 0
            ? string.Empty
            : "Use the following glossary for names and terms. Keep the specified translations exactly:\n" + normalized;
    }
}
