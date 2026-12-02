// serve: 窓を出さない受け口(契約の PC 担当)。App と同じ部品(Link・Core の受け手・Platform のデコーダー)で 127.0.0.1 だけで待ち、受けた映像を復号して数だけを出す。
// 標準入力: 6 桁(--pair の照合)、k = RequestKeyframe、s = Notice(stop)、q = 終わる。標準出力は UTF-8 の 1 行ずつで、頭の語(READY・STAT など)で種類が分かる。
// 絵を保存しない・画面に出さない。adb を呼ばない(reverse は呼ぶ側が張る)。置き場は CAMPANE_DATA_DIR で切り替えられる。
using System.Globalization;
using System.IO;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;

namespace CamPane.Probe;

internal static class ServeCommand
{
    private const string Usage = "serve [--port <1024〜65535>] [--pair] [--seconds <N>]";

    private sealed record Options(int Port, bool Pair, int Seconds);

    private static readonly Lock OutLock = new();

    internal static int Run(string[] args)
    {
        var options = Parse(args);
        if (options is null)
        {
            Console.WriteLine($"使い方: CamPane.Probe.exe {Usage}");
            return 2;
        }

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        return RunAsync(options).GetAwaiter().GetResult();
    }

    private static Options? Parse(string[] args)
    {
        var port = Settings.DefaultPort;
        var seconds = 0;
        var pair = false;
        for (var i = 0; i < args.Length; i++)
        {
            int? NextInt() => i + 1 < args.Length && int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
            switch (args[i])
            {
                case "--port": port = NextInt() ?? -1; if (port is < 1024 or > 65535) { return null; } break;
                case "--seconds": seconds = NextInt() ?? -1; if (seconds < 0) { return null; } break;
                case "--pair": pair = true; break;
                default: return null;
            }
        }

        return new Options(port, pair, seconds);
    }

    private static void Out(string line)
    {
        lock (OutLock)
        {
            Console.WriteLine(line);
            Console.Out.Flush();
        }
    }

    private static string Ms(LatencySummary s) => s.Count == 0 ? "-" : (s.P50Us / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);

