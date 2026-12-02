// 描く矩形と変換(AC-6)、撮る絵の並べ替え、窓の縦横比の保ち方(WM_SIZING)、画面の外の窓の置き直し、設定(§9.3)の既定値・直し・壊れたファイル。
using System.Text.Json.Nodes;

namespace CamPane.Core.Tests;

public class ViewTransformTests
{
    [Fact]
    public void AC6_1280x720_に回転_90_度と反転を当てると_縦長で中央に置き_左上が左上に来る()
    {
        var p = ViewTransform.Fit(1280, 720, 90, mirror: true, 640, 640);
        Assert.Equal((140.0, 0.0, 360.0, 640.0), (p.X, p.Y, p.Width, p.Height));
        Assert.Equal(new Affine(0, 0.5, 0.5, 0, 140, 0), Normalize(p.Transform));
        Assert.Equal((140.0, 0.0), p.Transform.Map(0, 0));       // 映像の左上 → 右上(90 度) → 左上(反転)
        Assert.Equal((140.0, 640.0), p.Transform.Map(1280, 0));  // 映像の右上 → 右下 → 左下
        Assert.Equal((500.0, 0.0), p.Transform.Map(0, 720));     // 映像の左下 → 左上 → 右上
    }

    [Theory]
    [InlineData(0, false, 0, 0, 1280, 720)]
    [InlineData(90, false, 720, 0, 0, 1280)]
    [InlineData(180, false, 1280, 720, 0, 0)]
    [InlineData(270, false, 0, 1280, 720, 0)]
    [InlineData(0, true, 1280, 0, 0, 720)]
    public void 回転と反転ごとに映像の左上と右下の行き先(int rotation, bool mirror, double tlX, double tlY, double brX, double brY)
    {
        var (rw, rh) = ViewTransform.Rotated(1280, 720, rotation);
        var p = ViewTransform.Fit(1280, 720, rotation, mirror, rw, rh); // 枠 = 回した大きさ(倍率 1)
        Assert.Equal((tlX, tlY), p.Transform.Map(0, 0));
        Assert.Equal((brX, brY), p.Transform.Map(1280, 720));
    }

    [Theory]
    [InlineData(1000, 300)]
    [InlineData(300, 1000)]
    [InlineData(1920, 1080)]
    [InlineData(333, 777)]
    public void AC6_窓の大きさを変えても縦横比が保たれ_枠からはみ出さない(double w, double h)
    {
        foreach (var rotation in new[] { 0, 90, 180, 270 })
        {
            var p = ViewTransform.Fit(1280, 720, rotation, mirror: false, w, h);
            var (rw, rh) = ViewTransform.Rotated(1280, 720, rotation);
            Assert.Equal((double)rw / rh, p.Width / p.Height, 6);
            Assert.True(p.X >= -1e-9 && p.Y >= -1e-9 && p.X + p.Width <= w + 1e-9 && p.Y + p.Height <= h + 1e-9);
            Assert.True(Math.Abs(p.Width - w) < 1e-6 || Math.Abs(p.Height - h) < 1e-6); // どちらかの辺はいっぱい
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(180, true)]
    [InlineData(270, true)]
    [InlineData(90, true)]
    public void 撮る絵の並べ替えは_描く変換と同じ所へ画素を運ぶ(int rotation, bool mirror)
    {
        const int W = 3, H = 2;
        var bgra = new byte[W * H * 4];
        for (var i = 0; i < W * H; i++)
        {
            bgra[i * 4] = (byte)(i + 1);
        }

        var (output, rw, rh) = ViewTransform.Apply(bgra, W, H, rotation, mirror);
        var p = ViewTransform.Fit(W, H, rotation, mirror, rw, rh);
        Assert.Equal(ViewTransform.Rotated(W, H, rotation), (rw, rh));
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var (cx, cy) = p.Transform.Map(x + 0.5, y + 0.5);
                Assert.Equal(bgra[((y * W) + x) * 4], output[(((int)cy * rw) + (int)cx) * 4]);
            }
        }
    }

    [Fact]
    public void 縁をつまんだ窓は中身の縦横比に合わせ_反対の辺は動かさない()
    {
        const double Aspect = 16.0 / 9;
        Assert.Equal((0, 0, 656, 399), ViewTransform.Sizing(2, 0, 0, 656, 500, 16, 39, Aspect));     // 右: 幅 640 → 高さ 360
        Assert.Equal((0, 0, 656, 399), ViewTransform.Sizing(8, 0, 0, 656, 999, 16, 39, Aspect));     // 右下
        Assert.Equal((0, 101, 656, 500), ViewTransform.Sizing(4, 0, 0, 656, 500, 16, 39, Aspect));   // 左上: 下はそのまま
        Assert.Equal((10, 0, 666, 399), ViewTransform.Sizing(6, 10, 0, 300, 399, 16, 39, Aspect));   // 下: 高さ 360 → 幅 640
        Assert.Equal((0, 0, 20, 41), ViewTransform.Sizing(1, 0, 0, 20, 100, 16, 39, Aspect));          // 中身の幅 4 → 高さ 2
    }

    [Fact]
    public void 画面の外の窓は主モニターの作業領域の中央へ_見えている窓はそのまま()
    {
        var screen = (-1920.0, 0.0, 3840.0, 1080.0);
        var work = (0.0, 0.0, 1920.0, 1040.0);
        Assert.Equal((100.0, 100.0), WindowPlacement.Fix(100, 100, 640, 360, screen, work));
        Assert.Equal((-1800.0, 50.0), WindowPlacement.Fix(-1800, 50, 640, 360, screen, work)); // 左のモニター
        Assert.Equal((640.0, 340.0), WindowPlacement.Fix(5000, 100, 640, 360, screen, work));
        Assert.Equal((640.0, 340.0), WindowPlacement.Fix(1900, 1060, 640, 360, screen, work)); // 端に 20 しか掛かっていない
    }

    private static Affine Normalize(Affine a) => new(a.M11 + 0.0, a.M12 + 0.0, a.M21 + 0.0, a.M22 + 0.0, a.OffsetX + 0.0, a.OffsetY + 0.0);
}

