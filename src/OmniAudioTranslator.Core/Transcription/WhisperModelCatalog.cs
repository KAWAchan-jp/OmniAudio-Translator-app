using Whisper.net.Ggml;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// 内蔵Whisper.netで選択できるGGMLモデルの一覧。UIのモデル選択コンボはこれをもとに構築し、
/// 推奨GPUメモリを併記する。既定は<c>large-v3-turbo</c>(高速かつ高精度)で、GPUが弱い/CPUのみの
/// 環境向けに<c>small</c>等の軽量モデルも残す。
/// </summary>
public static class WhisperModelCatalog
{
    /// <summary>初回起動時に自動ダウンロードする既定モデル。</summary>
    public const string DefaultModelId = "large-v3-turbo";

    public static readonly IReadOnlyList<WhisperModelOption> Options =
    [
        new("large-v3-turbo", GgmlType.LargeV3Turbo, 6144),
        new("large-v3", GgmlType.LargeV3, 10240),
        new("medium", GgmlType.Medium, 5120),
        new("small", GgmlType.Small, 2048),
    ];

    /// <summary>
    /// モデルID(ファイル名の接尾辞と同じ)から定義を引く。未知・空の場合は既定モデルへフォールバックする。
    /// 保存済み設定が旧バージョンや破損で不正でも、起動・開始を止めないことを優先する。
    /// </summary>
    public static WhisperModelOption Resolve(string? modelId) =>
        Options.FirstOrDefault(o => string.Equals(o.Id, modelId, StringComparison.Ordinal))
        ?? Options[0];

    /// <summary>指定モデルIDが定義済みかどうか。</summary>
    public static bool IsDefined(string? modelId) =>
        Options.Any(o => string.Equals(o.Id, modelId, StringComparison.Ordinal));
}

/// <summary>内蔵Whisperの1モデル分の定義。</summary>
/// <param name="Id">ファイル名<c>ggml-{Id}.bin</c>の接尾辞、および設定へ保存するID。</param>
/// <param name="GgmlType">Whisper.netのダウンロード種別。</param>
/// <param name="RecommendedVramMegabytes">推奨GPUメモリ(概算、MB)。CPU実行でも動作するが、GPUが無いと遅い。</param>
public sealed record WhisperModelOption(string Id, GgmlType GgmlType, int RecommendedVramMegabytes);
