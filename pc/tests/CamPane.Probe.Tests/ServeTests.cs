// serve を別のプロセスで動かし(窓を出さない。一時の CAMPANE_DATA_DIR と空いているポート)、C# の偽の端末で通しを確かめる:
// ペアリング(標準入力の 6 桁)→ Hello → StreamConfig → 合成の白の H.264 を 6 枚 → STAT に数 → k・s・q で RequestKeyframe・Notice(stop)・Bye(shutdown)。
// 届いた枠はどれも PC から送ってよい type か確かめる(AC-5)。合成の映像は PlatformTests と同じ物(ffmpeg の color=white、64x64)。
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using CamPane.Core;

namespace CamPane.Probe.Tests;

public sealed class ServeTests
{
    private const string White = "AAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABBgX//3HcRem95tlIt5Ys2CDZI+7veDI2NCAtIGNvcmUgMTY1IHIzMjIzIDA0ODBjYjAgLSBILjI2NC9NUEVHLTQgQVZDIGNvZGVjIC0gQ29weWxlZnQgMjAwMy0yMDI1IC0gaHR0cDovL3d3dy52aWRlb2xhbi5vcmcveDI2NC5odG1sIC0gb3B0aW9uczogY2FiYWM9MCByZWY9MyBkZWJsb2NrPTE6MDowIGFuYWx5c2U9MHgxOjB4MTExIG1lPWhleCBzdWJtZT03IHBzeT0xIHBzeV9yZD0xLjAwOjAuMDAgbWl4ZWRfcmVmPTEgbWVfcmFuZ2U9MTYgY2hyb21hX21lPTEgdHJlbGxpcz0xIDh4OGRjdD0wIGNxbT0wIGRlYWR6b25lPTIxLDExIGZhc3RfcHNraXA9MSBjaHJvbWFfcXBfb2Zmc2V0PS0yIHRocmVhZHM9MiBsb29rYWhlYWRfdGhyZWFkcz0xIHNsaWNlZF90aHJlYWRzPTAgc2xpY2VzPTIgbnI9MCBkZWNpbWF0ZT0xIGludGVybGFjZWQ9MCBibHVyYXlfY29tcGF0PTAgY29uc3RyYWluZWRfaW50cmE9MCBiZnJhbWVzPTAgd2VpZ2h0cD0wIGtleWludD0zIGtleWludF9taW49MiBzY2VuZWN1dD0wIGludHJhX3JlZnJlc2g9MCByY19sb29rYWhlYWQ9MyByYz1jcmYgbWJ0cmVlPTEgY3JmPTIzLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAFliIQL8mKAAKnEnJyddddeAAABZRIiEC/JigACpxJycnXXXXgAAAABQZo4F+JgAAABQRJo4F+JgAAAAAFBmlQF+JgAAAFBEmlQF+JgAAAAAWdCwArZBCbARAAAAwAEAAADAPA8SJkgAAAAAWjLg8sgAAABZYiCA3yYoAAtHScnJ11114AAAAFlEiIIDfJigAC0dJycnXXXXgAAAAFBmjgV4mAAAAFBEmjgV4mAAAAAAUGaVAT4mAAAAUESaVAT4mA=";

