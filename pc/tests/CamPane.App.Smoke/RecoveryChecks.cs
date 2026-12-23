// 使えなかった物が後から使えるようになった時の確かめ: adb・待ち受けのポート・台帳の保存・スリープからの復帰。
// それぞれ自分の AppHost を作る(偽の口だけ)。やり直しの間隔は RetryEvery を短くして待つ。形は DeskSlate 40b8e0e の Smoke にならった。
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using CamPane.App;
using CamPane.Core;
using CamPane.Link;

namespace CamPane.App.Smoke;

internal static partial class Program
{
    private static void CheckRecovery(DataPaths paths)
    {
        var every = AppHost.RetryEvery;
        AppHost.RetryEvery = TimeSpan.FromMilliseconds(100);
        try
        {
            CheckAdbFoundLater(paths);
            CheckPortFreedLater(paths);
            CheckResume(paths);
            CheckUnpairUnsaved(paths);
        }
        finally
        {
            AppHost.RetryEvery = every;
        }
    }

    /// <summary>設定を書いて AppHost を作り、確かめて、閉じる。</summary>
    private static void WithHost(DataPaths paths, object settings, FakeAdb adb, FakeResume resume, Action<AppHost, ConcurrentQueue<string>> check)
    {
        File.WriteAllText(paths.Settings, JsonSerializer.Serialize(settings));
        var host = new AppHost(new FakeRunKey(), adb, null, new FakeDecoders().Create, resume.Watch);
        var lines = new ConcurrentQueue<string>();
        host.Log.Written += lines.Enqueue;
        try
        {
            check(host, lines);
        }
        finally
        {
            Check(host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(30)), "確かめの AppHost を 30 秒以内に閉じる");
            Check(resume.Live == 0, "閉じたら、復帰の知らせを外す");
        }
    }

    private static string FakeAdbFile(DataPaths paths)
    {
        var file = Path.Combine(Path.GetDirectoryName(paths.Settings)!, "adb.exe");
        File.WriteAllText(file, "");
        return file;
    }

    private static void CheckAdbFoundLater(DataPaths paths)
    {
        var adb = new FakeAdb();
        WithHost(paths, new { schemaVersion = 1, port = FreePort(), adbPath = FakeAdbFile(paths) }, adb, new FakeResume(), (host, lines) =>
        {
            Check(WaitFor(() => host.AdbMissing), "adb が使えない間は「見つからない」");
            Thread.Sleep(500); // 何回かやり直す
            Check(lines.Count(l => l.Contains("adb が見つからない", StringComparison.Ordinal)) <= 1, "見つからない間、ログは 1 行だけ");
            adb.Working = true; // 後から入れた・アップデートの途中だった
            Check(WaitFor(() => !host.AdbMissing && adb.Reverses == 1), "後から使えるようになった adb を自分で拾い、USB の端末に reverse を張る");
        });
    }

    private static void CheckPortFreedLater(DataPaths paths)
    {
        var port = FreePort();
        var other = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        other.Start();
        try
        {
            WithHost(paths, new { schemaVersion = 1, port, usbEnabled = false }, new FakeAdb(), new FakeResume(), (host, lines) =>
            {
                Check(host.PortUnavailable && host.State == HostState.Problem, "ポートをほかのアプリが使っていると「問題があります」");
                Thread.Sleep(500);
                Check(host.PortUnavailable && lines.IsEmpty, $"使えない間、やり直してもログを増やさない: {string.Join(" | ", lines)}");
                other.Stop();
                Check(WaitFor(() => !host.PortUnavailable) && host.State == HostState.Waiting, "ほかのアプリがポートを放したら、自分で待ち受けを始める");
                using var device = Await(SmokeDevice.ConnectAsync(port));
                Check(device is not null, "端末からつながる");
            });
        }
        finally
        {
            other.Stop();
        }
    }

    /// <summary>スリープからの復帰(TabSpan の §10): 待ち受けを作り直し、USB の端末に reverse を張り直す。生きているセッションは切らない。</summary>
    private static void CheckResume(DataPaths paths)
    {
        var adb = new FakeAdb { Working = true };
        var resume = new FakeResume();
        var port = FreePort();
        WithHost(paths, new { schemaVersion = 1, port, adbPath = FakeAdbFile(paths) }, adb, resume, (host, lines) =>
        {
            Check(resume.Live == 1, "起動で復帰の知らせを(偽に)付ける");
            Check(WaitFor(() => adb.Reverses == 1), "USB の端末に reverse を 1 回張る");
            using var device = Await(SmokeDevice.ConnectAsync(port));
            device.Send(MessageType.Hello, Messages.ToJson(new HelloMsg(1, Messages.App, "dev-a", Convert.ToBase64String(Token), "端末 A", "0.0.1")));
            Check(WaitFor(() => host.State == HostState.Connected), $"つながる({host.State})");
            resume.Fire();
            Check(WaitFor(() => adb.Reverses == 2 && lines.Any(l => l.Contains("待ち受けを作り直した", StringComparison.Ordinal))),
                $"復帰で待ち受けを作り直し、reverse を張り直す(張った数 {adb.Reverses}): {string.Join(" | ", lines)}");
            Check(host.State == HostState.Connected, $"復帰しただけでは、つないでいる端末を切らない({host.State})");
        });
    }

    private static void CheckUnpairUnsaved(DataPaths paths)
    {
        DeviceStore.Save(paths.Devices, [new DeviceEntry("dev-old", "端末 B", Convert.ToHexStringLower(SHA256.HashData(Token)), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)]);
        WithHost(paths, new { schemaVersion = 1, port = FreePort(), usbEnabled = false }, new FakeAdb(), new FakeResume(), (host, lines) =>
        {
            Check(host.Devices.Count == 1, "台帳の 1 台");
            using (new FileStream(paths.Devices, FileMode.Open, FileAccess.Read, FileShare.None)) // ほかのアプリが開いたままのふり
            {
                var unpair = host.UnpairAsync("dev-old");
                Check(WaitFor(() => unpair.IsCompleted) && unpair.IsCompletedSuccessfully && host.Devices.Count == 0, "台帳を書けなくても、解除は今すぐ効く");
                Thread.Sleep(300);
                Check(lines.Count(l => l.Contains("端末の一覧を保存できない", StringComparison.Ordinal)) == 1, $"書けていない事を 1 行だけログに残す: {string.Join(" | ", lines)}");
            }

            Check(WaitFor(() => DeviceStore.Load(paths.Devices, SystemClock.Instance).Entries.Count == 0), "書けるようになったら自分で書く(起動し直しても、解除した端末が戻らない)");
        });
    }

    /// <summary>復帰の知らせの偽(SystemEvents に触らない)。Fire で「戻った」を出す。</summary>
    private sealed class FakeResume
    {
        private Action? _resumed;

        public int Live => _resumed is null ? 0 : 1;

        public void Fire() => _resumed?.Invoke();

        public IDisposable Watch(Action resumed)
        {
            _resumed = resumed;
            return new Releaser(this);
        }

        private sealed class Releaser(FakeResume owner) : IDisposable
        {
            public void Dispose() => owner._resumed = null;
        }
    }
}
