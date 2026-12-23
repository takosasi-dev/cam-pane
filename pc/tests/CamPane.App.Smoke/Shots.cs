// 画面の写真(--shots <フォルダ>): 窓を Show せず、窓の中身を外して決まった大きさで並べ、RenderTargetBitmap で PNG にする(日英)。
// 書く物: メイン(状態ごと・空・狭い幅・文字 1 段小さく・設定)、端末を追加(待ち・要求・断った・時間切れ・追加)、映像の窓(状態ごと・帯・メニュー・小さい窓)、トレイ(メニュー・アイコン 4 状態 x 16/24/32px)。
// 映像は合成の見本の絵(机の上を真上から)。この PC の名前・フォルダや実物の映像は写さない。
using System.IO;
using System.Windows;
using CamPane.App;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;
using Drawing = System.Drawing;

namespace CamPane.App.Smoke;

internal static partial class Program
{
    private static void Shots(AppHost host, string outDir)
    {
        Directory.CreateDirectory(outDir);
        foreach (var lang in new[] { "ja", "en" })
        {
            Strings.UseLanguage(lang);
            MainShots(host, lang, outDir);
            PairShots(host, lang, outDir);
            VideoShots(host, lang, outDir);
            TrayMenuShot(lang, outDir);
        }

        Strings.UseLanguage("ja");
        TrayShot(outDir);
    }

    /// <summary>メイン: 待機(本物の部品の今の状態。adb が無い帯)・空・接続中(LAN)・映している(USB)・問題あり・狭い幅・設定。</summary>
    private static void MainShots(AppHost host, string lang, string outDir)
    {
        var main = new MainWindow(host);
        main.Refresh();
        var stage = Stage(main);
        string Shot(string name, double w = 600, double? h = 640) => RenderPng(stage, w, h, Path.Combine(outDir, $"main-{name}-{lang}.png"));
        var config = new StreamConfigMsg(1280, 720, 30, "baseline", "", "", "back", 0);
        var lastSeen = Strings.Format("Main_DeviceDetail", "2026-11-25 21:40");
        MainWindow.DeviceRow[] rows =
        [
            new("dev-a", "dtab d-01J", lastSeen, true),
            new("dev-b", "Pixel 7a", Strings.Format("Main_DeviceDetail", "2026-11-20 09:12"), false),
        ];

        Save(Shot("waiting"));
        main.Banner.Visibility = Visibility.Collapsed;
        main.ShowDevices([], usbBlocked: false);
        Save(Shot("empty"));

        main.ShowState(HostState.Connected);
        main.ShowSession("dtab d-01J", usb: false, null, 0);
        main.ShowDevices(rows, usbBlocked: false);
        Save(Shot("connected"));

        main.ShowState(HostState.Showing);
        main.ShowSession("dtab d-01J", usb: true, config, 30);
        Save(Shot("showing"));
        Save(Shot("showing-narrow", 480, 560));
        main.FooterText.Text = Strings.Format("Footer", Strings.Get("Footer_UsbOn"), Strings.Get("Footer_LanOff"), 47817); // README の写真: 下の帯の文は動いている時の物にする
        Save(Shot("readme", 600, 480));
        System.Windows.Documents.TextElement.SetFontSize(stage, 12); // 文字を 1 段小さく(既定 13)
        Save(Shot("showing-text12"));
        System.Windows.Documents.TextElement.SetFontSize(stage, 13);

        main.ShowState(HostState.Problem);
        main.BannerText.Text = Strings.Get("Banner_Unauthorized");
        main.Banner.Visibility = Visibility.Visible;
        Save(Shot("problem"));

        main.SelectTab(1);
        Pump();
        main.SnapshotBox.Text = ""; // この PC のフォルダの名前を写さない
        main.SnapshotNote.Text = Strings.Format("Set_SnapshotNote", @"C:\Users\you\Pictures\CamPane");
        Save(RenderPng(stage, 600, null, Path.Combine(outDir, $"settings-{lang}.png")));
        Save(RenderPng(stage, 480, null, Path.Combine(outDir, $"settings-narrow-{lang}.png")));
        main.AllowClose = true;
        main.Close();
    }

