// 置き場の読み書き(identity、台帳、ログ)と、adb の引数(INV-10)・見回り(FR-1)・探し方(FR-29)を確かめる。adb は偽の runner だけを使う。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
using System.Text;
using CamPane.Core;

namespace CamPane.Link.Tests;

public sealed class StoreTests
{
    [Fact]
    public void Identity_is_kept_and_a_broken_file_is_replaced()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var path = Path.Combine(dir.Path, "identity.bin");
        var (first, created, _) = Identity.LoadOrCreate(path, clock);
        using (first)
        {
            Assert.True(created);
            Assert.True(first.Certificate.HasPrivateKey);
            var (again, createdAgain, _) = Identity.LoadOrCreate(path, clock);
            using (again)
            {
                Assert.False(createdAgain);
                Assert.Equal(first.PcInstanceId, again.PcInstanceId);
                Assert.Equal(first.CertDer, again.CertDer);
            }
        }

        File.WriteAllBytes(path, [1, 2, 3]);
        var (fresh, recreated, brokenCopy) = Identity.LoadOrCreate(path, clock);
        using (fresh)
        {
            Assert.True(recreated);
            Assert.NotNull(brokenCopy);
            Assert.True(File.Exists(brokenCopy));
        }
    }

    [Fact]
    public void Devices_round_trip_and_broken()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var path = Path.Combine(dir.Path, "devices.json");
        var registry = new DeviceRegistry([]);
        registry.Upsert("dev-1", "dtab d-01J", new byte[32], clock.UtcNow);
        DeviceStore.Save(path, registry.Entries);
        Assert.Contains("\"tokenSha256\"", File.ReadAllText(path), StringComparison.Ordinal);
        var (entries, broken) = DeviceStore.Load(path, clock);
        Assert.Null(broken);
        Assert.Equal(registry.Entries, entries);

        File.WriteAllText(path, "[{]");
        (entries, broken) = DeviceStore.Load(path, clock);
        Assert.Empty(entries);
        Assert.NotNull(broken);
    }

    [Fact]
    public void Log_rotates_at_5_MB_and_keeps_14_days()
    {
        using var dir = new TempDir();
        var clock = new FakeClock { UtcNow = new DateTimeOffset(2026, 11, 24, 3, 0, 0, TimeSpan.Zero) };
        var log = new FileLog(dir.Path, clock);
        var today = clock.UtcNow.ToLocalTime();
        File.WriteAllBytes(Path.Combine(dir.Path, $"campane-{today:yyyyMMdd}.log"), new byte[FileLog.MaxBytes]);
        log.Write("次の行");
        Assert.Equal(2, Directory.GetFiles(dir.Path, $"campane-{today:yyyyMMdd}*.log").Length);

        var old15 = Path.Combine(dir.Path, $"campane-{today.AddDays(-15):yyyyMMdd}.log");
        var old14 = Path.Combine(dir.Path, $"campane-{today.AddDays(-14):yyyyMMdd}.log");
        File.WriteAllText(old15, "x");
        File.WriteAllText(old14, "x");
        log.DeleteOld();
        Assert.False(File.Exists(old15));
        Assert.True(File.Exists(old14));
    }

    [Fact]
    public void Log_deletes_old_files_when_the_day_changes_while_the_app_keeps_running()
    {
        // 何週間も常駐するので、起動の時だけだと消えない
        using var dir = new TempDir();
        var clock = new FakeClock { UtcNow = new DateTimeOffset(2026, 11, 24, 3, 0, 0, TimeSpan.Zero) };
        var log = new FileLog(dir.Path, clock);
        log.Write("起動した日");
        var first = Assert.Single(Directory.GetFiles(dir.Path));
        clock.UtcNow = clock.UtcNow.AddDays(FileLog.KeepDays);
        log.Write("14 日後");
        Assert.True(File.Exists(first));
        clock.UtcNow = clock.UtcNow.AddDays(1);
        log.Write("15 日後");
        Assert.False(File.Exists(first));
    }

    [Theory]
    [InlineData("devices.json")]
    [InlineData("identity.bin")]
    public async Task Startup_waits_while_another_app_holds_the_file(string name)
    {
        // Windows の起動の直後は、バックアップやウイルス対策が開いていることがある。読めないまま落ちると常駐が始まらない
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, name);
        var clock = new FakeClock();
        var devices = name == "devices.json";
        if (devices)
        {
            DeviceStore.Save(path, [new DeviceEntry("dev-1", "dtab", new string('a', 64), clock.UtcNow, clock.UtcNow)]);
        }
        else
        {
            Identity.LoadOrCreate(path, clock).Identity.Dispose();
        }

        Task<int> load;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            load = Task.Run(() =>
            {
                if (devices)
                {
                    return DeviceStore.Load(path, clock).Entries.Count;
                }

                var (identity, created, broken) = Identity.LoadOrCreate(path, clock);
                identity.Dispose();
                return created || broken is not null ? 0 : 1;
            });
            await Task.Delay(300);
            Assert.False(load.IsCompleted);
        }

        Assert.Equal(1, await load.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Log_never_breaks_the_caller_when_the_file_cannot_be_written()
    {
        // 書けない(別のソフトが握っている・ディスクがいっぱい)時に例外が上がると、呼んだ側の見回りのループが止まってしまう
        using var dir = new TempDir();
        var clock = new FakeClock();
        var log = new FileLog(dir.Path, clock);
        log.Write("1");
        var path = Assert.Single(Directory.GetFiles(dir.Path));
        var seen = new List<string>();
        log.Written += seen.Add;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            log.Write("2");
        }

        log.Write("3");
        Assert.Equal(2, seen.Count);
        Assert.Equal(2, File.ReadAllLines(path).Length);
    }
}

