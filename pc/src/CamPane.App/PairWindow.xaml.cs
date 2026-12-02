// 「端末を追加」(画面設計書 P3、仮): 受け付けを 120 秒開き(残り時間を輪で描く)、要求が来たら端末の名前と 6 桁を升で出して、許可/拒否を待つ。
// 「許可」は番号が出てから 1 秒の間は押せない。閉じたら受け付けを止める(処理中の要求は拒否になる)。 TabSpan v0.4.0 から写した。
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CamPane.Link;

namespace CamPane.App;

public partial class PairWindow : Window
{
    private readonly AppHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _autoClose = new() { Interval = TimeSpan.FromSeconds(2) }; // 追加した 2 秒後に閉じる(先に閉じたら止める)
    private IDisposable? _pairing;
    private DateTime _endsAt;
    private TaskCompletionSource<bool>? _decision;

    public PairWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Theme.UseDarkTitleBar(this);
        _timer.Tick += (_, _) => Tick();
        Open();
    }

    private void Open()
    {
        _pairing?.Dispose();
        _pairing = _host.OpenPairing(DecideAsync);
        _endsAt = DateTime.UtcNow + LinkServer.PairingWindowLength; // 残りの表示だけに使う(判定は LinkServer がする)
        ShowWaiting();
        _timer.Start();
    }

    private void ShowWaiting()
    {
        CodeBox.Visibility = DenyButton.Visibility = ApproveButton.Visibility = RetryButton.Visibility = Visibility.Collapsed;
        ShowResultMark(null);
        Tick();
    }

    private void Tick()
    {
        var left = _endsAt - DateTime.UtcNow;
        ShowTimeLeft(left);
        if (_decision is not null)
        {
            return;
        }

        if (left <= TimeSpan.Zero)
        {
            _timer.Stop();
            MessageText.Text = Strings.Get("Pair_TimedOut");
            ShowResultMark("", "WarningBrush", "WarningSoftBrush", "WarningLineBrush");
            RetryButton.Visibility = Visibility.Visible;
            return;
        }

        MessageText.Text = Strings.Format("Pair_Waiting", $"{(int)left.TotalMinutes}:{left.Seconds:00}");
    }

    /// <summary>確かめ用: 残り時間をずらす(0 なら時間切れの見た目)。受け付けそのものの期限は LinkServer が持つので変わらない。</summary>
    internal void ExpireIn(TimeSpan left)
    {
        _endsAt = DateTime.UtcNow + left;
        Tick();
    }

    /// <summary>残り時間の輪: 上から時計回りに、残りの割合だけ弧を描く。中に残りの秒。</summary>
    internal void ShowTimeLeft(TimeSpan left)
    {
        var total = LinkServer.PairingWindowLength.TotalSeconds;
        var fraction = Math.Clamp(left.TotalSeconds / total, 0, 1);
        TimerArc.Data = Arc(28, 28, 24, fraction);
        TimerText.Text = $"{(int)Math.Ceiling(Math.Max(0, left.TotalSeconds))}";
        TimerArc.SetResourceReference(Shape.StrokeProperty, fraction < 0.2 ? "WarningBrush" : "AccentBrush");
    }

    /// <summary>中心 (cx, cy)・半径 r の円の、上から時計回りに fraction(0〜1)の弧。</summary>
    internal static Geometry Arc(double cx, double cy, double r, double fraction)
    {
        if (fraction >= 0.9999)
        {
            return new EllipseGeometry(new Point(cx, cy), r, r);
        }

        var angle = fraction * 2 * Math.PI;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + (r * Math.Sin(angle)), cy - (r * Math.Cos(angle)));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>結果の記号(輪の代わりに出す)。glyph が null なら輪に戻す。</summary>
    private void ShowResultMark(string? glyph, string fg = "AccentBrush", string bg = "AccentSoftBrush", string line = "AccentLineBrush")
    {
        TimerRing.Visibility = glyph is null ? Visibility.Visible : Visibility.Collapsed;
        ResultMark.Visibility = glyph is null ? Visibility.Collapsed : Visibility.Visible;
        if (glyph is null)
        {
            return;
        }

        ResultIcon.Text = glyph;
        ResultIcon.SetResourceReference(TextBlock.ForegroundProperty, fg);
        ResultDisc.SetResourceReference(Shape.FillProperty, bg);
        ResultDisc.SetResourceReference(Shape.StrokeProperty, line);
    }

    /// <summary>LinkServer から呼ばれる(UI 以外のスレッド)。画面で許可・拒否を押すか、取り消されるまで待つ。</summary>
    private async Task<bool> DecideAsync(PairingPrompt prompt, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() => ShowRequest(prompt, decision));
        bool approved;
        using (ct.Register(() => decision.TrySetResult(false)))
        {
            approved = await decision.Task.ConfigureAwait(false);
        }

        await Dispatcher.InvokeAsync(() => ShowResult(prompt, approved && !ct.IsCancellationRequested));
        return approved;
    }

    internal void ShowRequest(PairingPrompt prompt, TaskCompletionSource<bool> decision)
    {
        _decision = decision;
        MessageText.Text = Strings.Format("Pair_Request", prompt.DeviceName);
        MessageText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        ShowCode(prompt.Code);
        CodeBox.Visibility = DenyButton.Visibility = ApproveButton.Visibility = Visibility.Visible;
        ApproveButton.IsEnabled = false;
        var unlock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // 番号を見ずに押すのを防ぐ
        unlock.Tick += (_, _) =>
        {
            unlock.Stop();
            ApproveButton.IsEnabled = true;
        };
        unlock.Start();
    }

    /// <summary>6 桁を 1 字ずつの升に(3 桁ずつ間を空ける)。読み上げには「407 193」の形で渡す。</summary>
    private void ShowCode(string code)
    {
        CodeCells.Children.Clear();
        for (var i = 0; i < code.Length; i++)
        {
            var cell = new Border
            {
                Width = 48,
                Height = 60,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(i == 3 ? 18 : i == 0 ? 0 : 6, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = code[i].ToString(),
                    FontSize = 32,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            cell.SetResourceReference(Border.BackgroundProperty, "BgBrush");
            cell.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
            ((TextBlock)cell.Child).SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
            ((TextBlock)cell.Child).SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            CodeCells.Children.Add(cell);
        }

        System.Windows.Automation.AutomationProperties.SetName(CodeCells, code.Length == 6 ? $"{code[..3]} {code[3..]}" : code);
    }

    internal void ShowResult(PairingPrompt prompt, bool approved)
    {
        _decision = null;
        CodeBox.Visibility = DenyButton.Visibility = ApproveButton.Visibility = RetryButton.Visibility = Visibility.Collapsed;
        _timer.Stop();
        MessageText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        if (approved)
        {
            MessageText.Text = Strings.Format("Pair_Added", prompt.DeviceName);
            ShowResultMark("");
            _autoClose.Tick += (_, _) =>
            {
                _autoClose.Stop();
                Close();
            };
            _autoClose.Start();
        }
        else
        {
            // まだ: LinkServer が断った理由(full / usb_only / busy)を画面へ渡す口ができたら、Pair_Full・Pair_UsbOnly・Pair_Busy の文を出す
            MessageText.Text = Strings.Get("Pair_Denied");
            ShowResultMark("", "TextMutedBrush", "SurfaceAltBrush", "LineBrush");
            RetryButton.Visibility = Visibility.Visible;
        }
    }

    private void OnApprove(object sender, RoutedEventArgs e) => _decision?.TrySetResult(true);

    private void OnDeny(object sender, RoutedEventArgs e) => _decision?.TrySetResult(false);

    private void OnRetry(object sender, RoutedEventArgs e)
    {
        MessageText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Open();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _autoClose.Stop();
        _decision?.TrySetResult(false);
        _pairing?.Dispose(); // 受け付けを止める
        base.OnClosed(e);
    }
}
