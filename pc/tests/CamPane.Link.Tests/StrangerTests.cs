// 認証の前の入口に、知らない相手が何をしても、PC のメモリ・ディスク・つなぎ口を使い切れない事と、その後もペアリング済みの端末が今までどおりつながる事を確かめる。
// 大きな枠・知らない枠の連続・だんまり・同じ相手からの多すぎる接続・でたらめな Hello と PairRequest。ログの全部の大きさの上限も見る。
// DeskSlate 40b8e0e の同じ名前の試験から写した。
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CamPane.Core;

namespace CamPane.Link.Tests;

public sealed class StrangerTests
{
    private static byte[] Header(MessageType type, uint length)
    {
        var h = new byte[5];
        h[0] = (byte)type;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(1), length);
        return h;
    }

    [Theory]
    [InlineData(64 * 1024, false)]
    [InlineData((64 * 1024) + 1, true)]
    [InlineData(4 * 1024 * 1024, true)]
    public async Task 認証の前は_64_KiB_を超える枠を_中身を待たずに閉じる(int length, bool closes)
    {
        await using var h = Harness.Start();
        await using var d = await h.ConnectAsync();
        await d.Stream.WriteAsync(Header(MessageType.Hello, (uint)length)); // 中身は送らない
        if (closes)
        {
            Assert.Null(await d.ReadAsync(3000));
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => d.ReadAsync(700)); // 続きを待っている
        }
    }

    [Fact]
    public async Task 知らない枠が続いたら閉じる_少しなら読み飛ばして_Hello_を受ける()
    {
        await using var h = Harness.Start();
        var token = h.AddDevice("dev-1");
        await using (var d = await h.ConnectAsync())
        {
            try
            {
                for (var i = 0; i < 20; i++)
                {
                    await d.SendAsync((MessageType)0xEE, [1, 2, 3]);
                }
            }
            catch (IOException)
            {
                // 送り切る前に閉じられた
            }

            Assert.Null(await d.ReadAsync(3000));
        }

        Assert.InRange(h.Logs.Count(l => l.Contains("0xEE", StringComparison.Ordinal)), 1, 8);
        await using var ok = await h.ConnectAsync();
        await ok.SendAsync((MessageType)0xEE, [1, 2, 3]);
        await ok.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await ok.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
    }

    [Fact]
    public async Task 知らない枠を少しずつ送っても_待つ時間は延びない()
    {
        await using var h = Harness.Start(options: new LinkOptions { FirstFrameTimeout = TimeSpan.FromMilliseconds(600) });
        await using var d = await h.ConnectAsync();
        var closed = d.ReadAsync(4000);
        for (var i = 0; i < 6 && !closed.IsCompleted; i++)
        {
            try
            {
                await d.SendAsync((MessageType)0xEE, []);
            }
            catch (IOException)
            {
                break; // もう閉じられている
            }

            await Task.Delay(300);
        }

        Assert.True(closed.IsCompleted); // 6 回 × 300 ms の間に、600 ms で閉じている(枠のたびに延びるなら、最後の枠から 600 ms)
        Assert.Null(await closed);
    }

    [Fact]
    public async Task 同じ相手からの接続は_8_本まで_1_本減れば次を受ける()
    {
        await using var h = Harness.Start(options: new LinkOptions { CountUsb = true });
        var token = h.AddDevice("dev-1");
        var silent = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, h.Server.Port);
                silent.Add(c);
            }

            await Task.Delay(300); // だんまりの 8 本を受け終わるまで
            using (var ninth = new TcpClient())
            {
                await ninth.ConnectAsync(IPAddress.Loopback, h.Server.Port);
                Assert.Equal(0, await ReadOneAsync(ninth)); // すぐ閉じる(TLS も始めない)
            }

            silent[0].Dispose();
            await Task.Delay(300);
            await using var d = await h.ConnectAsync();
            await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
            Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        }
        finally
        {
            silent.ForEach(c => c.Dispose());
        }
    }

    private static async Task<int> ReadOneAsync(TcpClient client)
    {
        using var limit = new CancellationTokenSource(3000);
        try
        {
            return await client.GetStream().ReadAsync(new byte[1], limit.Token);
        }
        catch (IOException)
        {
            return 0; // 切り方が RST でも同じ
        }
    }

    /// <summary>乱数の種は決めてある。1 本ごとに、でたらめな枠・でたらめな中身を送って切る。</summary>
    [Fact]
    public async Task でたらめな相手が続いても_台帳は変わらず_後の正しい端末はつながる()
    {
        string[] nasty = ["null", "-1", "2147483648", "1e999", "true", "\"\"", "\"\\u0000\\u001b[2J\"", "\"\\ud800\"", "\"" + new string('あ', 9000) + "\"", "[]", "{}", new string('[', 80) + new string(']', 80)];
        string[] hello = ["\"protocolVersion\":1", "\"app\":\"campane\"", "\"deviceId\":\"dev-1\"", $"\"token\":\"{Convert.ToBase64String(new byte[32])}\"", "\"deviceName\":\"x\"", "\"appVersion\":\"1\""];
        string[] pair = ["\"protocolVersion\":1", "\"deviceId\":\"dev-2\"", "\"deviceName\":\"x\"", $"\"clientNonce\":\"{Convert.ToBase64String(new byte[16])}\""];
        var (r, clock, prompts) = (new Random(7), new FakeClock(), new List<PairingPrompt>());
        await using var h = Harness.Start(clock: clock);
        var token = h.AddDevice("dev-1");
        using var window = h.Server.OpenPairing((p, _) =>
        {
            lock (prompts)
            {
                prompts.Add(p);
            }

            return Task.FromResult(false);
        });

        for (var i = 0; i < 120; i++)
        {
            clock.NowUs += 61_000_000; // 失敗が続いた相手を止める 60 秒を、毎回明けさせる(止めている間は中身まで届かない)
            await using var d = await h.ConnectAsync();
            try
            {
                switch (r.Next(4))
                {
                    case 0:
                        var noise = new byte[r.Next(1, 300)];
                        r.NextBytes(noise);
                        await d.Stream.WriteAsync(noise);
                        break;
                    case 1:
                        await d.SendAsync((MessageType)r.Next(256), Encoding.UTF8.GetBytes(nasty[r.Next(nasty.Length)]));
                        break;
                    default:
                        var isHello = r.Next(2) == 0;
                        var parts = (isHello ? hello : pair).ToArray();
                        var at = r.Next(parts.Length);
                        parts[at] = parts[at][..(parts[at].IndexOf(':', StringComparison.Ordinal) + 1)] + nasty[r.Next(nasty.Length)];
                        await d.SendAsync(isHello ? MessageType.Hello : MessageType.PairRequest, Encoding.UTF8.GetBytes("{" + string.Join(",", parts) + "}"));
                        while (await d.ReadAsync(3000) is { })
                        {
                            // 断りの返事を読み切る。向こうが閉じて終わる
                        }

                        break;
                }
            }
            catch (IOException)
            {
                // 送っている途中で閉じられた
            }
        }

        Assert.Equal(["dev-1"], h.Registry.Entries.Select(e => e.DeviceId));
        lock (prompts)
        {
            Assert.All(prompts, p => Assert.True(p.Code.Length == 6 && p.Code.All(char.IsAsciiDigit) && p.DeviceName.Length <= 64 && !p.DeviceName.Any(char.IsControl), $"{p.Code} {p.DeviceName.Length} 字"));
        }

        clock.NowUs += 61_000_000;
        await using var ok = await h.ConnectAsync();
        await ok.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await ok.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        Assert.DoesNotContain(h.Logs, l => l.Length > 400 || l.Any(char.IsControl)); // 相手の書いた長い字・制御文字をログに流し込まれない
    }

    [Fact]
    public void ログは_全部で_50_MB_まで_古い物から消す()
    {
        using var dir = new TempDir();
        var clock = new FakeClock { UtcNow = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero) };
        for (var i = 0; i < 12; i++)
        {
            var old = Path.Combine(dir.Path, string.Create(CultureInfo.InvariantCulture, $"campane-20261222-1{i:00}000000.log"));
            using (var file = File.Create(old))
            {
                file.SetLength(FileLog.MaxBytes);
            }

            File.SetLastWriteTimeUtc(old, new DateTime(2026, 12, 22, 1, i, 0, DateTimeKind.Utc));
        }

        var now = Path.Combine(dir.Path, "campane-20261223.log");
        File.WriteAllBytes(now, new byte[FileLog.MaxBytes]); // 次の 1 行で切り替わる
        new FileLog(dir.Path, clock).Write("新しい行");

        var left = Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(10, left.Count);
        Assert.Contains("campane-20261223.log", left);
        Assert.Single(left, n => n!.StartsWith("campane-20261223-", StringComparison.Ordinal)); // 切り替えたばかりの物は残る
        Assert.DoesNotContain("campane-20261222-100000000.log", left);
        Assert.Contains("campane-20261222-111000000.log", left);
        Assert.EndsWith("新しい行" + Environment.NewLine, File.ReadAllText(now), StringComparison.Ordinal);
    }

    [Fact]
    public void 小さいログは_毎日_1_つずつでも_14_日分残る()
    {
        using var dir = new TempDir();
        var clock = new FakeClock { UtcNow = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero) };
        for (var ago = 1; ago <= 20; ago++)
        {
            var day = clock.UtcNow.ToLocalTime().AddDays(-ago);
            var old = Path.Combine(dir.Path, string.Create(CultureInfo.InvariantCulture, $"campane-{day:yyyyMMdd}.log"));
            File.WriteAllText(old, "x");
            File.SetLastWriteTimeUtc(old, day.UtcDateTime);
        }

        new FileLog(dir.Path, clock).Write("今日の行");
        Assert.Equal(FileLog.KeepDays + 1, Directory.GetFiles(dir.Path).Length);
    }
}