public sealed class AdbTests
{
    private sealed class FakeRunner(Func<string, IReadOnlyList<string>, AdbResult> answer) : IAdbRunner
    {
        public List<(string Path, string[] Args)> Calls { get; } = [];

        public Task<AdbResult> RunAsync(string adbPath, IReadOnlyList<string> args, CancellationToken ct)
        {
            lock (Calls)
            {
                Calls.Add((adbPath, [.. args]));
            }

            return Task.FromResult(answer(adbPath, args));
        }
    }

    [Fact]
    public void Commands_have_the_table_shapes_and_the_serial_stays_one_argument()
    {
        const string serial = "AB 12;&rm -rf";
        Assert.Equal(["version"], AdbCommands.Version());
        Assert.Equal(["devices"], AdbCommands.Devices());
        Assert.Equal(["-s", serial, "reverse", "tcp:47817", "tcp:47817"], AdbCommands.Reverse(serial, 47817));
        Assert.Equal(["-s", serial, "reverse", "tcp:47817", "tcp:50123"], AdbCommands.Reverse(serial, 50123)); // PC の番号を変えても、端末のアプリがつなぐ先は同じ
        Assert.Equal(["-s", serial, "reverse", "--remove", "tcp:47817"], AdbCommands.ReverseRemove(serial));
        Assert.Equal(["-s", serial, "shell", "am", "start", "-n", "io.github.takosasidev.campane/.MainActivity"], AdbCommands.AmStart(serial));
    }

    [Fact]
    public async Task Watcher_reverses_once_launches_once_and_removes_at_exit()
    {
        const string serial = "DE 12;&x";
        var devicesOutput = $"List of devices attached\r\n{serial}\tdevice\r\nUN99\tunauthorized\r\n\r\n";
        var runner = new FakeRunner((_, args) => args[0] == "devices" ? new AdbResult(0, devicesOutput) : new AdbResult(0, ""));
        var logs = new List<string>();
        var watcher = new AdbWatcher(runner, "adb.exe", 47817, () => true, logs.Add);

        await watcher.PollOnceAsync(CancellationToken.None);
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.Equal([serial], watcher.Reversed);
        Assert.Equal(["UN99"], watcher.Unauthorized);

        devicesOutput = "List of devices attached\r\n\r\n"; // 抜いた
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.Empty(watcher.Reversed);
        devicesOutput = $"List of devices attached\r\n{serial}\tdevice\r\n"; // 挿し直した
        await watcher.PollOnceAsync(CancellationToken.None);
        await watcher.RemoveAllAsync(CancellationToken.None);

        string[][] expected =
        [
            ["devices"], AdbCommands.Reverse(serial, 47817), AdbCommands.AmStart(serial),
            ["devices"],
            ["devices"],
            ["devices"], AdbCommands.Reverse(serial, 47817), AdbCommands.AmStart(serial),
            AdbCommands.ReverseRemove(serial),
        ];
        Assert.Equal(expected, runner.Calls.Select(c => c.Args));
        Assert.DoesNotContain(logs, l => l.Contains(serial, StringComparison.Ordinal));
    }

