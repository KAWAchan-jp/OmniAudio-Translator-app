using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OmniAudioTranslator.Core.Capture;
using OmniAudioTranslator.Core.Settings;

namespace OmniAudioTranslator.App.Views;

/// <summary>
/// 字幕オーバーレイ。設定で追従が有効な場合は選択ウィンドウの矩形内に閉じ込め、
/// 対象の移動・リサイズ・最小化へ追従する。真の子ウィンドウ化(SetParent)はレイヤード
/// ウィンドウ(AllowsTransparency=True)では描画できないため、矩形クランプで代替している。
/// </summary>
public partial class OverlayWindow : Window
{
    private const int FollowIntervalMilliseconds = 100;
    private const int InitialPlacementMargin = 16;
    // DPI変換の丸めで毎ティック動き続けないよう、この範囲のズレは無視する。
    private const int PositionTolerance = 2;

    private OverlaySettings _settings = OverlaySettings.CreateDefault();
    private string _sourceText = string.Empty;
    private string? _translatedText;
    private string _statusText = string.Empty;

    private readonly DispatcherTimer _followTimer;
    private IntPtr _ownHwnd;
    private IntPtr _followTargetHwnd;
    private bool _applyingBounds;
    private bool _hiddenByFollow;
    private bool _isDragging;

