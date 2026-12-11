namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// Whisperの初期プロンプト(固有名詞・ゲーム用語など)を正規化する。
/// プロンプトは長いほど幻聴・暴走のリスクが上がるため、改行をカンマ区切りへ直し、
/// 連続する空白を詰め、上限文字数で切る。
/// </summary>
public static class WhisperPrompt
{
    /// <summary>プロンプトの上限文字数。用語リストとして十分で、モデルの文脈を圧迫しない長さ。</summary>
    public const int MaxLength = 400;

    /// <summary>
    /// 空・空白だけなら<c>null</c>。改行区切りはカンマ区切りにし、前後の空白と末尾カンマを落とす。
    /// 上限を超える場合は、可能なら最後のカンマの位置で切る(用語の途中で切らない)。
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] lines = text
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Select(line => line.Trim().TrimEnd(',').Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        if (lines.Length == 0)
        {
            return null;
        }

        string joined = string.Join(", ", lines);
        if (joined.Length <= MaxLength)
        {
            return joined;
        }

        int cut = joined.LastIndexOf(',', MaxLength - 1);
        string shortened = cut > 0 ? joined[..cut] : joined[..MaxLength];
        return shortened.TrimEnd();
    }
}