    /// <summary>
    /// 端末 1 台の偽物。reverse は端末側が持ち、USB の抜き差し・スリープ・adb サーバーの終了で消える(一覧の見た目が変わらない事もある)。
    /// </summary>
    private sealed class FakeTablet : IAdbRunner
    {
        public const string Serial = "TAB1";

        public bool Reversed { get; set; }

        public bool ServerDown { get; set; }

        /// <summary>次の adb devices が、終わっていた adb サーバーを起こす。</summary>
        public bool StartsServer { get; set; }

        public string State { get; set; } = "device";

        public int Launches { get; private set; }

        public int ReverseCalls { get; private set; }

        public Task<AdbResult> RunAsync(string adbPath, IReadOnlyList<string> args, CancellationToken ct)
        {
            if (ServerDown)
            {
                return Task.FromResult(new AdbResult(1, "error"));
            }

            if (args.Contains("reverse"))
            {
                ReverseCalls++;
                Reversed = !args.Contains("--remove");
            }

            Launches += args.Contains("am") ? 1 : 0;
            var started = "";
            if (args[0] == "devices" && StartsServer)
            {
                StartsServer = Reversed = false;
                started = "* daemon not running; starting now at tcp:5037\n* daemon started successfully\n";
            }

            return Task.FromResult(new AdbResult(0, args[0] == "devices" ? $"{started}List of devices attached\n{Serial}\t{State}\n" : ""));
        }
    }

    [Fact]
    public async Task Watcher_forgets_when_adb_fails_and_logs_the_failure_once()
    {
        var tablet = new FakeTablet();
        var logs = new List<string>();
        var watcher = new AdbWatcher(tablet, "adb.exe", 47817, () => true, logs.Add);
        await watcher.PollOnceAsync(CancellationToken.None);
        (tablet.ServerDown, tablet.Reversed) = (true, false); // adb サーバが落ちると、端末側の待ち受けも消える
        for (var i = 0; i < 4; i++)
        {
            await watcher.PollOnceAsync(CancellationToken.None);
        }

        Assert.Empty(watcher.Reversed);
        Assert.Single(logs, l => l.Contains("失敗", StringComparison.Ordinal)); // 3 秒ごとに同じ行を書かない
        tablet.ServerDown = false;
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.True(tablet.Reversed);
        Assert.Equal(1, tablet.Launches);
    }

    [Theory]
    [InlineData(true)] // adb サーバーが終わっていて、adb devices が起こした(端末は同じ見た目で並ぶ)
    [InlineData(false)] // 一覧には残ったまま offline になって戻った
    public async Task Watcher_sets_the_reverse_again_when_the_tablet_side_lost_it(bool server)
    {
        var tablet = new FakeTablet();
        var watcher = new AdbWatcher(tablet, "adb.exe", 47817, () => true, _ => { });
        await watcher.PollOnceAsync(CancellationToken.None);
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.Equal((true, 1), (tablet.Reversed, tablet.ReverseCalls));

        if (server)
        {
            tablet.StartsServer = true;
        }
        else
        {
            (tablet.State, tablet.Reversed) = ("offline", false);
            await watcher.PollOnceAsync(CancellationToken.None);
            tablet.State = "device";
        }

        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.Equal((true, 2), (tablet.Reversed, tablet.ReverseCalls));
        Assert.Equal(1, tablet.Launches); // 一覧から消えていないので、アプリは前に出さない(FR-7)
    }

    [Fact]
    public async Task Watcher_restores_a_reverse_that_was_lost_between_two_polls()
    {
        // スリープや一瞬の抜き差し: 端末側の reverse は消えるが、次に見た一覧には同じ端末が device のまま載っている
        var tablet = new FakeTablet();
        var clock = new FakeClock();
        var logs = new List<string>();
        var watcher = new AdbWatcher(tablet, "adb.exe", 47817, () => true, logs.Add, () => false, clock);
        await watcher.PollOnceAsync(CancellationToken.None);
        tablet.Reversed = false;
        clock.NowUs += (long)AdbWatcher.ReassertEvery.TotalMicroseconds - 1;
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.False(tablet.Reversed); // 3 秒ごとの見回りのたびには張らない
        clock.NowUs++;
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.True(tablet.Reversed);
        Assert.Equal(1, tablet.Launches); // 張り直しではアプリを前に出さない(端末を別の用に使っているかもしれない)
        Assert.Single(logs, l => l.Contains("張った", StringComparison.Ordinal)); // 1 分ごとに同じ行を書かない
    }