    [Fact]
    public async Task serve_でペアリングし_映像を復号して数を出し_k_s_q_が端末に届く()
    {
        var dir = Directory.CreateTempSubdirectory("campane-serve-test-").FullName;
        var port = FreePort();
        using var serve = Serve.Start(dir, port);
        try
        {
            Assert.StartsWith($"READY port={port} ", await serve.WaitAsync("READY"), StringComparison.Ordinal);
            await serve.WaitAsync("PAIRING open");

            // ペアリング: PC が出した 6 桁を標準入力に返す
            const string deviceId = "6f1c2d4e-0000-4000-8000-0000000000aa";
            byte[] token;
            await using (var d = await Device.ConnectAsync(port))
            {
                var clientNonce = RandomNumberGenerator.GetBytes(16);
                await d.SendAsync(MessageType.PairRequest, Messages.ToJson(new PairRequestMsg(1, deviceId, "偽の端末", Convert.ToBase64String(clientNonce))));
                var challenge = Messages.FromJson<PairChallengeMsg>((await d.ReadAsync(MessageType.PairChallenge)).Payload.Span);
                var code = PairingCode.Compute(d.CertDer, deviceId, clientNonce, Convert.FromBase64String(challenge.ServerNonce));
                Assert.Equal($"PAIR-CODE {code} device=偽の端末", await serve.WaitAsync("PAIR-CODE"));
                serve.Type(code);
                token = Convert.FromBase64String(Messages.FromJson<PairAcceptMsg>((await d.ReadAsync(MessageType.PairAccept)).Payload.Span).Token);
                await serve.WaitAsync("PAIR-APPROVED");
            }

            await using var device = await Device.ConnectAsync(port);
            await device.SendAsync(MessageType.Hello, Messages.ToJson(new HelloMsg(1, Messages.App, deviceId, Convert.ToBase64String(token), "偽の端末", "0.0.1")));
            Assert.True(Messages.FromJson<HelloAckMsg>((await device.ReadAsync(MessageType.HelloAck)).Payload.Span).Ok);
            Assert.Equal("CONNECTED device=偽の端末 link=usb", await serve.WaitAsync("CONNECTED"));

            var stream = Convert.FromBase64String(White);
            var nals = AnnexB.Split(stream, out _);
            string ParameterSet(int type) => Convert.ToBase64String(stream.AsSpan(nals.First(n => n.Type == type).Offset + 4, nals.First(n => n.Type == type).Length - 4));
            await device.SendAsync(MessageType.StreamConfig, Messages.ToJson(new StreamConfigMsg(64, 64, 30, "baseline", ParameterSet(7), ParameterSet(8), "back", 90)));
            Assert.Equal("CONFIG width=64 height=64 fps=30 profile=baseline camera=back rotation=90", await serve.WaitAsync("CONFIG"));
            var units = Latency.AccessUnits(stream, nals);
            Assert.Equal(6, units.Count);
            for (var i = 0; i < units.Count; i++)
            {
                var unit = stream.AsSpan(units[i].Offset, units[i].Length);
                await device.SendAsync(MessageType.VideoFrame, Messages.VideoFrame((uint)i, units[i].Type == 5, 0, 0, unit));
            }

            var stat = await serve.WaitAsync("STAT", line => line.Contains(" decoded=6 ", StringComparison.Ordinal));
            Assert.Contains(" firstPictureAfter=1 ", stat, StringComparison.Ordinal);
            Assert.Contains(" errors=0 ", stat, StringComparison.Ordinal);
            Assert.Contains(" size=64x64", stat, StringComparison.Ordinal);

            serve.Type("k");
            await device.ReadAsync(MessageType.RequestKeyframe);
            Assert.Equal("SENT RequestKeyframe", await serve.WaitAsync("SENT"));
            serve.Type("s");
            Assert.Equal("""{"kind":"stop","value":null}""", Encoding.UTF8.GetString((await device.ReadAsync(MessageType.Notice)).Payload.Span));
            Assert.Equal("SENT Notice(stop)", await serve.WaitAsync("SENT"));
            serve.Type("q");
            Assert.Equal("shutdown", Messages.FromJson<ReasonMsg>((await device.ReadAsync(MessageType.Bye)).Payload.Span).Reason);
            await serve.WaitAsync("BYE");
            Assert.True(serve.Process.WaitForExit(10_000));
            Assert.Equal(0, serve.Process.ExitCode);
            Assert.True(device.SawStats);
            Assert.DoesNotContain(serve.Lines, l => l.Contains(Convert.ToBase64String(token), StringComparison.Ordinal));
        }
        finally
        {
            if (!serve.Process.HasExited)
            {
                serve.Process.Kill(entireProcessTree: true);
            }

            serve.Process.WaitForExit(10_000);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // 一時フォルダの掃除の失敗で、通ったテストを落とさない
            }
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>CamPane.Probe.exe serve を窓なしで動かし、標準出力の行を溜める。</summary>
    private sealed class Serve : IDisposable
    {
        private readonly BlockingCollection<string> _incoming = [];

        private Serve(Process process)
        {
            Process = process;
        }

        public Process Process { get; }

        public ConcurrentQueue<string> Lines { get; } = new();

        public static Serve Start(string dataDir, int port, [CallerFilePath] string here = "")
        {
            var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Debug" : "Release";
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "CamPane.Probe", "bin", config, "net10.0-windows", "win-x64", "CamPane.Probe.exe"));
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            foreach (var a in new[] { "serve", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--pair", "--seconds", "60" })
            {
                info.ArgumentList.Add(a);
            }

            info.Environment["CAMPANE_DATA_DIR"] = dataDir;
            var serve = new Serve(Process.Start(info)!);
            serve.Process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is { } line)
                {
                    serve.Lines.Enqueue(line);
                    serve._incoming.Add(line);
                }
            };
            serve.Process.BeginOutputReadLine();
            serve.Process.BeginErrorReadLine();
            return serve;
        }

