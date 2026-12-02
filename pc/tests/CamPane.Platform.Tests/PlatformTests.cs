// Platform を確かめる: 本物の Media Foundation のデコーダーで合成の H.264 を受け手ごと通す(白は白・赤は赤、1 枚目から出る)、
// NV12 → BGRA、撮る(PNG)、トレイの絵(形でも分かれる)、自動起動の書き込み(偽物)、多重起動の防止。カメラで撮った映像は使わない。
using System.Drawing;
using CamPane.Core;
using Xunit.Abstractions;

namespace CamPane.Platform.Tests;

public class DecoderTests(ITestOutputHelper output)
{
    // ffmpeg の lavfi の color(白・赤)を libx264 で 64x64・6 枚(Baseline、1 枚 2 スライス、3 枚ごとに IDR、毎回 SPS・PPS)にした Annex B。
    // ffmpeg -f lavfi -i color=c=white:s=64x64:r=30 -frames:v 6 -c:v libx264 -profile:v baseline -pix_fmt yuv420p -g 3 -bf 0
    //        -x264-params slices=2:repeat-headers=1:keyint=3:min-keyint=3:scenecut=0 -f h264 white.h264
    private const string White = "AAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABBgX//3HcRem95tlIt5Ys2CDZI+7veDI2NCAtIGNvcmUgMTY1IHIzMjIzIDA0ODBjYjAgLSBILjI2NC9NUEVHLTQgQVZDIGNvZGVjIC0gQ29weWxlZnQgMjAwMy0yMDI1IC0gaHR0cDovL3d3dy52aWRlb2xhbi5vcmcveDI2NC5odG1sIC0gb3B0aW9uczogY2FiYWM9MCByZWY9MyBkZWJsb2NrPTE6MDowIGFuYWx5c2U9MHgxOjB4MTExIG1lPWhleCBzdWJtZT03IHBzeT0xIHBzeV9yZD0xLjAwOjAuMDAgbWl4ZWRfcmVmPTEgbWVfcmFuZ2U9MTYgY2hyb21hX21lPTEgdHJlbGxpcz0xIDh4OGRjdD0wIGNxbT0wIGRlYWR6b25lPTIxLDExIGZhc3RfcHNraXA9MSBjaHJvbWFfcXBfb2Zmc2V0PS0yIHRocmVhZHM9MiBsb29rYWhlYWRfdGhyZWFkcz0xIHNsaWNlZF90aHJlYWRzPTAgc2xpY2VzPTIgbnI9MCBkZWNpbWF0ZT0xIGludGVybGFjZWQ9MCBibHVyYXlfY29tcGF0PTAgY29uc3RyYWluZWRfaW50cmE9MCBiZnJhbWVzPTAgd2VpZ2h0cD0wIGtleWludD0zIGtleWludF9taW49MiBzY2VuZWN1dD0wIGludHJhX3JlZnJlc2g9MCByY19sb29rYWhlYWQ9MyByYz1jcmYgbWJ0cmVlPTEgY3JmPTIzLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAFliIQL8mKAAKnEnJyddddeAAABZRIiEC/JigACpxJycnXXXXgAAAABQZo4F+JgAAABQRJo4F+JgAAAAAFBmlQF+JgAAAFBEmlQF+JgAAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABZYiCA3yYoAAtHScnJ11114AAAAFlEiIIDfJigAC0dJycnXXXXgAAAAFBmjgV4mAAAAFBEmjgV4mAAAAAAUGaVAT4mAAAAUESaVAT4mA=";
    private const string Red = "AAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABBgX//3HcRem95tlIt5Ys2CDZI+7veDI2NCAtIGNvcmUgMTY1IHIzMjIzIDA0ODBjYjAgLSBILjI2NC9NUEVHLTQgQVZDIGNvZGVjIC0gQ29weWxlZnQgMjAwMy0yMDI1IC0gaHR0cDovL3d3dy52aWRlb2xhbi5vcmcveDI2NC5odG1sIC0gb3B0aW9uczogY2FiYWM9MCByZWY9MyBkZWJsb2NrPTE6MDowIGFuYWx5c2U9MHgxOjB4MTExIG1lPWhleCBzdWJtZT03IHBzeT0xIHBzeV9yZD0xLjAwOjAuMDAgbWl4ZWRfcmVmPTEgbWVfcmFuZ2U9MTYgY2hyb21hX21lPTEgdHJlbGxpcz0xIDh4OGRjdD0wIGNxbT0wIGRlYWR6b25lPTIxLDExIGZhc3RfcHNraXA9MSBjaHJvbWFfcXBfb2Zmc2V0PS0yIHRocmVhZHM9MiBsb29rYWhlYWRfdGhyZWFkcz0xIHNsaWNlZF90aHJlYWRzPTAgc2xpY2VzPTIgbnI9MCBkZWNpbWF0ZT0xIGludGVybGFjZWQ9MCBibHVyYXlfY29tcGF0PTAgY29uc3RyYWluZWRfaW50cmE9MCBiZnJhbWVzPTAgd2VpZ2h0cD0wIGtleWludD0zIGtleWludF9taW49MiBzY2VuZWN1dD0wIGludHJhX3JlZnJlc2g9MCByY19sb29rYWhlYWQ9MyByYz1jcmYgbWJ0cmVlPTEgY3JmPTIzLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAFliIQL8RigACRzHAAEQ2OAAJrUnJyddddeAAABZRIiEC/EYoAAkcxwABENjgACa1JycnXXXXgAAAABQZo4F+JgAAABQRJo4F+JgAAAAAFBmlQF+JgAAAFBEmlQF+JgAAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABZYiCA3xGKAAJZ8cAARUY4AAoUScnJ11114AAAAFlEiIIDfEYoAAlnxwABFRjgAChRJycnXXXXgAAAAFBmjgV4mAAAAFBEmjgV4mAAAAAAUGaVAT4mAAAAUESaVAT4mA=";