    [Fact]
    public async Task Watcher_does_not_touch_the_reverse_while_a_tablet_is_connected()
    {
        var tablet = new FakeTablet();
        var clock = new FakeClock();
        var connected = false;
        var watcher = new AdbWatcher(tablet, "adb.exe", 47817, () => true, _ => { }, () => connected, clock);
        await watcher.PollOnceAsync(CancellationToken.None);
        connected = true;
        for (var i = 0; i < 5; i++)
        {
            clock.NowUs += (long)AdbWatcher.ReassertEvery.TotalMicroseconds;
            await watcher.PollOnceAsync(CancellationToken.None);
        }

        Assert.Equal(1, tablet.ReverseCalls);
        connected = false; // 切れた: 次の見回りで確かめ直す
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, tablet.ReverseCalls);
    }

    [Fact]
    public async Task Watcher_starts_over_after_the_pc_wakes_up()
    {
        var tablet = new FakeTablet();
        var watcher = new AdbWatcher(tablet, "adb.exe", 47817, () => true, _ => { });
        await watcher.PollOnceAsync(CancellationToken.None);
        tablet.Reversed = false;
        watcher.StartOver();
        await watcher.PollOnceAsync(CancellationToken.None);
        await watcher.PollOnceAsync(CancellationToken.None);
        Assert.True(tablet.Reversed);
        Assert.Equal(2, tablet.Launches); // 復帰ごとに 1 回だけ
    }

    [Fact]
    public async Task Watcher_reports_three_reverse_failures()
    {
        var runner = new FakeRunner((_, args) => args[0] == "devices" ? new AdbResult(0, "List of devices attached\nX1\tdevice\n") : new AdbResult(1, "error"));
        var watcher = new AdbWatcher(runner, "adb.exe", 47817, () => false, _ => { });
        for (var i = 0; i < 3; i++)
        {
            Assert.False(watcher.ReverseFailing);
            await watcher.PollOnceAsync(CancellationToken.None);
        }

        Assert.True(watcher.ReverseFailing);
        Assert.DoesNotContain(runner.Calls, c => c.Args.Contains("am"));
    }

    [Fact]
    public async Task Locator_order_and_skipping()
    {
        using var dir = new TempDir();
        string Make(string sub)
        {
            var p = Path.Combine(dir.Path, sub, "adb.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "");
            return p;
        }

        var configured = Make("configured");
        var onPath = Make("onpath");
        var local = Path.Combine(dir.Path, "local");
        var older = Make(@"local\Microsoft\WinGet\Packages\Google.PlatformTools_A\platform-tools");
        var newer = Make(@"local\Microsoft\WinGet\Packages\Google.PlatformTools_B\platform-tools");
        File.SetLastWriteTimeUtc(older, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var path = $@"C:\nowhere;""{Path.GetDirectoryName(onPath)}""";

        Assert.Equal([configured, onPath, newer, older], AdbLocator.Candidates(configured, path, local));

        var failing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { configured, onPath };
        var runner = new FakeRunner((p, _) => new AdbResult(failing.Contains(p) ? 1 : 0, ""));
        Assert.Equal(newer, await AdbLocator.FindAsync(configured, path, local, runner, CancellationToken.None));
        Assert.All(runner.Calls, c => Assert.Equal(["version"], c.Args));

        failing.Add(newer);
        failing.Add(older);
        Assert.Null(await AdbLocator.FindAsync(configured, path, local, runner, CancellationToken.None));
        Assert.Null(await AdbLocator.FindAsync("", null, Path.Combine(dir.Path, "none"), runner, CancellationToken.None));
    }

    [Fact]
    public void Parse_devices_matches_the_real_output_shape()
    {
        var parsed = AdbWatcher.ParseDevices(Encoding.UTF8.GetString("List of devices attached\r\nDE0123\tdevice\r\n\r\n"u8));
        Assert.Equal([("DE0123", "device")], parsed);
    }
}
