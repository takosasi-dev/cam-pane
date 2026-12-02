// 映像の窓の動き: 受け手の絵(NV12)を受信のスレッドで BGRA に直して 2 枚の入れ物を入れ替え、UI のスレッドで最新の 1 枚だけを描く。最小化中は描かず、戻したら RequestKeyframe(§10)。
// 縁をつまむと縦横比を保つ(WM_SIZING)。閉じる・Esc・「映すのを止める」で Notice(stop)(D-5)。3 秒絵が来なければ「映像が届いていません」(FR-5)。撮る(FR-8)・診断(FR-11)。
// 見た目: 絵の四隅の括弧・送信中の灯・知らせのカード・撮ったときの光と知らせ・マウスを乗せた時だけ出る操作の帯(250 ms の Tick で出し入れ)。
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CamPane.Core;
using CamPane.Platform;

namespace CamPane.App;

public partial class VideoWindow : Window
{
    private const int WmSizing = 0x0214;
    private const double FinderInsetMax = 14, FinderMinSide = 100;
    private static readonly TimeSpan NoSignalAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FlashFor = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ControlsIdleFor = TimeSpan.FromSeconds(2.5);

    private readonly AppHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Lock _frameLock = new();
    private readonly ScaleTransform _overlayScale = new();
    private StreamReceiver? _receiver;
    private StreamConfigMsg _config;
    private WindowSettings _settings;
    private WriteableBitmap? _bitmap;
    private byte[] _back = [], _front = [];
    private int _frontWidth, _frontHeight;
    private PictureTiming _frontTiming;
    private bool _fresh;
    private int _renderPending;
    private volatile bool _drawing = true;
    private DateTime _lastFrameAt;
    private string? _sticky;
    private string? _flash;
    private DateTime _flashUntil;
    private bool _closingByHost;
    private DateTime _lastMoveAt = DateTime.MinValue;
    private Point _lastMovePoint = new(double.NaN, double.NaN);
    private bool _controlsShown;
    private bool _forceControls;

    /// <summary>撮った結果の知らせの種類(記号と色を変える)。</summary>
    internal enum ToastKind
    {
        Done,
        Warning,
        Failed,
    }

    public VideoWindow(AppHost host, StreamReceiver receiver, StreamConfigMsg config, string deviceName)
    {
        _host = host;
        _settings = host.Settings.Window;
        _config = config;
        InitializeComponent();
        Theme.UseDarkTitleBar(this);
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
            Theme.UseRoundCorners(this, _settings.Borderless);
        };
        StateChanged += OnStateChanged;
        foreach (var overlay in new FrameworkElement[] { LiveBadge, DiagBox, Notice, Toast, ControlBar })
        {
            overlay.LayoutTransform = _overlayScale;
        }