    /// <summary>端末を追加: 待っている(残り 84 秒)・要求が来た(6 桁の升)・断った・時間切れ・追加した。</summary>
    private static void PairShots(AppHost host, string lang, string outDir)
    {
        var pair = new PairWindow(host);
        var closed = false;
        pair.Closed += (_, _) => closed = true;
        var stage = Stage(pair);
        string Shot(string name) => RenderPng(stage, 480, null, Path.Combine(outDir, $"pair-{name}-{lang}.png"));
        var prompt = new PairingPrompt("dev-x", "dtab d-01J", "407193");

        pair.ExpireIn(TimeSpan.FromSeconds(84));
        Save(Shot("waiting"));
        var decision = new TaskCompletionSource<bool>();
        pair.ShowRequest(prompt, decision);
        Save(Shot("request"));
        decision.TrySetResult(false);
        pair.ShowResult(prompt, approved: false);
        Save(Shot("denied"));
        pair.ExpireIn(TimeSpan.Zero);
        Save(Shot("timeout"));
        pair.ShowResult(prompt, approved: true);
        Save(Shot("added"));
        if (!closed)
        {
            pair.Close();
        }
    }

    /// <summary>映像の窓: ふだん(四隅と灯だけ)・帯を出した・撮った・診断・届いていない・表示できない・右クリックのメニュー・小さい窓・縦長。</summary>
    private static void VideoShots(AppHost host, string lang, string outDir)
    {
        var (video, receiver) = OpenSceneVideo(host);
        using (receiver)
        {
            var stage = Stage(video);
            string Shot(string name, double w = 640, double h = 360) => RenderPng(stage, w, h, Path.Combine(outDir, $"video-{name}-{lang}.png"));

            Save(Shot("live"));
            video.ForceControls(true);
            Save(Shot("hover"));
            video.ToggleDiagnostics();
            video.TopmostButton.IsChecked = true; // 入っている印の見本(設定は変えない)
            video.ShowDiagnostics(new ReceiverSecond(30, 30, 0, 0, 300, 1, new LatencySummary(30, 8_000, 12_000),
                new LatencySummary(30, 41_000, 55_000), 1280, 720), 1280, 720);
            Save(Shot("diag"));
            video.ToggleDiagnostics();

            // 小さい窓(最小に近い)と、縦長(90 度回した絵を横長の窓に)
            Save(Shot("small", 240, 135));
            Save(Shot("medium", 400, 225));
            video.ForceControls(false);
            video.Rotate();
            Save(Shot("portrait", 640, 360));
            video.Rotate();
            video.Rotate();
            video.Rotate();

            // 撮った: 光は動きを止めると出ないので、途中の濃さを置いて写す
            Check(video.TakeSnapshot() is not null, $"[{lang}] 見本の絵を撮れる");
            video.FlashRect.Opacity = 0.45;
            Save(Shot("snap-flash"));
            video.FlashRect.Opacity = 0;
            Save(Shot("snap-saved"));
            video.ShowToast("Video_SaveFailed", VideoWindow.ToastKind.Failed);
            Save(Shot("snap-failed"));
            video.ClearToast();

            video.AgeLastFrame(TimeSpan.FromSeconds(5));
            Save(Shot("nosignal"));
            video.ShowCannotDisplay();
            Save(Shot("cannot"));
            MenuShot(video, Path.Combine(outDir, $"video-menu-{lang}.png"));
            video.CloseByHost();
        }
    }

    /// <summary>見本の絵(机の上の紙・マグ・鉛筆を真上から。合成)を 1 枚出した映像の窓を作る。窓は出さない。</summary>
    private static (VideoWindow Video, StreamReceiver Receiver) OpenSceneVideo(AppHost host)
    {
        host.SaveWindow(host.Settings.Window with { Mirror = false, Rotation = 0, Topmost = false, Borderless = false }); // 確かめの途中で変えた分を戻す
        var decoders = new FakeDecoders(DeskScene(640, 360), 640, 360);
        var receiver = new StreamReceiver((_, _, _) => ValueTask.CompletedTask, decoders.Create, SystemClock.Instance, () => 0, _ => { });
        var config = new StreamConfigMsg(640, 360, 30, "baseline",
            Convert.ToBase64String(Convert.FromHexString("6742e033ab402802dc80")), Convert.ToBase64String(Convert.FromHexString("28ee3c80")), "back", 0);
        receiver.OnFrameAsync(new Frame((byte)MessageType.StreamConfig, Messages.ToJson(config)), default).AsTask().Wait();
        var video = new VideoWindow(host, receiver, config, "dtab d-01J");
        receiver.OnFrameAsync(new Frame((byte)MessageType.VideoFrame, Messages.VideoFrame(0, true, 0, 0, FakeDecoders.KeyUnit)), default).AsTask().Wait();
        WaitFor(() => video.Picture.Source is not null);
        return (video, receiver);
    }

