namespace OmniAudioTranslator.Core.Capture;

/// <summary>
/// 字幕オーバーレイを選択ウィンドウの矩形内へ収めるための位置計算。
/// Win32のGetWindowRect/SetWindowPosと同じ物理ピクセル座標で扱う。
/// </summary>
public static class OverlayBoundsClamper
{
    /// <summary>対象ウィンドウの矩形からはみ出さないよう、オーバーレイ左上座標をクランプする。</summary>
    public static (int X, int Y) ClampToTarget(int overlayWidth, int overlayHeight, int x, int y, TargetRect target) =>
        (ClampAxis(x, target.Left, target.Right, overlayWidth), ClampAxis(y, target.Top, target.Bottom, overlayHeight));

    /// <summary>
    /// 対象ウィンドウの下端中央から少し上に置く初期位置(対象の外にはみ出さない)。
    /// ゲーム内の字幕やUIに重なりにくいよう、対象の高さの10%だけ上へ上げる。
    /// </summary>
    public static (int X, int Y) InitialPosition(int overlayWidth, int overlayHeight, TargetRect target, int margin = 16)
    {
        int x = target.Left + (target.Width - overlayWidth) / 2;
        int raise = Math.Max(0, target.Height / 10);
        int y = target.Bottom - overlayHeight - margin - raise;
        return ClampToTarget(overlayWidth, overlayHeight, x, y, target);
    }

    /// <summary>対象がオーバーレイより狭い場合は開始位置へ寄せる(終端側の上限が開始を下回らないようにする)。</summary>
    private static int ClampAxis(int value, int start, int end, int length)
    {
        int max = Math.Max(start, end - length);
        return Math.Clamp(value, start, max);
    }
}

/// <summary>Win32のRECTと同じ左上・右下の物理ピクセル矩形。</summary>
public readonly record struct TargetRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}