        public void Type(string line)
        {
            Process.StandardInput.WriteLine(line);
            Process.StandardInput.Flush();
        }

        /// <summary>頭が prefix の行(と条件)が来るまで待つ。ログの行([log])は読み飛ばす。</summary>
        public Task<string> WaitAsync(string prefix, Func<string, bool>? also = null) => Task.Run(() =>
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                if (_incoming.TryTake(out var line, TimeSpan.FromMilliseconds(200)) && line.StartsWith(prefix, StringComparison.Ordinal) && (also?.Invoke(line) ?? true))
                {
                    return line;
                }
            }

            throw new Xunit.Sdk.XunitException($"{prefix} の行が来なかった。来た行:\n{string.Join("\n", Lines)}");
        });

        public void Dispose() => Process.Dispose();
    }

    /// <summary>TLS でつなぐ偽の端末。受けた枠を溜め、Ping には Pong を返し、どの枠も PC から送ってよい type か確かめる(AC-5)。</summary>
    private sealed class Device : IAsyncDisposable
    {
        private readonly TcpClient _client;
        private readonly SslStream _stream;
        private readonly SemaphoreSlim _write = new(1, 1);
        private readonly Channel<Frame> _frames = Channel.CreateUnbounded<Frame>();
        private readonly Task _reader;

        private Device(TcpClient client, SslStream stream, byte[] certDer)
        {
            _client = client;
            _stream = stream;
            CertDer = certDer;
            _reader = ReadLoopAsync();
        }

        public byte[] CertDer { get; }

        public bool SawStats { get; private set; }

        public static async Task<Device> ConnectAsync(int port)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            byte[]? der = null;
            var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    der = cert!.GetRawCertData();
                    return true;
                },
            });
            return new Device(client, ssl, der!);
        }

        public async Task SendAsync(MessageType type, byte[] payload)
        {
            await _write.WaitAsync();
            try
            {
                await FrameCodec.WriteAsync(_stream, (byte)type, payload, CancellationToken.None);
            }
            finally
            {
                _write.Release();
            }
        }

        /// <summary>expected の枠が来るまで待つ(Ping・Stats は読み飛ばす)。</summary>
        public async Task<Frame> ReadAsync(MessageType expected)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var f = await _frames.Reader.ReadAsync(cts.Token);
                if (f.Type == (byte)expected)
                {
                    return f;
                }

                Assert.True(f.Type is (byte)MessageType.Ping or (byte)MessageType.Stats, $"{expected} を待っていて 0x{f.Type:X2} が来た");
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (await FrameCodec.ReadAsync(_stream, CancellationToken.None) is { } f)
                {
                    Assert.True(Messages.PcMaySend((MessageType)f.Type, f.Payload.Span), $"PC から 0x{f.Type:X2} が届いた");
                    if (f.Type == (byte)MessageType.Ping)
                    {
                        await SendAsync(MessageType.Pong, Messages.Pong(Messages.ParsePing(f.Payload.Span), 0));
                    }

                    SawStats |= f.Type == (byte)MessageType.Stats;
                    _frames.Writer.TryWrite(f);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 閉じた
            }
            finally
            {
                _frames.Writer.TryComplete();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stream.DisposeAsync();
            _client.Dispose();
            await _reader;
        }
    }
}
