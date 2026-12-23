// メインの窓の動き: 部品の状態が変わった時(1 秒ごとの Sample を含む)に描き直す。設定の欄は変えた時点で保存する(ポートは範囲の外なら保存しない)。
// × と Esc はトレイにしまう(AllowClose が真のときだけ本当に閉じる)。Ctrl+1・Ctrl+2 でタブ。
// 描き分けは ShowState(灯)・ShowSession(端末と経路・映像の札)・ShowDevices(一覧か、空の線画)。形は TabSpan v0.4.0 の MainWindow・SettingsView にならった。
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;

namespace CamPane.App;

public partial class MainWindow : Window
{
    private static readonly string[] Languages = ["auto", "ja", "en"];

    private readonly AppHost _host;
    private bool _loading;

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Theme.UseDarkTitleBar(this);
        LanguageBox.ItemsSource = new[] { Strings.Get("Set_LanguageAuto"), "日本語", "English" };
        _host.Changed += OnHostChanged;
        LoadSettings();
        Refresh();
    }

    /// <summary>真なら × で本当に閉じる(トレイの「終了」のとき)。偽ならトレイにしまう。</summary>
    public bool AllowClose { get; set; }

    /// <summary>端末の一覧の 1 行。Active = いまつないでいる端末。</summary>
    internal sealed record DeviceRow(string DeviceId, string Name, string Detail, bool Active);

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    public void SelectTab(int index) => Tabs.SelectedIndex = index;

    private void OnHostChanged() => Dispatcher.BeginInvoke(Refresh);

    /// <summary>状態の文と印(トレイと同じ分け方)。</summary>
    internal void ShowState(HostState state)
    {
        StateText.Text = Strings.Get("State_" + state);
        var brush = state switch
        {
            HostState.Waiting => "StateWaitingBrush",
            HostState.Showing => "StateStreamingBrush",
            HostState.Problem => "StateProblemBrush",
            _ => "StateConnectedBrush",
        };
        StateRing.SetResourceReference(Shape.StrokeProperty, brush);
        StateCore.SetResourceReference(Shape.FillProperty, state == HostState.Problem ? "SurfaceBrush" : brush);
        StateRing.SetResourceReference(Shape.FillProperty, state is HostState.Showing or HostState.Problem ? brush : "SurfaceBrush");
        StateCore.Visibility = state is HostState.Connected or HostState.Problem ? Visibility.Visible : Visibility.Collapsed;
        StateHalo.SetResourceReference(Shape.FillProperty, brush);
        StateHalo.Visibility = state is HostState.Connected or HostState.Showing ? Visibility.Visible : Visibility.Hidden;
        StopButton.Visibility = state == HostState.Showing ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>つないでいる端末(名前と経路の札)と映像(大きさ・フレームレート・カメラの札)。name が null なら「つないでいる端末はありません」。</summary>
    internal void ShowSession(string? name, bool usb, StreamConfigMsg? config, int fps)
    {
        DeviceText.Text = name ?? Strings.Get("Main_NoDevice");
        DeviceText.Foreground = name is null ? (Brush)FindResource("TextMutedBrush") : (Brush)FindResource("TextBrush");
        DisconnectButton.IsEnabled = name is not null;
        RouteTag.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
        RouteIcon.Text = usb ? "" : "";
        RouteText.Text = Strings.Get(usb ? "Link_Usb" : "Link_Lan");
        AutomationProperties.SetName(DeviceText, name is null ? DeviceText.Text : Strings.Format("Main_DeviceLine", name, RouteText.Text));

        var camera = config is null ? "" : Strings.Get(config.Camera == "front" ? "Camera_Front" : "Camera_Back");
        VideoText.Text = "—";
        VideoText.Visibility = config is null ? Visibility.Visible : Visibility.Collapsed;
        VideoChips.Visibility = config is null ? Visibility.Collapsed : Visibility.Visible;
        VideoChips.ItemsSource = config is null ? null : new[] { $"{config.Width}x{config.Height}", $"{fps} fps", camera };
        AutomationProperties.SetName(VideoChips, config is null ? "" : Strings.Format("Main_VideoLine", config.Width, config.Height, fps, camera));
    }

    /// <summary>ペアリングした端末の一覧。無ければ線画と 1 行の案内(USB が使えないときはその理由)。</summary>
    internal void ShowDevices(IReadOnlyList<DeviceRow> rows, bool usbBlocked)
    {
        DeviceList.ItemsSource = rows;
        var empty = rows.Count == 0;
        DeviceList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        DeviceCountTag.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        DeviceCountText.Text = rows.Count.ToString(CultureInfo.InvariantCulture);
        EmptyText.Text = Strings.Get(usbBlocked ? "Hint_UsbUnavailable" : "Hint_NoDevices");
        HintText.Text = usbBlocked && !empty ? Strings.Get("Hint_UsbUnavailable") : ""; // 空のときは案内を絵の下に出す
    }

    internal void Refresh()
    {
        var session = _host.Session;
        ShowState(_host.State);
        ShowSession(session?.DeviceName, session?.IsUsb ?? true, _host.Receiver?.Config, _host.LastSecond?.Shown ?? 0);

        var activeId = session?.Hello.DeviceId;
        var usbBlocked = !_host.Settings.UsbEnabled || _host.AdbMissing;
        ShowDevices(_host.Devices.Select(d => new DeviceRow(d.DeviceId, d.Name,
            Strings.Format("Main_DeviceDetail", d.LastSeenAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)), d.DeviceId == activeId)).ToList(),
            usbBlocked);
        AddDeviceButton.IsEnabled = !usbBlocked && !_host.PortUnavailable;

        var banner = PickBanner();
        BannerText.Text = banner ?? "";
        Banner.Visibility = banner is null ? Visibility.Collapsed : Visibility.Visible;

        FooterText.Text = Strings.Format("Footer",
            Strings.Get(_host.Settings.UsbEnabled && !_host.AdbMissing ? "Footer_UsbOn" : "Footer_UsbOff"),
            Strings.Get(_host.Settings.LanEnabled ? "Footer_LanOn" : "Footer_LanOff"),
            _host.Settings.Port);
        SnapshotNote.Text = Strings.Format("Set_SnapshotNote", Snapshot.DirectoryFor(""));
    }

    /// <summary>帯は優先の高い順に 1 つだけ。</summary>
    private string? PickBanner() =>
        _host.PortUnavailable ? Strings.Format("Banner_Port", _host.Settings.Port)
        : _host.PairingDataLost ? Strings.Get("Banner_PairingLost")
        : _host.Settings.UsbEnabled && _host.AdbMissing ? Strings.Get("Banner_AdbMissing")
        : _host.Watcher is { Unauthorized.Count: > 0 } ? Strings.Get("Banner_Unauthorized")
        : _host.Watcher is { ReverseFailing: true } ? Strings.Get("Banner_ReverseFailing")
        : _host.DiscoveryUnavailable ? Strings.Format("Banner_Hidden", LinkOptions.DefaultPort)
        : null;

    /// <summary>設定の欄に今の値を入れる。</summary>
    internal void LoadSettings()
    {
        _loading = true;
        var s = _host.Settings;
        UsbCheck.IsChecked = s.UsbEnabled;
        LanCheck.IsChecked = s.LanEnabled;
        PortBox.Text = s.Port.ToString(CultureInfo.InvariantCulture);
        AdbPathBox.Text = s.AdbPath;
        KeepCheck.IsChecked = s.KeepWindowOnDisconnect;
        SnapshotBox.Text = s.SnapshotDir;
        StartupCheck.IsChecked = s.StartWithWindows;
        LanguageBox.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, s.Language));
        PortError.Visibility = Visibility.Collapsed;
        _loading = false;
    }

    /// <summary>ポートの欄: 1024〜65535 の整数だけ。</summary>
    internal static bool TryPort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1024 and <= 65535;

    /// <summary>欄の値を設定にして保存する(ポートが範囲の外なら保存しない)。</summary>
    internal void CommitSettings()
    {
        if (_loading)
        {
            return;
        }

        var portOk = TryPort(PortBox.Text, out var port);
        PortError.Visibility = portOk ? Visibility.Collapsed : Visibility.Visible;
        var s = _host.Settings;
        _host.ApplySettings(s with
        {
            UsbEnabled = UsbCheck.IsChecked == true,
            LanEnabled = LanCheck.IsChecked == true,
            Port = portOk ? port : s.Port,
            AdbPath = AdbPathBox.Text.Trim(),
            KeepWindowOnDisconnect = KeepCheck.IsChecked == true,
            SnapshotDir = SnapshotBox.Text.Trim(),
            StartWithWindows = StartupCheck.IsChecked == true,
            Language = Languages[Math.Max(0, LanguageBox.SelectedIndex)],
        });
    }

    private void OnSettingClick(object sender, RoutedEventArgs e) => CommitSettings();

    private void OnTextCommit(object sender, RoutedEventArgs e) => CommitSettings();

    private void OnCommitKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitSettings();
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e) => CommitSettings();

    private void OnAddDevice(object sender, RoutedEventArgs e) => new PairWindow(_host) { Owner = this }.ShowDialog();

    private void OnDisconnect(object sender, RoutedEventArgs e) => _ = _host.DisconnectAsync();

    private void OnStopShowing(object sender, RoutedEventArgs e) => StopShowingRequested?.Invoke();

    /// <summary>「映像を止める」(App が映像の窓を閉じる = Notice(stop))。</summary>
    public event Action? StopShowingRequested;

    private void OnUnpair(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string deviceId })
        {
            _ = _host.UnpairAsync(deviceId);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D1 or Key.D2)
        {
            SelectTab(e.Key - Key.D1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            Hide(); // トレイにしまう
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true; // × はトレイにしまう(本当の終了はトレイの「終了」)
            Hide();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _host.Changed -= OnHostChanged;
        base.OnClosed(e);
    }
}