    public OverlayWindow()
    {
        InitializeComponent();

        _followTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(FollowIntervalMilliseconds),
        };
        _followTimer.Tick += FollowTimer_Tick;
        LocationChanged += OverlayWindow_LocationChanged;
        SizeChanged += OverlayWindow_SizeChanged;
    }

    /// <summary>追従対象のウィンドウを設定する。対象の下端中央へ寄せてから追従を開始する。</summary>
    public void SetFollowTarget(IntPtr targetHwnd)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetFollowTarget(targetHwnd));
            return;
        }

        if (targetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(targetHwnd))
        {
            ClearFollowTarget();
            return;
        }

        _followTargetHwnd = targetHwnd;
        EnsureOwnHandle();
        ApplyInitialPosition();
        _followTimer.Start();
        ApplyFollow();
    }

    /// <summary>追従を解除し、通常の自由配置へ戻す。</summary>
    public void ClearFollowTarget()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ClearFollowTarget);
            return;
        }

        _followTargetHwnd = IntPtr.Zero;
        _followTimer.Stop();
        RestoreFromFollow();
    }

    /// <summary>表示スタイル設定(フォントサイズ・色・不透明度・行の表示可否)を反映する。</summary>
    public void ApplySettings(OverlaySettings settings)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplySettings(settings));
            return;
        }

        _settings = settings;
        Render();
    }

    /// <summary>読み取りステータス行(処理中メッセージ)を更新する。</summary>
    public void SetStatus(string status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetStatus(status));
            return;
        }

        _statusText = status;
        Render();
    }

    /// <summary>
    /// <paramref name="sourceText"/>は認識結果(元言語)、<paramref name="translatedText"/>は翻訳結果。
    /// 翻訳結果がある場合は元言語を上段に小さく、翻訳結果を下段に大きく表示する。
    /// 翻訳結果が無い(未翻訳)場合は元言語のみを大きく表示する。
    /// </summary>
    public void SetText(string sourceText, string? translatedText = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetText(sourceText, translatedText));
            return;
        }

        _sourceText = sourceText;
        _translatedText = translatedText;
        Render();
    }

    private void Render()
    {
        BackgroundBorder.Background = new SolidColorBrush(
            Color.FromArgb((byte)Math.Clamp(_settings.BackgroundOpacity * 255, 0, 255), 0, 0, 0));

        StatusTextBlock.Text = _statusText;
        StatusTextBlock.FontSize = _settings.StatusFontSize;
        StatusTextBlock.Foreground = ParseColor(_settings.StatusColor);
        StatusTextBlock.Visibility = _settings.ShowStatus && !string.IsNullOrEmpty(_statusText)
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool hasTranslation = !string.IsNullOrEmpty(_translatedText) && _translatedText != _sourceText;

        SourceText.Text = _sourceText;
        SourceText.FontSize = _settings.SourceFontSize;
        SourceText.Foreground = ParseColor(_settings.SourceColor);
        SourceText.Visibility = _settings.ShowSourceText && hasTranslation
            ? Visibility.Visible
            : Visibility.Collapsed;

        // 翻訳が無い場合はオーバーレイが空にならないよう、表示トグルに関わらずメイン行に元言語を出す。
        TranscriptText.Text = hasTranslation ? _translatedText! : _sourceText;
        TranscriptText.FontSize = _settings.TranslatedFontSize;
        TranscriptText.Foreground = ParseColor(_settings.TranslatedColor);
        TranscriptText.Visibility = !hasTranslation || _settings.ShowTranslatedText
            ? Visibility.Visible
            : Visibility.Collapsed;

        // AllowsTransparency=Trueのウィンドウでは、Show()後に中身が増えてもSizeToContentの再測定が
        // 自動では走らない。そのため後から可視化した行(ステータス・元言語)が高さ0に潰れて見えなくなる
        // 不具合を実機で確認した。内容を変えるたびに明示的に測り直してウィンドウを伸縮させる。
        InvalidateMeasure();
        UpdateLayout();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnsureOwnHandle();
    }

    protected override void OnClosed(EventArgs e)
    {
        _followTimer.Stop();
        _followTimer.Tick -= FollowTimer_Tick;
        _followTargetHwnd = IntPtr.Zero;
        base.OnClosed(e);
    }

    private void EnsureOwnHandle()
    {
        if (_ownHwnd == IntPtr.Zero)
        {
            _ownHwnd = new WindowInteropHelper(this).Handle;
        }
    }

    private void ApplyInitialPosition()
    {
        if (!TryGetTargetRect(out TargetRect target) || !TryGetOwnRect(out TargetRect own))
        {
            return;
        }

        (int x, int y) = OverlayBoundsClamper.InitialPosition(own.Width, own.Height, target, InitialPlacementMargin);
        MoveTo(x, y);
    }

    private void FollowTimer_Tick(object? sender, EventArgs e) => ApplyFollow();

    private void OverlayWindow_LocationChanged(object? sender, EventArgs e)
    {
        // 自分のSetWindowPosやサイズ変更による位置更新で再入しない。
        // ドラッグ中はDragMoveの移動と競合するため補正せず、離した後にタイマーで寄せる。
        if (_applyingBounds || _isDragging || _followTargetHwnd == IntPtr.Zero)
        {
            return;
        }

        ApplyFollow();
    }

    private void OverlayWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_applyingBounds || _isDragging || _followTargetHwnd == IntPtr.Zero)
        {
            return;
        }

        ApplyFollow();
    }

    /// <summary>対象ウィンドウの状態を見て、非表示・復帰・位置クランプを行う。</summary>
    private void ApplyFollow()
    {
        if (_followTargetHwnd == IntPtr.Zero)
        {
            return;
        }

        if (!NativeMethods.IsWindow(_followTargetHwnd))
        {
            // 対象が閉じられたら追従を解除し、最後の位置のまま自由配置へ戻す。
            ClearFollowTarget();
            return;
        }

        if (NativeMethods.IsIconic(_followTargetHwnd))
        {
            HideForFollow();
            return;
        }

        RestoreFromFollow();

        if (!TryGetTargetRect(out TargetRect target) || !TryGetOwnRect(out TargetRect own))
        {
            return;
        }

        (int x, int y) = OverlayBoundsClamper.ClampToTarget(own.Width, own.Height, own.Left, own.Top, target);
        if (Math.Abs(x - own.Left) > PositionTolerance || Math.Abs(y - own.Top) > PositionTolerance)
        {
            MoveTo(x, y);
        }
    }

    private void HideForFollow()
    {
        if (_hiddenByFollow || !IsVisible)
        {
            return;
        }

        _hiddenByFollow = true;
        Hide();
    }

    private void RestoreFromFollow()
    {
        if (!_hiddenByFollow)
        {
            return;
        }

        _hiddenByFollow = false;

        // 再表示でアクティブを奪わない(対象アプリを操作中にフォーカスを飛ばさない)。
        bool previousShowActivated = ShowActivated;
        ShowActivated = false;
        try
        {
            Show();
        }
        finally
        {
            ShowActivated = previousShowActivated;
        }
    }

    private void MoveTo(int x, int y)
    {
        EnsureOwnHandle();
        if (_ownHwnd == IntPtr.Zero)
        {
            return;
        }

        _applyingBounds = true;
        try
        {
            NativeMethods.SetWindowPos(
                _ownHwnd,
                IntPtr.Zero,
                x,
                y,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
        finally
        {
            _applyingBounds = false;
        }
    }

    private bool TryGetTargetRect(out TargetRect rect) => TryGetWindowRect(_followTargetHwnd, out rect);

    private bool TryGetOwnRect(out TargetRect rect)
    {
        EnsureOwnHandle();
        return TryGetWindowRect(_ownHwnd, out rect);
    }

    private static bool TryGetWindowRect(IntPtr hwnd, out TargetRect rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT native))
        {
            return false;
        }

        rect = new TargetRect(native.Left, native.Top, native.Right, native.Bottom);
        return true;
    }

    private static SolidColorBrush ParseColor(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        // 追従中もドラッグ自体は許可し、離した後にタイマーで対象矩形内へ戻す。
        _isDragging = true;
        try
        {
            DragMove();
        }
        finally
        {
            _isDragging = false;
            ApplyFollow();
        }
    }

    private static class NativeMethods
    {
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);
    }
}