    /// <summary>右クリックのメニューを、開かずにそれだけで並べて PNG にする(ContextMenu は親を持てない。印の入った行も見せる)。</summary>
    private static void MenuShot(VideoWindow video, string path)
    {
        var menu = video.Menu;
        video.TopmostItem.IsChecked = true;
        video.MirrorItem.IsChecked = true;
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Pump();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = menu.DesiredSize;
        menu.Arrange(new Rect(size));
        menu.UpdateLayout();
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x30, 0x2A, 0x24)), null, new Rect(0, 0, size.Width + 32, size.Height + 32));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(menu), null, new Rect(16, 16, size.Width, size.Height));
        }

        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(size.Width + 32), (int)Math.Ceiling(size.Height + 32), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var f = File.Create(path))
        {
            enc.Save(f);
        }

        Save(path);
    }

    /// <summary>机を真上から見た合成の絵(木目の机・罫線の紙と走り書き・マグ・鉛筆)を NV12(BT.709 限定レンジ)で作る。</summary>
    private static byte[] DeskScene(int w, int h)
    {
        var rgb = new (double R, double G, double B)[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                // 机: 暖かい茶の木目
                var grain = (Math.Sin((y * 0.21) + (Math.Sin(x * 0.013) * 3)) * 0.5) + 0.5;
                var shade = 1 - (Math.Abs(x - (w / 2.0)) / w * 0.35);
                var c = (R: (118 + (grain * 22)) * shade, G: (82 + (grain * 14)) * shade, B: (54 + (grain * 8)) * shade);

                // 紙: 少し温かい白、青い罫線、赤い余白線、右下に影
                if (x is >= 160 and < 420 && y is >= 34 and < 330)
                {
                    c = (244, 240, 228);
                    if ((y - 70) % 20 == 0 && y > 60)
                    {
                        c = (170, 196, 222);
                    }

                    if (x is 196 or 197)
                    {
                        c = (226, 140, 140);
                    }
                }
                else if (x is >= 166 and < 426 && y is >= 40 and < 336)
                {
                    c = (c.R * 0.6, c.G * 0.6, c.B * 0.6);
                }

                // マグ: 外の縁、白い陶器、中のコーヒー
                var d = Math.Sqrt(Math.Pow(x - 528, 2) + Math.Pow(y - 112, 2));
                if (d < 64)
                {
                    c = d < 44 ? (72, 44, 28) : d < 58 ? (232, 234, 236) : (c.R * 0.55, c.G * 0.55, c.B * 0.55);
                    if (d < 44 && Math.Sqrt(Math.Pow(x - 516, 2) + Math.Pow(y - 100, 2)) < 9)
                    {
                        c = (150, 110, 80); // 光の映り込み
                    }
                }

                // 鉛筆: 黄色の軸、木の削り口、黒い芯、桃色の消しゴム
                if (y is >= 286 and < 298 && x is >= 446 and < 612)
                {
                    c = x < 462 ? (x < 452 ? (40, 40, 44) : (222, 186, 140)) : x > 596 ? (230, 150, 160) : (240, 196, 48);
                }

                rgb[(y * w) + x] = c;
            }
        }

        // 走り書き(紙の罫線の上を波のように)
        for (var line = 0; line < 9; line++)
        {
            var baseY = 86 + (line * 20);
            var len = 150 + (line * 37 % 90);
            for (var t = 0.0; t < len; t += 0.25)
            {
                var px = 210 + (int)t;
                var py = baseY - 6 + (int)(Math.Sin(t * 0.45 + line) * 3) + (int)(Math.Sin(t * 0.11) * 2);
                for (var k = 0; k < 2; k++)
                {
                    if (px < 412 && py + k is >= 0 and < 360)
                    {
                        rgb[((py + k) * w) + px] = (52, 60, 92);
                    }
                }
            }
        }

        var nv12 = new byte[w * h * 3 / 2];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (r, g, b) = rgb[(y * w) + x];
                nv12[(y * w) + x] = (byte)Math.Clamp(16 + (219 * ((0.2126 * r) + (0.7152 * g) + (0.0722 * b)) / 255), 0, 255);
            }
        }

        for (var y = 0; y < h / 2; y++)
        {
            for (var x = 0; x < w / 2; x++)
            {
                var (r, g, b) = rgb[(y * 2 * w) + (x * 2)];
                var i = (w * h) + (y * w) + (x * 2);
                nv12[i] = (byte)Math.Clamp(128 + (224 * ((-0.1146 * r) - (0.3854 * g) + (0.5 * b)) / 255), 0, 255);
                nv12[i + 1] = (byte)Math.Clamp(128 + (224 * ((0.5 * r) - (0.4542 * g) - (0.0458 * b)) / 255), 0, 255);
            }
        }

        return nv12;
    }

    private static void Save(string path)
    {
        Check(File.Exists(path), path);
        Console.WriteLine("書いた: " + path);
    }

    /// <summary>トレイの右クリックのメニュー(映している・待機の 2 つ)を、開かずに WinForms の DrawToBitmap で絵にする(アイコンは出さない)。</summary>
    private static void TrayMenuShot(string lang, string outDir)
    {
        using var tray = new Tray(() => { }, () => { }, () => { });
        foreach (var (state, tip) in new[] { (HostState.Showing, Strings.Format("Tray_Showing", "dtab d-01J")), (HostState.Waiting, Strings.Get("Tray_Waiting")) })
        {
            tray.Update(state, tip);
            var menu = tray.Menu;
            menu.Size = menu.GetPreferredSize(Drawing.Size.Empty);
            using var sheet = new Drawing.Bitmap(menu.Width + 32, menu.Height + 32);
            using (var g = Drawing.Graphics.FromImage(sheet))
            {
                g.Clear(Drawing.Color.FromArgb(0x30, 0x2A, 0x24));
            }

            using (var body = new Drawing.Bitmap(menu.Width, menu.Height))
            {
                menu.DrawToBitmap(body, new Drawing.Rectangle(0, 0, menu.Width, menu.Height));
                using var g = Drawing.Graphics.FromImage(sheet);
                g.DrawImage(body, 16, 16);
            }

            var path = Path.Combine(outDir, $"tray-menu-{state.ToString().ToLowerInvariant()}-{lang}.png");
            sheet.Save(path, Drawing.Imaging.ImageFormat.Png);
            Save(path);
        }
    }

    /// <summary>トレイのアイコン 4 状態 x 16/24/32px を 8 倍(ぼかさず)で、暗いタスクバーと明るいタスクバーの上に並べる。</summary>
    private static void TrayShot(string outDir)
    {
        TrayState[] states = [TrayState.Waiting, TrayState.Connected, TrayState.Showing, TrayState.Problem];
        int[] sizes = [16, 24, 32];
        const int Zoom = 8, Cell = (32 * Zoom) + 24;
        Drawing.Color[] backs = [Drawing.Color.FromArgb(0x20, 0x20, 0x20), Drawing.Color.FromArgb(0xF3, 0xF3, 0xF3)];
        using var sheet = new Drawing.Bitmap(Cell * states.Length, Cell * sizes.Length * backs.Length);
        using (var g = Drawing.Graphics.FromImage(sheet))
        {
            g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.Half;
            for (var b = 0; b < backs.Length; b++)
            {
                for (var r = 0; r < sizes.Length; r++)
                {
                    var y = ((b * sizes.Length) + r) * Cell;
                    using (var back = new Drawing.SolidBrush(backs[b]))
                    {
                        g.FillRectangle(back, 0, y, sheet.Width, Cell);
                    }

                    for (var c = 0; c < states.Length; c++)
                    {
                        using var icon = TrayIcons.Draw(states[c], sizes[r]).ToBitmap();
                        g.DrawImage(icon, new Drawing.Rectangle((c * Cell) + 12, y + 12, sizes[r] * Zoom, sizes[r] * Zoom));
                    }
                }
            }
        }

        var path = Path.Combine(outDir, "tray-icons.png");
        sheet.Save(path, Drawing.Imaging.ImageFormat.Png);
        Save(path);
    }
}