public sealed class SettingsTests : IDisposable
{
    // 仕様書 §9.3 の JSON をそのまま写した物。既定値と項目の名前の正
    private const string SpecDefaults = """
        { "schemaVersion": 1, "port": 47817, "usbEnabled": true, "lanEnabled": false, "adbPath": "",
          "window": { "x": 100, "y": 100, "width": 640, "height": 360, "topmost": false, "mirror": false, "rotation": 0, "borderless": false },
          "keepWindowOnDisconnect": false, "snapshotDir": "", "startWithWindows": false, "language": "auto" }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("campane-test-").FullName;
    private readonly FakeClock _clock = new() { UtcNow = new DateTimeOffset(2026, 11, 25, 1, 2, 3, TimeSpan.Zero) };

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void 既定値は仕様書の_JSON_と同じで_ファイルが無ければ既定値()
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(SpecDefaults), JsonNode.Parse(SettingsStore.Serialize(new Settings()))));
        var (settings, broken) = new SettingsStore(SettingsPath, _clock).Load();
        Assert.Equal(new Settings(), settings);
        Assert.Null(broken);
    }

    [Fact]
    public void 保存して読み直すと同じ値になる()
    {
        var store = new SettingsStore(SettingsPath, _clock);
        var s = new Settings { Port = 50000, LanEnabled = true, SnapshotDir = @"D:\写真", Window = new WindowSettings { X = -1500, Rotation = 270, Mirror = true, Borderless = true, Topmost = true } };
        store.Save(s);
        Assert.Equal(s, store.Load().Settings);
        Assert.Contains("写真", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Fact]
    public void 範囲の外と_null_は既定に直す()
    {
        File.WriteAllText(SettingsPath, """
            { "schemaVersion": 1, "port": 80, "adbPath": null, "language": "fr", "snapshotDir": null,
              "window": { "x": 10, "y": 20, "width": 50, "height": 99999, "rotation": 45, "mirror": true } }
            """);
        var (s, broken) = new SettingsStore(SettingsPath, _clock).Load();
        Assert.Null(broken);
        Assert.Equal((47817, "", "auto", ""), (s.Port, s.AdbPath, s.Language, s.SnapshotDir));
        Assert.Equal(new WindowSettings { X = 10, Y = 20, Mirror = true }, s.Window);

        File.WriteAllText(SettingsPath, """{ "schemaVersion": 1, "window": null }""");
        Assert.Equal(new WindowSettings(), new SettingsStore(SettingsPath, _clock).Load().Settings.Window);
    }

    [Theory]
    [InlineData("{ \"port\": ")]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("null")]
    public void 壊れた_JSON_と知らない版は既定値にし_元を_settings_broken_に残す(string text)
    {
        File.WriteAllText(SettingsPath, text);
        var (s, broken) = new SettingsStore(SettingsPath, _clock).Load();
        Assert.Equal(new Settings(), s);
        Assert.Equal(Path.Combine(_dir, $"settings.broken-{_clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}.json"), broken);
        Assert.Equal(text, File.ReadAllText(broken!));
        Assert.False(File.Exists(SettingsPath));
    }
}