    private static async Task<int> RunAsync(Options o)
    {
        var clock = SystemClock.Instance;
        var paths = DataPaths.Resolve();
        var log = new FileLog(paths.LogDir, clock);
        log.Written += line => Out("[log] " + line);
        log.DeleteOld();

        var (identity, created, _) = Identity.LoadOrCreate(paths.Identity, clock);
        using var identityLifetime = identity;
        var (entries, _) = DeviceStore.Load(paths.Devices, clock);
        var registry = new DeviceRegistry(created ? [] : entries);
        var saveLock = new Lock();
        void Save()
        {
            lock (saveLock)
            {
                DeviceStore.Save(paths.Devices, registry.Entries);
            }
        }

        if (created)
        {
            Save(); // 鍵を作り直したので台帳を空にする
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        StreamReceiver? current = null;
        TaskCompletionSource<string>? pendingCode = null;

        async Task OnSessionAsync(LinkSession session, CancellationToken ct)
        {
            Out($"CONNECTED device={session.DeviceName} link={(session.IsUsb ? "usb" : "lan")}");
            using var receiver = new StreamReceiver((t, p, c) => session.SendAsync(t, p, c), () => MfH264Decoder.Create(log.Write), clock,
                () => session.Latency.OffsetUs, log.Write);
            receiver.ConfigReceived += c =>
                Out($"CONFIG width={c.Width} height={c.Height} fps={c.Fps} profile={c.Profile} camera={c.Camera} rotation={c.RotationDegrees}");
            receiver.DecodeFailed += () => Out("DECODE-FAILED sent=Notice(stop)");
            receiver.Sink = (_, _, timing) => receiver.MarkShown(timing); // 窓が無いので、復号できた時を「出した」と数える
            Volatile.Write(ref current, receiver);
            var stats = StatsLoopAsync(receiver, ct);
            try
            {
                await foreach (var f in session.Incoming.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    if (await receiver.OnFrameAsync(f, ct).ConfigureAwait(false) is { } reason)
                    {
                        Out($"CLOSE reason={reason}");
                        await session.CloseAsync(reason).ConfigureAwait(false);
                        break;
                    }
                }
            }
            finally
            {
                Volatile.Write(ref current, null);
                await stats.ConfigureAwait(false);
                Out("DISCONNECTED");
            }
        }

        async Task StatsLoopAsync(StreamReceiver receiver, CancellationToken ct)
        {
            var sec = 0;
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                    var s = await receiver.SendStatsAsync(ct).ConfigureAwait(false);
                    sec++;
                    Out(string.Create(CultureInfo.InvariantCulture,
                        $"STAT sec={sec} decoded={s.TotalDecoded} fps={s.Decoded} firstPictureAfter={(s.FirstPictureAfter is { } n ? n.ToString(CultureInfo.InvariantCulture) : "-")} latencyP50Ms={Ms(s.DecodeLatency)} dropped={s.Dropped} errors={s.DecoderErrors} size={s.Width}x{s.Height}"));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // セッションが終わった
            }
        }

        var server = new LinkServer(new LinkOptions { Port = o.Port, LanEnabled = false, AppVersion = typeof(ServeCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" },
            identity, registry, Save, new AuthThrottle(clock), clock, log.Write, OnSessionAsync);
        try
        {
            server.Start();
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            Out($"ERROR port={o.Port} {ex.SocketErrorCode}");
            await server.DisposeAsync().ConfigureAwait(false);
            return 1;
        }

        Out($"READY port={server.Port} dataDir={paths.DataDir} devices={registry.Entries.Count} fingerprint={identity.Fingerprint[..16]}");
        IDisposable? pairing = null;
        if (o.Pair)
        {
            pairing = server.OpenPairing(async (prompt, ct) =>
            {
                var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref pendingCode, code);
                Out($"PAIR-CODE {prompt.Code} device={prompt.DeviceName}");
                try
                {
                    var typed = await code.Task.WaitAsync(ct).ConfigureAwait(false);
                    var ok = typed == prompt.Code;
                    Out(ok ? "PAIR-APPROVED" : "PAIR-DENIED reason=code-mismatch");
                    return ok;
                }
                catch (OperationCanceledException)
                {
                    Out("PAIR-DENIED reason=closed");
                    return false;
                }
                finally
                {
                    Volatile.Write(ref pendingCode, null);
                }
            });
            Out($"PAIRING open seconds={(int)LinkServer.PairingWindowLength.TotalSeconds}");
        }

        // 標準入力は 1 本のスレッドだけで読む。EOF でも終わらない(背景で動かすと標準入力が無いことがある)
        var input = new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line)
            {
                var text = line.Trim();
                if (text.Length == 6 && text.All(char.IsAsciiDigit))
                {
                    if (Volatile.Read(ref pendingCode) is { } code)
                    {
                        code.TrySetResult(text);
                    }
                    else
                    {
                        Out("PAIR-IGNORED reason=no-request");
                    }

                    continue;
                }

                switch (text)
                {
                    case "q":
                        stop.Cancel();
                        return;
                    case "k":
                        _ = SendAsync(async r => Out(await r.RequestKeyframeAsync(stop.Token).ConfigureAwait(false) ? "SENT RequestKeyframe" : "SKIP RequestKeyframe"));
                        break;
                    case "s":
                        _ = SendAsync(async r =>
                        {
                            await r.StopAsync(stop.Token).ConfigureAwait(false);
                            Out("SENT Notice(stop)");
                        });
                        break;
                    case "":
                        break;
                    default:
                        Out("UNKNOWN 使えるのは k / s / q と 6 桁");
                        break;
                }
            }
        })
        { IsBackground = true, Name = "stdin" };
        input.Start();

        async Task SendAsync(Func<StreamReceiver, Task> action)
        {
            if (Volatile.Read(ref current) is not { } r)
            {
                Out("SKIP no-session");
                return;
            }

            try
            {
                await action(r).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                Out($"SKIP {ex.GetType().Name}");
            }
        }

        try
        {
            await Task.Delay(o.Seconds > 0 ? TimeSpan.FromSeconds(o.Seconds) : Timeout.InfiniteTimeSpan, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // q か Ctrl+C
        }

        pairing?.Dispose();
        await server.DisposeAsync().ConfigureAwait(false); // つないでいれば Bye(shutdown)
        Out("BYE");
        return 0;
    }
}
