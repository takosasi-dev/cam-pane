// App の窓を出さない確かめ: STA で App.InitializeComponent を通し(入口が App でないので OnStartup は何も作らない)、AppHost(一時フォルダ・偽の adb・
// 偽の Run キー・偽のデコーダー)と各窓を作る。窓を Show しない・トレイを出さない・音を出さない。待ち受けは 127.0.0.1 の空いているポートだけ。
// 偽の端末を TLS でつなぎ、映像の窓に絵が届くこと・窓を閉じると Notice(stop) が届くことまで通す。失敗が 1 つでもあれば終了コード 1。
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CamPane.App;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;

namespace CamPane.App.Smoke;

internal static partial class Program
{
    private static int _passed;
    private static readonly List<string> Failures = [];

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var shotsDir = args.Length >= 2 && args[0] == "--shots" ? Path.GetFullPath(args[1]) : null;
        var dir = Path.Combine(Path.GetTempPath(), "campane-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable(DataPaths.OverrideVariable, dir);
        try
        {
            Run(dir, shotsDir);
        }
#pragma warning disable CA1031 // 確かめの途中の例外は失敗として数えて出す
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Failures.Add("例外: " + ex);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // ログが開いたままなど。一時フォルダなので残してよい
            }
        }

        foreach (var f in Failures)
        {
            Console.WriteLine("FAIL " + f);
        }

        Console.WriteLine(Failures.Count == 0 ? $"SMOKE OK ({_passed} checks)" : $"SMOKE FAILED ({Failures.Count} of {_passed + Failures.Count})");
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string what)
    {
        lock (Failures) // 偽の端末の受信のスレッドからも呼ぶ
        {
            if (ok)
            {
                _passed++;
            }
            else
            {
                Failures.Add(what);
            }
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static bool WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            Thread.Sleep(25);
            Pump();
        }

        return condition();
    }

    private static T Await<T>(Task<T> task)
    {
        Check(WaitFor(() => task.IsCompleted), "待ち: " + task);
        return task.GetAwaiter().GetResult();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static readonly byte[] Token = RandomNumberGenerator.GetBytes(32);

    private static void Run(string dir, string? shotsDir)
    {
        Theme.Animate = false; // 止まった絵で確かめる(光・明滅・出し入れの動きを使わない)
        CheckStrings();

        // 一時の設定(空いているポート、撮った絵は一時フォルダ)と、鍵と、台帳 1 台
        var paths = DataPaths.Resolve();
        var port = FreePort();
        File.WriteAllText(paths.Settings, $$"""{ "schemaVersion": 1, "port": {{port}}, "snapshotDir": "{{Path.Combine(dir, "snap").Replace("\\", "\\\\", StringComparison.Ordinal)}}" }""");
        Identity.LoadOrCreate(paths.Identity, SystemClock.Instance).Identity.Dispose();
        var now = DateTimeOffset.UtcNow;
        DeviceStore.Save(paths.Devices, [new DeviceEntry("dev-a", "端末 A", Convert.ToHexStringLower(SHA256.HashData(Token)), now.AddDays(-1), now)]);

        var app = new App();
        app.InitializeComponent(); // 飛ばさない(画面の定義の読み込みを通す)
        var cultureBefore = Strings.Culture;
        Pump();
        Check(app.MainWindow is null && app.Windows.Count == 0 && Strings.Culture == cultureBefore, "Smoke では App.OnStartup が本物の部品と窓を作らない");
        Check(App.ShowsSplash([]) && !App.ShowsSplash([StartupRegistration.TrayArgument]), "起動画面は普通の起動だけ(--tray では出さない)");
        Check(Application.GetResourceStream(new Uri("pack://application:,,,/CamPane.App;component/" + App.SplashResource)) is { } splash && splash.Stream.Length > 1000,
            "起動画面の絵が資源に入っている");

        var runKey = new FakeRunKey();
        var adb = new FakeAdb();
        var decoders = new FakeDecoders();
        var resume = new FakeResume();
        var host = new AppHost(runKey, adb, null, decoders.Create, resume.Watch);
        try
        {
            CheckHost(host, paths, runKey);
            foreach (var lang in new[] { "ja", "en" })
            {
                Strings.UseLanguage(lang);
                CheckWindows(host, lang);
            }

            Strings.UseLanguage("ja");
            CheckVideo(host, port, dir, decoders);
            if (shotsDir is not null)
            {
                Shots(host, shotsDir);
            }
        }
        finally
        {
            Strings.UseLanguage("ja");
            Check(host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(30)), "AppHost を 30 秒以内に閉じる");
        }

        Check(adb.Calls.All(c => c.Length == 1 && c[0] == "version"), "adb には version だけを(偽物に)頼む: " + string.Join(" | ", adb.Calls.Select(c => string.Join(' ', c))));
        CheckRecovery(paths);
    }

    private static void CheckStrings()
    {
        var ja = Strings.SetOf(CultureInfo.GetCultureInfo("ja"))!.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var en = Strings.SetOf(CultureInfo.GetCultureInfo("en"))?.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Check(en is not null, "英語の Satellite(en\\CamPane.App.resources.dll)を読める");
        if (en is null)
        {
            return;
        }

        var onlyJa = ja.Keys.Except(en.Keys).ToList();
        var onlyEn = en.Keys.Except(ja.Keys).ToList();
        Check(onlyJa.Count == 0 && onlyEn.Count == 0, $"ja と en のキーがそろう(ja だけ: {string.Join(",", onlyJa)} / en だけ: {string.Join(",", onlyEn)})");
        Check(ja.Values.Concat(en.Values).All(v => v.Length > 0), "空の文言が無い");
        Check(en.Values.All(v => !v.Any(c => c is >= '぀' and <= 'ヿ' or >= '一' and <= '鿿')), "英語の文言に日本語が混ざらない");
        Check(ja.Values.Concat(en.Values).All(v => !v.EnumerateRunes().Any(r => r.Value >= 0x1F000)), "絵文字を使わない");
        Check(ja["Video_NoSignal"] == "映像が届いていません" && ja["Video_CannotShow"] == "映像を表示できません" && ja["Video_NoPicture"] == "映像がありません"
            && ja["Video_SaveFailed"] == "保存できませんでした" && ja["Video_Title"] == "CamPane — {0}", "§9.4・§10 の文言のまま");
        Strings.UseLanguage("en");
        Check(Strings.Get("Tab_Settings") == "Settings", "UseLanguage(en) で英語を引く");
        Strings.UseLanguage("ja");
        Check(Strings.Get("Tab_Settings") == "設定", "UseLanguage(ja) で日本語を引く");
        Check(Strings.Resolve("auto", CultureInfo.GetCultureInfo("ja-JP")).Name == "ja" && Strings.Resolve("auto", CultureInfo.GetCultureInfo("de-DE")).Name == "en", "auto の言語");
    }

    private static void CheckHost(AppHost host, DataPaths paths, FakeRunKey runKey)
    {
        Check(!host.PortUnavailable && host.State == HostState.Waiting, $"127.0.0.1 で待ち受けて待機中({host.State})");
        Check(WaitFor(() => host.AdbMissing), "偽の adb の version が通らないと「adb が見つからない」");
        Check(host.Devices.Count == 1 && host.Devices[0].Name == "端末 A", "台帳の 1 台");
        host.ApplySettings(host.Settings with { StartWithWindows = true });
        Check(runKey.Value == StartupRegistration.CommandFor(Environment.ProcessPath!), "startWithWindows を真にすると Run に書く(偽物)");
        host.ApplySettings(host.Settings with { StartWithWindows = false, KeepWindowOnDisconnect = true });
        Check(runKey.Value is null, "偽にすると消す");
        var saved = new SettingsStore(paths.Settings, SystemClock.Instance).Load().Settings;
        Check(saved.KeepWindowOnDisconnect && saved.Port == host.Settings.Port, "変えた値はすぐ settings.json に保存される");
        host.ApplySettings(host.Settings with { KeepWindowOnDisconnect = false, Window = host.Settings.Window with { Rotation = 45 } });
        Check(host.Settings.Window.Rotation == 0, "範囲の外は Normalize で直す");
        host.Sample();
        Check(host.LastSecond is null, "つないでいなければ Sample は数字を持たない");
    }

    private static void CheckWindows(AppHost host, string lang)
    {
        var main = new MainWindow(host);
        var closed = false;
        main.Closed += (_, _) => closed = true;
        Check(main.Title == "CamPane", $"[{lang}] メインの題");
        Check(main.Background is SolidColorBrush { Color: { R: 0x0F, G: 0x17, B: 0x20 } }, $"[{lang}] 地の色(Theme.xaml の Bg)");
        main.Refresh();
        Pump();
        Check(main.StateText.Text == (lang == "ja" ? "待機中" : "Waiting"), $"[{lang}] 状態の文: {main.StateText.Text}");
        Check(main.FooterText.Text.Contains(host.Settings.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), $"[{lang}] 下の帯にポート");
        Check(main.Banner.Visibility == Visibility.Visible, $"[{lang}] 帯(adb が見つからない): {main.BannerText.Text}");
        Check(main.DeviceList.Items.Count == 1, $"[{lang}] 端末の一覧に 1 台");
        Check(main.PortBox.Text == host.Settings.Port.ToString(CultureInfo.InvariantCulture), $"[{lang}] 設定の欄に今の値");
        Check(!MainWindow.TryPort("1023", out _) && MainWindow.TryPort(" 65535 ", out var p) && p == 65535 && !MainWindow.TryPort("x", out _), "ポートの欄の確かめ");
        main.Close();
        Pump();
        Check(!closed, $"[{lang}] × ではトレイにしまう(閉じない)");
        main.AllowClose = true;
        main.Close();
        Pump();
        Check(closed, $"[{lang}] 終了のときは閉じる");

        var pair = new PairWindow(host);
        var pairClosed = false;
        pair.Closed += (_, _) => pairClosed = true;
        pair.Close();
        Check(pairClosed, $"[{lang}] 端末を追加の窓を作って閉じる");

        var tray = new Tray(() => { }, () => { }, () => { });
        tray.Refresh(host);
        Check(tray.State == HostState.Waiting && tray.Tip == Strings.Get("Tray_Waiting") && !tray.StopShowingVisible, $"[{lang}] トレイ: 待機中のツールチップ、映像を止めるは出さない");
        tray.Dispose();
    }

    /// <summary>偽の端末をつないで映像の窓まで通す: 絵が描かれ、回転と反転の変換が Core の計算どおりで、撮れて、閉じると Notice(stop) が届く。</summary>
    private static void CheckVideo(AppHost host, int port, string dir, FakeDecoders decoders)
    {
        var configs = new TaskCompletionSource<(StreamReceiver Receiver, StreamConfigMsg Config, string Name)>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ConfigReceived += (r, c, n) => configs.TrySetResult((r, c, n));
        var device = Await(SmokeDevice.ConnectAsync(port));
        try
        {
            device.Send(MessageType.Hello, Messages.ToJson(new HelloMsg(1, Messages.App, "dev-a", Convert.ToBase64String(Token), "端末 A", "0.0.1")));
            Check(Messages.FromJson<HelloAckMsg>(Await(device.ReadAsync(MessageType.HelloAck)).Payload.Span).Ok, "偽の端末が Hello で認証される");
            Check(WaitFor(() => host.State == HostState.Connected), $"接続中になる({host.State})");
            device.Send(MessageType.StreamConfig, Messages.ToJson(new StreamConfigMsg(64, 32, 30, "baseline",
                Convert.ToBase64String(Convert.FromHexString("6742e033ab402802dc80")), Convert.ToBase64String(Convert.FromHexString("28ee3c80")), "back", 90)));
            var (receiver, config, name) = Await(configs.Task);
            Check(config.RotationDegrees == 90 && name == "端末 A" && WaitFor(() => host.State == HostState.Showing), "StreamConfig で映している(D-6 で窓を開く合図)");

            var video = new VideoWindow(host, receiver, config, name);
            Check(video.Title == "CamPane — 端末 A", "映像の窓の題: " + video.Title);
            Check(video.TakeSnapshot() is null && video.ToastText.Text == "映像がありません" && video.Toast.Visibility == Visibility.Visible, "絵の前に撮ると「映像がありません」");
            Check(video.Controls.Opacity == 0 && !video.Controls.IsHitTestVisible, "操作の帯はマウスを乗せるまで出ない");
            device.Send(MessageType.VideoFrame, Messages.VideoFrame(0, true, 0, 0, FakeDecoders.KeyUnit));
            Check(WaitFor(() => video.Picture.Source is System.Windows.Media.Imaging.WriteableBitmap { PixelWidth: 64, PixelHeight: 32 }), "絵が WriteableBitmap(Bgr32)に描かれる");

            // 窓の中身を外して 360x640 に置き、回転 90 度の変換が Core の計算どおりか見る(窓は出さない)
            var stage = Stage(video);
            Layout(stage, 360, 640);
            var expected = ViewTransform.Fit(64, 32, 90, false, video.Stage.ActualWidth, video.Stage.ActualHeight).Transform;
            var m = ((MatrixTransform)video.Picture.RenderTransform).Matrix;
            Check(Math.Abs(m.M12 - expected.M12) < 1e-9 && Math.Abs(m.M21 - expected.M21) < 1e-9 && Math.Abs(m.OffsetX - expected.OffsetX) < 1e-9, $"回転 90 度の変換(AC-6): {m}");
            var png = RenderPng(stage, 360, 640, Path.Combine(dir, "video.png"));
            Check(File.Exists(png) && new FileInfo(png).Length > 100, "映像の窓の中身を PNG にできる");
            using (var bmp = new System.Drawing.Bitmap(png))
            {
                // 左半分が白・右半分が黒の絵を時計回りに 90 度: 上半分が白、下半分が黒
                Check(bmp.GetPixel(180, 200).GetBrightness() > 0.9 && bmp.GetPixel(180, 440).GetBrightness() < 0.1, "回した絵の上が白・下が黒");
            }

            video.ToggleMirror();
            video.Rotate();
            Check(host.Settings.Window is { Mirror: true, Rotation: 90 }, "反転と回転を設定に保存する");
            var snap = video.TakeSnapshot();
            Check(snap is not null && Path.GetFileName(snap).StartsWith("CamPane_", StringComparison.Ordinal), "撮ると snapshotDir に CamPane_<日時>.png");
            Check(video.ToastText.Text == "保存しました" && video.FlashRect.Opacity == 0, "撮ると「保存しました」(動きを止めていれば光らない)");
            Check(video.TopmostButton.IsChecked == false && video.MirrorButton.IsChecked == true, "帯の入/切の印が設定に合う(反転が入)");
            Check(video.LiveBadge.Visibility == Visibility.Visible && video.Finder.Visibility == Visibility.Visible, "絵が届いている間は送信中の灯と四隅の括弧");
            if (snap is not null)
            {
                using var shot = new System.Drawing.Bitmap(snap);
                Check((shot.Width, shot.Height) == (64, 32), $"回転 90+90 = 180 度なので撮った絵は 64x32: {shot.Width}x{shot.Height}");
            }

            // 最小化中は描かず、元に戻したら RequestKeyframe(§10)。出していない窓には StateChanged が来ないので、その受け口を直に呼ぶ
            video.ApplyWindowState(WindowState.Minimized);
            Check(!video.Drawing, "最小化すると描かない");
            device.Send(MessageType.VideoFrame, Messages.VideoFrame(1, false, 0, 0, [0, 0, 0, 1, 0x41, 0x9A, 0x01]));
            video.ApplyWindowState(WindowState.Normal);
            Check(video.Drawing, "元に戻すと描く");
            Check(Await(device.ReadAsync(MessageType.RequestKeyframe)).Payload.Length == 0, "元に戻すと端末へ RequestKeyframe が届く");

            video.DiagItem.IsChecked = true;
            host.Sample();
            Check(WaitFor(() => host.LastSecond is { Shown: >= 1 }), "1 秒の数字に、出した数が入る");
            Check(Await(device.ReadAsync(MessageType.Stats)).Payload.Length > 0, "端末へ Stats が届く");
            Check(VideoWindow.DiagnosticsLine(host.LastSecond, 64, 32).Contains("64x32", StringComparison.Ordinal), "診断の 1 行に大きさ");

            video.Detach(); // 切断の後に残した窓と同じ形: 古い絵があっても撮らない(§10)
            Check(video.TakeSnapshot() is null && video.ToastText.Text == "映像がありません", "映像が届いていない時に撮ると「映像がありません」で、保存しない");
            video.Close(); // D-5: 窓を閉じると Notice(stop)
            var notice = Await(device.ReadAsync(MessageType.Notice));
            Check(Messages.FromJson<NoticeMsg>(notice.Payload.Span).Kind == "stop", "窓を閉じると Notice(stop) が届く");
            Check(WaitFor(() => host.State == HostState.Connected), "止めた後は接続中に戻る");
            Check(decoders.Created >= 1, "偽のデコーダーを使った");
        }
        finally
        {
            device.Dispose();
        }

        Check(WaitFor(() => host.State == HostState.Waiting), "端末が切れたら待機中");
    }

    /// <summary>窓の中身を外し、窓と同じ地・文字の色・字体の入れ物に入れる(窓は出さない)。TabSpan の Smoke の Shots と同じ。</summary>
    internal static System.Windows.Controls.Border Stage(Window window)
    {
        var content = (UIElement)window.Content;
        window.Content = null;
        var stage = new System.Windows.Controls.Border { Background = window.Background, Child = content, UseLayoutRounding = true };
        System.Windows.Documents.TextElement.SetForeground(stage, window.Foreground);
        System.Windows.Documents.TextElement.SetFontFamily(stage, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(stage, window.FontSize);
        return stage;
    }

    internal static void Layout(FrameworkElement stage, double width, double height)
    {
        stage.InvalidateMeasure();
        stage.Measure(new Size(width, height));
        stage.Arrange(new Rect(0, 0, width, height));
        stage.UpdateLayout();
        Pump();
        stage.UpdateLayout();
    }

    internal static string RenderPng(FrameworkElement stage, double width, double? height, string path)
    {
        stage.InvalidateMeasure();
        stage.Measure(new Size(width, height ?? double.PositiveInfinity));
        var h = height ?? Math.Ceiling(stage.DesiredSize.Height);
        Layout(stage, width, h);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)width, (int)h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(stage);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var f = File.Create(path))
        {
            enc.Save(f);
        }

        return path;
    }

    private sealed class FakeRunKey : IRunKey
    {
        public string? Value { get; private set; }

        public string? Get() => Value;

        public void Set(string command) => Value = command;

        public void Delete() => Value = null;
    }

    private sealed class FakeAdb : IAdbRunner
    {
        public List<string[]> Calls { get; } = [];

        /// <summary>真なら、端末が 1 台つながっている adb のふりをする。</summary>
        public bool Working { get; set; }

        public int Reverses
        {
            get
            {
                lock (Calls)
                {
                    return Calls.Count(c => c.Length == 5 && c[2] == "reverse" && c[3] != "--remove");
                }
            }
        }

        public Task<AdbResult> RunAsync(string adbPath, IReadOnlyList<string> args, CancellationToken ct)
        {
            lock (Calls)
            {
                Calls.Add([.. args]);
            }

            return Task.FromResult(Working
                ? new AdbResult(0, args[0] == "devices" ? "List of devices attached\nFAKE1\tdevice\n" : "")
                : new AdbResult(1, "")); // version が通らない = 使えない
        }
    }

    /// <summary>スライスの入った枠ごとに絵を 1 枚出す偽のデコーダー。既定は 64x32(左半分が白、右半分が黒。画素の確かめに使う)。</summary>
    internal sealed class FakeDecoders(byte[] picture, int width, int height)
    {
        public static readonly byte[] KeyUnit = [0, 0, 0, 1, 0x65, 0x88, 0x84];
        private int _created;

        public FakeDecoders()
            : this(MakePicture(), 64, 32)
        {
        }

        public int Created => Volatile.Read(ref _created);

        public IVideoDecoder Create()
        {
            Interlocked.Increment(ref _created);
            return new Decoder(picture, width, height);
        }

        private static byte[] MakePicture()
        {
            var nv12 = new byte[64 * 32 * 3 / 2];
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 64; x++)
                {
                    nv12[(y * 64) + x] = x < 32 ? (byte)235 : (byte)16;
                }
            }

            nv12.AsSpan(64 * 32).Fill(128);
            return nv12;
        }

        private sealed class Decoder(byte[] picture, int width, int height) : IVideoDecoder
        {
            public void Decode(ReadOnlySpan<byte> accessUnit, long timestampUs, DecodedPicture onPicture)
            {
                if (AnnexB.Split(accessUnit, out _).Any(n => n.IsSlice))
                {
                    onPicture(picture, new FrameLayout(width, height, width, 0, 0, width, height));
                }
            }

            public void Dispose()
            {
            }
        }
    }

    /// <summary>TLS でつなぐ偽の端末。受けた枠を溜め、Ping には Pong を返し、どの枠も PC から送ってよい type か確かめる(AC-5)。</summary>
    private sealed class SmokeDevice : IDisposable
    {
        private readonly TcpClient _client;
        private readonly SslStream _stream;
        private readonly Lock _write = new();
        private readonly Channel<Frame> _frames = Channel.CreateUnbounded<Frame>();

        private SmokeDevice(TcpClient client, SslStream stream)
        {
            _client = client;
            _stream = stream;
            _ = Task.Run(ReadLoopAsync);
        }

        public static async Task<SmokeDevice> ConnectAsync(int port)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
            var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12,
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }).ConfigureAwait(false);
            return new SmokeDevice(client, ssl);
        }

        public void Send(MessageType type, byte[] payload)
        {
            lock (_write)
            {
                _stream.Write(FrameCodec.Encode((byte)type, payload));
                _stream.Flush();
            }
        }

        public async Task<Frame> ReadAsync(MessageType expected)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var f = await _frames.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
                if (f.Type == (byte)expected)
                {
                    return f;
                }
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (await FrameCodec.ReadAsync(_stream, CancellationToken.None).ConfigureAwait(false) is { } f)
                {
                    Check(Messages.PcMaySend((MessageType)f.Type, f.Payload.Span), $"AC-5 PC から 0x{f.Type:X2} が届いた");
                    if (f.Type == (byte)MessageType.Ping)
                    {
                        Send(MessageType.Pong, Messages.Pong(Messages.ParsePing(f.Payload.Span), 0));
                    }

                    _frames.Writer.TryWrite(f);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 閉じた
            }
        }

        public void Dispose()
        {
            _stream.Dispose();
            _client.Dispose();
        }
    }
}