        _timer.Tick += (_, _) => Tick();
        Describe(TopmostButton, "Video_Topmost", "T");
        Describe(MirrorButton, "Video_Mirror", "M");
        Describe(RotateButton, "Video_Rotate", "R");
        Describe(BorderlessButton, "Video_Borderless", "B");
        Describe(SnapshotButton, "Video_Snapshot", "S");
        Describe(DiagButton, "Video_Diag", null);
        Describe(StopButton, "Video_Stop", "Esc");
        PlaceFromSettings();
        Attach(receiver, config, deviceName);
        _timer.Start();
    }

    /// <summary>記号だけのボタンに、読み上げの名前と、言葉とキーのツールチップを付ける。</summary>
    private static void Describe(ButtonBase button, string key, string? gesture)
    {
        var name = Strings.Get(key);
        AutomationProperties.SetName(button, name);
        button.ToolTip = gesture is null ? name : $"{name}   {gesture}";
    }

    /// <summary>今の受け手と StreamConfig(切り替えのたびに App が Attach し直す)。</summary>
    internal StreamConfigMsg Config => _config;

    /// <summary>回した後の縦横比(幅 / 高さ)。描いた絵があればその大きさ、無ければ StreamConfig から。</summary>
    internal double Aspect
    {
        get
        {
            var (w, h) = _bitmap is { } b ? (b.PixelWidth, b.PixelHeight) : (_config.Width, _config.Height);
            var (rw, rh) = ViewTransform.Rotated(w, h, Rotation);
            return (double)rw / rh;
        }
    }

    private int Rotation => ViewTransform.TotalRotation(_config.RotationDegrees, _settings.Rotation);

    /// <summary>絵を直して描いているか(最小化中は偽)。</summary>
    internal bool Drawing => _drawing;

    /// <summary>新しい StreamConfig(初回・カメラの切り替え・つなぎ直し)。前の受け手から絵を受けるのをやめ、新しい受け手から受ける。</summary>
    internal void Attach(StreamReceiver receiver, StreamConfigMsg config, string deviceName)
    {
        if (_receiver is { } old && !ReferenceEquals(old, receiver))
        {
            old.Sink = null;
        }

        _receiver = receiver;
        _config = config;
        _sticky = null;
        _lastFrameAt = DateTime.UtcNow;
        Title = Strings.Format("Video_Title", deviceName);
        receiver.Sink = OnPicture;
        ApplyLayout();
        FitToAspect();
        SyncToggles();
        Tick();
    }

    /// <summary>10 秒に 3 回の復号エラーで止めた(§10)。</summary>
    internal void ShowCannotDisplay()
    {
        _sticky = Strings.Get("Video_CannotShow");
        Tick();
    }

    /// <summary>切断の後も窓を残す(keepWindowOnDisconnect)。最後の絵を残し、3 秒後に「映像が届いていません」になる。</summary>
    internal void Detach()
    {
        if (_receiver is { } r)
        {
            r.Sink = null;
        }

        _receiver = null;
    }

    /// <summary>切断で閉じる(端末へは何も送らない)。</summary>
    internal void CloseByHost()
    {
        _closingByHost = true;
        Close();
    }

    // 受信のスレッド(受け手の lock の中)から呼ばれる。最小化中は直さない
    private void OnPicture(ReadOnlySpan<byte> nv12, FrameLayout layout, PictureTiming timing)
    {
        if (!_drawing)
        {
            return;
        }

        var length = layout.VisibleWidth * layout.VisibleHeight * 4;
        if (_back.Length != length)
        {
            _back = new byte[length];
        }

        Nv12.ToBgra(nv12, layout, _back);
        lock (_frameLock)
        {
            (_back, _front) = (_front, _back);
            (_frontWidth, _frontHeight, _frontTiming, _fresh) = (layout.VisibleWidth, layout.VisibleHeight, timing, true);
        }

        if (Interlocked.Exchange(ref _renderPending, 1) == 0)
        {
            Dispatcher.InvokeAsync(Render, DispatcherPriority.Render);
        }
    }

    /// <summary>UI のスレッド: 入れ物の最新の 1 枚を描く。</summary>
    internal void Render()
    {
        Volatile.Write(ref _renderPending, 0);
        PictureTiming timing;
        var resized = false;
        lock (_frameLock)
        {
            if (!_fresh)
            {
                return;
            }

            if (_bitmap is null || _bitmap.PixelWidth != _frontWidth || _bitmap.PixelHeight != _frontHeight)
            {
                _bitmap = new WriteableBitmap(_frontWidth, _frontHeight, 96, 96, PixelFormats.Bgr32, null);
                Picture.Source = _bitmap;
                resized = true;
            }

            _bitmap.WritePixels(new Int32Rect(0, 0, _frontWidth, _frontHeight), _front, _frontWidth * 4, 0);
            timing = _frontTiming;
            _fresh = false;
        }

        _receiver?.MarkShown(timing);
        var wasStale = DateTime.UtcNow - _lastFrameAt > NoSignalAfter;
        _lastFrameAt = DateTime.UtcNow;
        if (resized)
        {
            ApplyLayout();
            FitToAspect();
        }

        if (resized || wasStale)
        {
            Tick(); // 重ねる物は 250 ms ごとの Tick で足りる。毎フレームは描き直さない
        }
    }

    /// <summary>回転と反転を当て、縦横比を保って窓の中央に置く(AC-6 の変換をそのまま使う)。四隅の括弧も絵の矩形に合わせる。</summary>
    internal void ApplyLayout()
    {
        if (_bitmap is not { } b)
        {
            Finder.Visibility = Visibility.Collapsed;
            return;
        }

        var p = ViewTransform.Fit(b.PixelWidth, b.PixelHeight, Rotation, _settings.Mirror, Stage.ActualWidth, Stage.ActualHeight);
        var m = p.Transform;
        Picture.RenderTransform = new MatrixTransform(m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY);
        PlaceFinder(p.X, p.Y, p.Width, p.Height);
    }

    /// <summary>ファインダーの四隅: 絵の矩形の少し内側。小さい絵では出さない(括弧で絵を隠さない)。</summary>
    private void PlaceFinder(double x, double y, double w, double h)
    {
        var small = Math.Min(w, h) < FinderMinSide;
        Finder.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        if (small)
        {
            return;
        }

        var i = Math.Min(FinderInsetMax, Math.Min(w, h) * 0.05);
        Put(FinderTL, x + i, y + i);
        Put(FinderTR, x + w - i, y + i);
        Put(FinderBL, x + i, y + h - i);
        Put(FinderBR, x + w - i, y + h - i);

        static void Put(Path corner, double left, double top)
        {
            Canvas.SetLeft(corner, Math.Round(left));
            Canvas.SetTop(corner, Math.Round(top));
        }
    }

    /// <summary>中身の幅はそのままに、高さを映像の縦横比に合わせる(最大化中は黒帯でよい)。</summary>
    private void FitToAspect()
    {
        if (WindowState != WindowState.Normal || Root.ActualWidth <= 0 || Root.ActualHeight <= 0)
        {
            return;
        }

        var target = Math.Max(MinHeight, Root.ActualWidth / Aspect);
        Height = Math.Max(MinHeight, ActualHeight - Root.ActualHeight + target);
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 小さい窓では重ねる物も縮める(映像を隠しすぎない)。帯は Viewbox がさらに縮める
        var s = Math.Clamp(Math.Min(e.NewSize.Width / 560, e.NewSize.Height / 315), 0.6, 1);
        _overlayScale.ScaleX = _overlayScale.ScaleY = s;
        ApplyLayout();
    }

    /// <summary>今の状態から重ねる物を決める: 知らせのカード・送信中の灯・撮った結果の知らせ・診断・操作の帯。</summary>
    private void Tick()
    {
        var now = DateTime.UtcNow;
        var stale = now - _lastFrameAt > NoSignalAfter;
        var notice = _sticky ?? (stale ? Strings.Get("Video_NoSignal") : null);
        ShowNotice(notice, isError: _sticky is not null);

        var live = notice is null && _receiver is not null && _bitmap is not null && _drawing;
        LiveBadge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        Theme.Breathe(LiveDot, live);

        var toast = now < _flashUntil ? _flash : null;
        ToastText.Text = toast ?? "";
        Toast.Visibility = toast is null ? Visibility.Collapsed : Visibility.Visible;

        DiagBox.Visibility = DiagItem.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        if (DiagItem.IsChecked)
        {
            ShowDiagnostics(_host.LastSecond, _bitmap?.PixelWidth ?? _config.Width, _bitmap?.PixelHeight ?? _config.Height);
        }

        UpdateControls(now);
    }

    /// <summary>真ん中のカード: 届いていない = 映像の記号と点線の輪(待っている)、表示できない = 注意の記号と実線の輪。残った絵は沈める。</summary>
    private void ShowNotice(string? text, bool isError)
    {
        NoticeText.Text = text ?? "";
        Notice.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        Scrim.Visibility = text is not null && _bitmap is not null ? Visibility.Visible : Visibility.Collapsed;
        if (text is null)
        {
            return;
        }

        var brush = isError ? "WarningBrush" : "TextMutedBrush";
        NoticeIcon.Text = isError ? "" : "";
        NoticeIcon.SetResourceReference(TextBlock.ForegroundProperty, brush);
        NoticeRing.SetResourceReference(Shape.StrokeProperty, brush);
        NoticeRing.StrokeDashArray = isError ? null : new DoubleCollection([2, 2.2]);
    }

    /// <summary>診断の 1 行(FR-11): 実際のフレームレート(1 秒に出した数)、映像の大きさ、送信から表示まで(p50)。読み上げの名前にも使う。</summary>
    internal static string DiagnosticsLine(ReceiverSecond? s, int width, int height) =>
        Strings.Format("Video_DiagLine", s?.Shown.ToString(Strings.Culture) ?? "—", width, height, Latency(s));

    private static string Latency(ReceiverSecond? s) =>
        s is { ShownLatency.Count: > 0 } l ? (l.ShownLatency.P50Us / 1000.0).ToString("0.0", Strings.Culture) : "—";

    /// <summary>診断の重ね表示を 3 行(名前と、右寄せの等幅の数字)で出す。</summary>
    internal void ShowDiagnostics(ReceiverSecond? s, int width, int height)
    {
        DiagFps.Text = $"{s?.Shown.ToString(Strings.Culture) ?? "—"} fps";
        DiagSize.Text = $"{width}x{height}";
        DiagLatency.Text = $"{Latency(s)} ms";
        AutomationProperties.SetName(DiagBox, DiagnosticsLine(s, width, height));
    }

    /// <summary>撮った結果の小さな知らせを 2 秒出す。</summary>
    internal void ShowToast(string key, ToastKind kind)
    {
        _flash = Strings.Get(key);
        _flashUntil = DateTime.UtcNow + FlashFor;
        ToastIcon.Text = kind switch
        {
            ToastKind.Done => "",
            ToastKind.Warning => "",
            _ => "",
        };
        ToastIcon.SetResourceReference(TextBlock.ForegroundProperty, kind switch
        {
            ToastKind.Done => "AccentBrush",
            ToastKind.Warning => "WarningBrush",
            _ => "DangerBrush",
        });
        Tick();
    }

    /// <summary>操作の帯: マウスが動いてから 2.5 秒・帯の上・帯にキーボードの選択がある間だけ出す。</summary>
    private void UpdateControls(DateTime now)
    {
        // 帯のボタンをマウスで押すとフォーカスが帯に残るので、キーボードで入った時(最後の入力がキー)だけ数える
        var keyboardInBar = ControlBar.IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        var want = _forceControls || ControlBar.IsMouseOver || keyboardInBar || Menu.IsOpen
            || (Root.IsMouseOver && now - _lastMoveAt < ControlsIdleFor);
        if (want == _controlsShown)
        {
            return;
        }

        _controlsShown = want;
        Controls.IsHitTestVisible = want;
        LiveLabel.Visibility = want ? Visibility.Visible : Visibility.Collapsed;
        Theme.Fade(Controls, want ? 1 : 0, want ? 140 : 220);
    }

    /// <summary>確かめ用: 帯を出したままにする(マウスを乗せた時の見た目)。</summary>
    internal void ForceControls(bool on)
    {
        _forceControls = on;
        Tick();
    }

    /// <summary>確かめ用: 撮った結果の知らせを消す。</summary>
    internal void ClearToast()
    {
        _flashUntil = DateTime.MinValue;
        Tick();
    }

    /// <summary>確かめ用: 最後の絵を古くする(3 秒を待たずに「映像が届いていません」の見た目にする)。</summary>
    internal void AgeLastFrame(TimeSpan by)
    {
        _lastFrameAt -= by;
        Tick();
    }

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        // WPF はレイアウトが変わるとカーソルが動かなくても MouseMove を出す。位置が変わった時だけ「動いた」と数える
        var at = e.GetPosition(Root);
        if (at == _lastMovePoint)
        {
            return;
        }

        _lastMovePoint = at;
        _lastMoveAt = DateTime.UtcNow;
        UpdateControls(_lastMoveAt);
    }

    private void OnRootMouseLeave(object sender, MouseEventArgs e) => UpdateControls(DateTime.UtcNow);

    /// <summary>帯の入/切の印を今の設定に合わせる(メニューの印は開く時に OnMenuOpened で合わせる)。</summary>
    private void SyncToggles()
    {
        TopmostButton.IsChecked = Topmost;
        MirrorButton.IsChecked = _settings.Mirror;
        BorderlessButton.IsChecked = _settings.Borderless;
        DiagButton.IsChecked = DiagItem.IsChecked;
    }

    private void Save(WindowSettings next)
    {
        _settings = next;
        _host.SaveWindow(next);
    }

    internal void ToggleTopmost()
    {
        Topmost = !Topmost;
        Save(_settings with { Topmost = Topmost });
        SyncToggles();
    }

    internal void ToggleMirror()
    {
        Save(_settings with { Mirror = !_settings.Mirror });
        ApplyLayout();
        SyncToggles();
    }

    internal void Rotate()
    {
        Save(_settings with { Rotation = (_settings.Rotation + 90) % 360 });
        ApplyLayout();
        FitToAspect();
    }

    internal void ToggleBorderless()
    {
        Save(_settings with { Borderless = !_settings.Borderless });
        WindowStyle = _settings.Borderless ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        Theme.UseRoundCorners(this, _settings.Borderless);
        SyncToggles();
    }

    internal void ToggleDiagnostics()
    {
        DiagItem.IsChecked = !DiagItem.IsChecked;
        SyncToggles();
        Tick();
    }

    /// <summary>
    /// 撮る(FR-8): 今の 1 枚に回転と反転を当てて PNG にする。映像が届いていない(絵が無い・3 秒来ていない・表示できない・切断の後)なら
    /// 何も保存せず「映像がありません」(§10)。書けなければ「保存できませんでした」。撮れたら白く一瞬光らせ「保存しました」。
    /// </summary>
    internal string? TakeSnapshot()
    {
        byte[] bgra;
        int w, h;
        lock (_frameLock)
        {
            if (_bitmap is null || _frontWidth == 0 || _front.Length < _frontWidth * _frontHeight * 4
                || DateTime.UtcNow - _lastFrameAt > NoSignalAfter || _sticky is not null || _receiver is null)
            {
                ShowToast("Video_NoPicture", ToastKind.Warning);
                return null;
            }

            (bgra, w, h) = ViewTransform.Apply(_front, _frontWidth, _frontHeight, Rotation, _settings.Mirror);
        }

        try
        {
            var path = Snapshot.Save(bgra, w, h, Snapshot.DirectoryFor(_host.Settings.SnapshotDir), DateTime.Now);
            _host.Log.Write($"撮った: {System.IO.Path.GetFileName(path)}");
            Theme.Blink(FlashRect);
            ShowToast("Video_Saved", ToastKind.Done);
            return path;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Runtime.InteropServices.ExternalException)
        {
            _host.Log.Write($"保存できなかった: {ex.GetType().Name}: {ex.Message}");
            ShowToast("Video_SaveFailed", ToastKind.Failed);
            return null;
        }
    }

    private void PlaceFromSettings()
    {
        Topmost = _settings.Topmost;
        WindowStyle = _settings.Borderless ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        Width = _settings.Width;
        Height = _settings.Height;
        (Left, Top) = WindowPlacement.Fix(_settings.X, _settings.Y, _settings.Width, _settings.Height,
            (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight),
            (SystemParameters.WorkArea.X, SystemParameters.WorkArea.Y, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height));
    }

    private void OnStateChanged(object? sender, EventArgs e) => ApplyWindowState(WindowState);

    /// <summary>最小化中は描かず、元に戻したら RequestKeyframe(§10)。</summary>
    internal void ApplyWindowState(WindowState state)
    {
        var wasHidden = !_drawing;
        _drawing = state != WindowState.Minimized;
        if (wasHidden && _drawing)
        {
            _lastFrameAt = DateTime.UtcNow;
            _ = _host.RequestKeyframeAsync(); // §10: 元に戻したら RequestKeyframe
        }

        Tick(); // 最小化中は灯の明滅も止める
    }

    // 縁をつまんでいる間、中身の縦横比を保つ(D-6・FR-6)
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSizing && GetWindowRect(hwnd, out var window) && GetClientRect(hwnd, out var client))
        {
            var r = Marshal.PtrToStructure<Rect>(lParam);
            var frameW = (window.Right - window.Left) - (client.Right - client.Left);
            var frameH = (window.Bottom - window.Top) - (client.Bottom - client.Top);
            var (l, t, right, b) = ViewTransform.Sizing((int)wParam, r.Left, r.Top, r.Right, r.Bottom, frameW, frameH, Aspect);
            Marshal.StructureToPtr(new Rect(l, t, right, b), lParam, false);
            handled = true;
            return 1;
        }

        return IntPtr.Zero;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        e.Handled = true;
        switch (e.Key)
        {
            case Key.T: ToggleTopmost(); break;
            case Key.M: ToggleMirror(); break;
            case Key.R: Rotate(); break;
            case Key.B: ToggleBorderless(); break;
            case Key.S: TakeSnapshot(); break;
            case Key.Escape: Close(); break;
            default: e.Handled = false; break;
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.Borderless && e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove(); // 枠が無いときは中身をつまんで動かす
        }
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        TopmostItem.IsChecked = Topmost;
        MirrorItem.IsChecked = _settings.Mirror;
        BorderlessItem.IsChecked = _settings.Borderless;
    }

    private void OnTopmost(object sender, RoutedEventArgs e) => ToggleTopmost();

    private void OnMirror(object sender, RoutedEventArgs e) => ToggleMirror();

    private void OnRotate(object sender, RoutedEventArgs e) => Rotate();

    private void OnBorderless(object sender, RoutedEventArgs e) => ToggleBorderless();

    private void OnSnapshot(object sender, RoutedEventArgs e) => TakeSnapshot();

    // メニューの行は押した時点で IsChecked が変わっている。帯のボタンは自分で切り替える
    private void OnDiag(object sender, RoutedEventArgs e)
    {
        SyncToggles();
        Tick();
    }

    private void OnDiagButton(object sender, RoutedEventArgs e) => ToggleDiagnostics();

    private void OnStop(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal && ActualWidth > 0)
        {
            Save(_settings with { X = Left, Y = Top, Width = ActualWidth, Height = ActualHeight });
        }

        if (!_closingByHost)
        {
            _ = _host.StopShowingAsync(); // D-5: 窓を閉じたら端末もカメラを止める
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        Theme.Breathe(LiveDot, false);
        Detach();
        base.OnClosed(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
}