    private sealed class Clock : IClock
    {
        public long NowUs { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    /// <summary>NAL を 1 枚の絵ごと(SPS・PPS・SEI は次の絵の側、2 スライスは 1 つ)にまとめる。first_mb_in_slice が 0 のスライスで新しい絵。</summary>
    internal static List<(byte[] Data, bool Key)> AccessUnits(byte[] stream)
    {
        var units = new List<(byte[], bool)>();
        var current = new List<byte>();
        var key = false;
        var hasSlice = false;
        foreach (var nal in AnnexB.Split(stream, out _))
        {
            var header = stream.AsSpan(nal.Offset, nal.Length).IndexOf((byte)1) + 1;
            var newPicture = nal.IsSlice && (stream[nal.Offset + header + 1] & 0x80) != 0;
            if (hasSlice && (!nal.IsSlice || newPicture))
            {
                units.Add(([.. current], key));
                (current, key, hasSlice) = ([], false, false);
            }

            current.AddRange(stream.AsSpan(nal.Offset, nal.Length));
            key |= nal.Type == 5;
            hasSlice |= nal.IsSlice;
        }

        units.Add(([.. current], key));
        return units;
    }

    /// <summary>ビットを 1 つずつ書く(テストの映像を手で組むため)。</summary>
    private sealed class Bits
    {
        private readonly List<byte> _bytes = [];
        private int _count;

        public Bits U(uint value, int n)
        {
            for (var i = n - 1; i >= 0; i--, _count++)
            {
                if ((_count & 7) == 0)
                {
                    _bytes.Add(0);
                }

                _bytes[^1] |= (byte)(((value >> i) & 1) << (7 - (_count & 7)));
            }

            return this;
        }

        public Bits Ue(uint value)
        {
            var code = value + 1;
            var length = 32 - System.Numerics.BitOperations.LeadingZeroCount(code);
            return U(0, length - 1).U(code, length);
        }

        public Bits Align()
        {
            while ((_count & 7) != 0)
            {
                U(0, 1);
            }

            return this;
        }

        public Bits Raw(byte value, int n)
        {
            for (var i = 0; i < n; i++)
            {
                U(value, 8);
            }

            return this;
        }

        /// <summary>rbsp_trailing_bits を付け、エミュレーション防止をして、開始コードと NAL ヘッダーを前に付ける。</summary>
        public byte[] Nal(byte header) => [0, 0, 0, 1, header, .. Sps.Escape([.. U(1, 1).Align()._bytes])];
    }

    /// <summary>
    /// dtab のエンコーダーと同じ形(Constrained Baseline、pic_order_cnt_type 0、max_num_ref_frames 1、VUI 無し)の 64x64 の白を手で組む:
    /// 1 枚目は I_PCM の IDR(SPS・PPS つき)、2〜6 枚目は全部 P_Skip。x264 と Media Foundation のエンコーダーは pic_order_cnt_type 2 で、この形にならない。
    /// </summary>
    internal static List<(byte[] Data, bool Key)> DtabShaped(out byte[] sps, out byte[] pps)
    {
        sps = new Bits().U(66, 8).U(0xE0, 8).U(30, 8).Ue(0).Ue(0).Ue(0).Ue(2).Ue(1).U(0, 1).Ue(3).Ue(3).U(1, 1).U(1, 1).U(0, 1).U(0, 1).Nal(0x67);
        pps = new Bits().Ue(0).Ue(0).U(0, 1).U(0, 1).Ue(0).Ue(0).Ue(0).U(0, 1).U(0, 2).Ue(1).Ue(1).Ue(1).U(1, 1).U(0, 1).U(0, 1).Nal(0x68);
        var idr = new Bits().Ue(0).Ue(7).Ue(0).U(0, 4).Ue(0).U(0, 6).U(0, 1).U(0, 1).Ue(1).Ue(1); // se(0) は ue(0) と同じ 1 ビット。deblocking は 1 = 使わない
        for (var mb = 0; mb < 16; mb++)
        {
            idr.Ue(25).Align().Raw(235, 256).Raw(128, 128); // I_PCM: 輝度 256、色差 64 + 64
        }

        List<(byte[], bool)> units = [([.. sps, .. pps, .. idr.Nal(0x65)], true)];
        for (uint n = 1; n < 6; n++)
        {
            units.Add((new Bits().Ue(0).Ue(5).Ue(0).U(n, 4).U(2 * n, 6).U(0, 1).U(0, 1).U(0, 1).Ue(1).Ue(1).Ue(16).Nal(0x41), false));
        }

        return units;
    }

    [Fact]
    public void dtab_の形の流れは_書き足しなしだと本物のデコーダーが溜める()
    {
        var units = DtabShaped(out var sps, out _);
        var info = Sps.Parse(sps.AsSpan(4));
        Assert.Equal((66, 0, 1, false), (info.ProfileIdc, info.PicOrderCntType, info.MaxNumRefFrames, info.Vui));
        using var decoder = MfH264Decoder.Create(_ => { });
        var outAt = new List<int>();
        for (var i = 0; i < units.Count; i++)
        {
            decoder.Decode(units[i].Data, i * 33_333, (_, _) => outAt.Add(i + 1));
        }

        // §8.2 の (c) と同じく、VUI の無い SPS では Microsoft のデコーダーが並べ替えの最悪に備えて溜める(書き足しの意味の確かめ)
        output.WriteLine($"dtab の形・書き足しなし: 6 枚を入れて出たのは {outAt.Count} 枚(入れた数 {string.Join(",", outAt)})");
        Assert.True(outAt.Count < units.Count);
    }

    [Theory]
    [InlineData("white", 255, 255, 255)]
    [InlineData("red", 0, 0, 255)]
    [InlineData("dtab", 255, 255, 255)] // dtab と同じ VUI の無い SPS を、受け手が StreamConfig と帯域内の両方で書き足す
    public async Task 本物のデコーダーで受け手ごと通すと_6_枚が_1_枚目から出て_色が合う(string name, int b, int g, int r)
    {
        var stream = name == "dtab" ? [.. DtabShaped(out _, out _).SelectMany(u => u.Data)] : Convert.FromBase64String(name == "white" ? White : Red);

        var units = AccessUnits(stream);
        Assert.Equal(6, units.Count);
        Assert.Equal(name == "dtab" ? [true, false, false, false, false, false] : [true, false, false, true, false, false], units.Select(u => u.Key));

        var nals = AnnexB.Split(stream, out _);
        string Base64Of(int type) => Convert.ToBase64String(stream.AsSpan(nals.First(n => n.Type == type).Offset + 4, nals.First(n => n.Type == type).Length - 4));
        var sent = new List<MessageType>();
        var logs = new List<string>();
        var clock = new Clock();
        using var receiver = new StreamReceiver((t, _, _) =>
        {
            sent.Add(t);
            return ValueTask.CompletedTask;
        }, () => MfH264Decoder.Create(logs.Add), clock, () => 0, logs.Add);
        var pictures = new List<(int AfterFrames, FrameLayout Layout, byte[] Bgra)>();
        var fed = 0;
        receiver.Sink = (nv12, layout, _) =>
        {
            var bgra = new byte[layout.VisibleWidth * layout.VisibleHeight * 4];
            Nv12.ToBgra(nv12, layout, bgra);
            pictures.Add((fed, layout, bgra));
        };

        var config = new StreamConfigMsg(64, 64, 30, "baseline", Base64Of(7), Base64Of(8), "back", 0);
        Assert.Null(await receiver.OnFrameAsync(new Frame((byte)MessageType.StreamConfig, Messages.ToJson(config)), default));
        for (var i = 0; i < units.Count; i++)
        {
            fed = i + 1;
            clock.NowUs = i * 33_333;
            await receiver.OnFrameAsync(new Frame((byte)MessageType.VideoFrame, Messages.VideoFrame((uint)i, units[i].Key, i * 33_333, i * 33_333, units[i].Data)), default);
        }

        var second = receiver.TakeSecond();
        output.WriteLine($"{name}: 復号 {second.Decoded} 枚、最初の絵は {second.FirstPictureAfter} 枚目を入れた所、絵ごとの入れた数 {string.Join(",", pictures.Select(p => p.AfterFrames))}");
        output.WriteLine(string.Join("\n", logs));
        Assert.Equal(6, second.Decoded);
        Assert.Equal(1, second.FirstPictureAfter); // SPS に並べ替えなし(x264 は書いてある)と低遅延で、溜めずに出る
        Assert.Equal(Enumerable.Range(1, 6), pictures.Select(p => p.AfterFrames));
        Assert.Empty(sent); // エラーも RequestKeyframe も無い
        var (_, last, pixels) = pictures[^1];
        Assert.Equal((64, 64), (last.VisibleWidth, last.VisibleHeight));
        for (var i = 0; i < pixels.Length; i += 4 * 37)
        {
            Assert.InRange(pixels[i], b - 12, b + 12);
            Assert.InRange(pixels[i + 1], g - 12, g + 12);
            Assert.InRange(pixels[i + 2], r - 12, r + 12);
            Assert.Equal(255, pixels[i + 3]);
        }
    }

    [Fact]
    public void 本物のデコーダーは名前を持ち_捨てた後は使えない()
    {
        var decoder = MfH264Decoder.Create(_ => { });
        Assert.Contains("H264", decoder.Name.Replace(".", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        decoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoder.Decode([0, 0, 1, 0x67], 0, (_, _) => { }));
    }
}

public class Nv12Tests
{
    [Theory]
    [InlineData(235, 128, 128, 255, 255, 255)] // 白
    [InlineData(16, 128, 128, 0, 0, 0)]        // 黒
    [InlineData(81, 90, 240, 0, 0, 255)]       // 赤(BT.601)。B・G・R の順
    public void NV12_の_1_色を_BGRA_に直す(byte y, byte u, byte v, byte b, byte g, byte r)
    {
        byte[] nv12 = [y, y, y, y, u, v];
        var bgra = new byte[2 * 2 * 4];
        Nv12.ToBgra(nv12, new FrameLayout(2, 2, 2, 0, 0, 2, 2), bgra);
        Assert.Equal([b, g, r, 255, b, g, r, 255, b, g, r, 255, b, g, r, 255], bgra);
    }

    [Fact]
    public void ストライドの余白と_見せる範囲のずれを踏まえて写す()
    {
        // 符号化の大きさ 4x2、ストライド 6(右に余白 2)。見せる範囲は右半分の 2x2(白)。余白には赤になる値を入れておく
        byte[] nv12 =
        [
            16, 16, 235, 235, 81, 81,
            16, 16, 235, 235, 81, 81,
            128, 128, 128, 128, 90, 240,
        ];
        var bgra = new byte[2 * 2 * 4];
        Nv12.ToBgra(nv12, new FrameLayout(4, 2, 6, 2, 0, 2, 2), bgra);
        Assert.All(bgra, value => Assert.Equal(255, value));
    }
}

public sealed class PartsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("campane-platform-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void 撮ると_PNG_を名前の決まりで書き_同じ秒なら番号を足す()
    {
        var bgra = new byte[3 * 2 * 4];
        bgra[0] = 255; // 左上は青
        bgra[3] = 255;
        for (var i = 4; i < bgra.Length; i += 4)
        {
            bgra[i + 2] = 255; // 残りは赤
            bgra[i + 3] = 255;
        }

        var now = new DateTime(2026, 11, 25, 9, 8, 7);
        var first = Snapshot.Save(bgra, 3, 2, Path.Combine(_dir, "撮った"), now);
        var second = Snapshot.Save(bgra, 3, 2, Path.Combine(_dir, "撮った"), now);
        Assert.Equal("CamPane_20261125_090807.png", Path.GetFileName(first));
        Assert.Equal("CamPane_20261125_090807_2.png", Path.GetFileName(second));
        using var png = new Bitmap(first);
        Assert.Equal((3, 2), (png.Width, png.Height));
        Assert.Equal(Color.FromArgb(255, 0, 0, 255), png.GetPixel(0, 0));
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), png.GetPixel(2, 1));
        Assert.EndsWith(Path.Combine("Pictures", "CamPane"), Snapshot.DirectoryFor(""), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(@"D:\x", Snapshot.DirectoryFor(@"D:\x"));
    }

    [Fact]
    public void 書けない保存先は例外()
    {
        var file = Path.Combine(_dir, "file");
        File.WriteAllText(file, "x");
        Assert.ThrowsAny<IOException>(() => Snapshot.Save(new byte[4], 1, 1, file, DateTime.Now));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void トレイの絵は形でも分かれる_待機は輪郭_接続中はレンズに点_映しているは塗り_問題ありは右下に三角(int size)
    {
        using var waiting = TrayIcons.Draw(TrayState.Waiting, size).ToBitmap();
        using var connected = TrayIcons.Draw(TrayState.Connected, size).ToBitmap();
        using var showing = TrayIcons.Draw(TrayState.Showing, size).ToBitmap();
        using var problem = TrayIcons.Draw(TrayState.Problem, size).ToBitmap();
        var (lx, ly) = ((int)(size * TrayIcons.LensX / 16), (int)(size * TrayIcons.LensY / 16));
        Assert.True(waiting.GetPixel(lx, ly).A == 0 && connected.GetPixel(lx, ly).A > 200 && showing.GetPixel(lx, ly).A > 200, "レンズの真ん中");
        var (bx, by) = (size * 3 / 16, size * 11 / 16); // 本体の左下の内側
        Assert.True(showing.GetPixel(bx, by).A > 200 && connected.GetPixel(bx, by).A == 0 && waiting.GetPixel(bx, by).A == 0, "本体の中");
        Assert.True(problem.GetPixel(size * 11 / 16, size - 1).A > 200 && waiting.GetPixel(size * 11 / 16, size - 1).A == 0, "右下の三角");
        Assert.Equal(4, new[] { waiting, connected, showing, problem }.Select(b => b.GetPixel(size / 16, size * 8 / 16)).Where(p => p.A > 100).Select(p => p.ToArgb()).Distinct().Count());
    }

    private sealed class FakeRunKey : IRunKey
    {
        public string? Value { get; private set; }

        public int Sets { get; private set; }

        public string? Get() => Value;

        public void Set(string command)
        {
            Value = command;
            Sets++;
        }

        public void Delete() => Value = null;
    }

    [Fact]
    public void 自動起動は真なら_exe_と_tray_を_1_回だけ書き_偽なら消す()
    {
        var key = new FakeRunKey();
        StartupRegistration.Apply(key, true, @"C:\x\CamPane.App.exe");
        StartupRegistration.Apply(key, true, @"C:\x\CamPane.App.exe");
        Assert.Equal(("\"C:\\x\\CamPane.App.exe\" --tray", 1), (key.Value, key.Sets));
        StartupRegistration.Apply(key, false, @"C:\x\CamPane.App.exe");
        Assert.Null(key.Value);
    }

    [Fact]
    public void 多重起動は_2_つ目が持ち主になれず_1_つ目に合図が届く()
    {
        var name = @"Local\CamPane-test-" + Guid.NewGuid().ToString("N");
        using var signaled = new ManualResetEventSlim();
        var first = SingleInstance.TryAcquire(name, signaled.Set);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(name, () => { }));
        Assert.True(signaled.Wait(TimeSpan.FromSeconds(5)));
        first.Dispose();
        var third = SingleInstance.TryAcquire(name, () => { });
        Assert.NotNull(third);
        third.Dispose();
        Assert.Contains("CamPane-", SingleInstance.DefaultName, StringComparison.Ordinal);
    }
}
