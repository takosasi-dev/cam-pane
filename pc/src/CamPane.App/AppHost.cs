// アプリの部品の配線: 設定・ログ・identity・台帳を読み、待ち受け(Link)と adb の見回り(reverse だけ。am start はしない)を始め、
// つながった端末の映像を受け手(Core)とデコーダー(Platform)に渡す。窓は作らない(映像の窓は App が ConfigReceived を受けて開く)。
// 画面からは状態を読み、設定の反映・端末の追加と解除・切断・映すのを止める、を頼む。Changed などのイベントは UI 以外のスレッドからも来る。
using System.IO;
using System.Net.Sockets;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;
using Microsoft.Win32;

namespace CamPane.App;

public enum HostState
{
    Waiting,
    Connected,
    Showing,
    Problem,
}

public sealed class AppHost : IAsyncDisposable
{
    private static readonly TimeSpan AdbPoll = TimeSpan.FromSeconds(3); // TabSpan の adbPollSec の既定(CamPane の設定には無い)

    /// <summary>使えなかった物(adb・待ち受けのポート・台帳の保存)をやり直す間隔。確かめだけが短くする。</summary>
    internal static TimeSpan RetryEvery { get; set; } = TimeSpan.FromSeconds(30);

    private readonly IClock _clock;
    private readonly DataPaths _paths = DataPaths.Resolve();
    private readonly SettingsStore _settingsStore;
    private readonly DeviceRegistry _registry;
    private readonly Lock _saveLock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly LinkServer _server;
    private readonly IRunKey _runKey;
    private readonly IAdbRunner _adbRunner;
    private readonly Func<IVideoDecoder> _createDecoder;
    private readonly SemaphoreSlim _adbGate = new(1, 1);
    private readonly IDisposable _resumeWatch;
    private readonly Task _retryLoop;
    private CancellationTokenSource _adbStop = new();
    private Task _adbLoop = Task.CompletedTask;
    private StreamReceiver? _receiver;
    private volatile bool _devicesUnsaved;

    /// <param name="runKey">自動起動の書き込み先(既定は HKCU の Run キー)。</param>
    /// <param name="adbRunner">adb を呼ぶ口(既定は本物のプロセス)。</param>
    /// <param name="clock">時計(既定は本物)。</param>
    /// <param name="createDecoder">H.264 のデコーダー(既定は Media Foundation)。</param>
    /// <param name="watchResume">スリープからの復帰を知らせる口(既定は SystemEvents.PowerModeChanged)。返した物を Dispose で外す。</param>
    public AppHost(IRunKey? runKey = null, IAdbRunner? adbRunner = null, IClock? clock = null, Func<IVideoDecoder>? createDecoder = null,
        Func<Action, IDisposable>? watchResume = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _runKey = runKey ?? new RegistryRunKey();
        _adbRunner = adbRunner ?? new ProcessAdbRunner();
        Log = new FileLog(_paths.LogDir, _clock);
        Log.DeleteOld();
        _createDecoder = createDecoder ?? (() => MfH264Decoder.Create(Log.Write));
        _settingsStore = new SettingsStore(_paths.Settings, _clock);
        (Settings, var brokenSettings) = _settingsStore.Load();
        if (brokenSettings is not null)
        {
            Log.Write($"設定を読めないので既定値で始める(元のファイルは {Path.GetFileName(brokenSettings)})");
        }

        var (identity, created, brokenIdentity) = Identity.LoadOrCreate(_paths.Identity, _clock);
        var (entries, brokenDevices) = DeviceStore.Load(_paths.Devices, _clock);
        PairingDataLost = brokenIdentity is not null || brokenDevices is not null;
        _registry = new DeviceRegistry(created ? [] : entries);
        if (created)
        {
            SaveDevices(); // 鍵を作り直したので台帳を空にする
        }

        _server = new LinkServer(
            new LinkOptions { Port = Settings.Port, LanEnabled = Settings.LanEnabled, AppVersion = typeof(AppHost).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" },
            identity, _registry, SaveDevices, new AuthThrottle(_clock), _clock, Log.Write, OnSessionAsync);
        _server.Changed += () => Changed?.Invoke();
        try
        {
            _server.Start();
        }
        catch (SocketException ex)
        {
            PortUnavailable = true;
            Log.Write($"ポート {Settings.Port} を使えない: {ex.SocketErrorCode}");
        }

        if (Settings.UsbEnabled)
        {
            _adbLoop = Loops.KeepAsync("adb の見回り", StartAdbAsync, Log.Write, _adbStop.Token);
        }

        _resumeWatch = (watchResume ?? WatchPowerResume)(OnResume);
        _retryLoop = Task.Run(() => Loops.KeepAsync("やり直しの見回り", RetryAsync, Log.Write, _stop.Token));
    }

    public FileLog Log { get; }

    public Settings Settings { get; private set; }

    public bool PortUnavailable { get; private set; }

    /// <summary>LAN がオンなのに、端末からの探索(UDP)を受けられない。USB と、アドレスを知っている端末はつながる(自動でやり直している)。</summary>
    public bool DiscoveryUnavailable => _server.DiscoveryFailed;

    public bool PairingDataLost { get; }

    public bool AdbMissing { get; private set; }

    public AdbWatcher? Watcher { get; private set; }

    public LinkSession? Session => _server.Active;

    /// <summary>今のセッションの映像の受け手。つないでいなければ null。</summary>
    public StreamReceiver? Receiver => Volatile.Read(ref _receiver);

    public IReadOnlyList<DeviceEntry> Devices => _registry.Entries;

    /// <summary>直近の 1 秒の数字(Sample が取る)。映していなければ null。</summary>
    public ReceiverSecond? LastSecond { get; private set; }

    /// <summary>状態が変わった(UI 以外のスレッドからも来る)。</summary>
    public event Action? Changed;

    /// <summary>正しい StreamConfig を受けた(受け手、StreamConfig、端末の名前)。App が映像の窓を開く(D-6)。UI 以外のスレッドから来る。</summary>
    public event Action<StreamReceiver, StreamConfigMsg, string>? ConfigReceived;

    /// <summary>10 秒に 3 回の復号エラーで止めた(窓に「映像を表示できません」)。UI 以外のスレッドから来る。</summary>
    public event Action? DecodeFailed;

    /// <summary>セッションが終わった(窓を閉じるか、設定で残す。FR-5)。UI 以外のスレッドから来る。</summary>
    public event Action? SessionEnded;

    /// <summary>P2 の状態と、トレイのアイコン(FR-9)。</summary>
    public HostState State =>
        PortUnavailable ? HostState.Problem
        : Session is null ? HostState.Waiting
        : Receiver?.Config is not null ? HostState.Showing
        : HostState.Connected;

    /// <summary>1 秒ごとに UI のスレッドから呼ぶ。つないでいれば Stats を送り、数字を取る(TakeSecond は読むと消えるので、ここ以外で呼ばない)。</summary>
    public void Sample()
    {
        if (Receiver is { } receiver && Session is { } session)
        {
            _ = SampleAsync(receiver, session);
        }
        else
        {
            LastSecond = null;
        }

        Changed?.Invoke();
    }

    private async Task SampleAsync(StreamReceiver receiver, LinkSession session)
    {
        try
        {
            var second = await receiver.SendStatsAsync(session.Closing).ConfigureAwait(false);
            LastSecond = receiver.Config is null ? null : second;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 切れた
        }
    }

    /// <summary>映すのを止める(映像の窓を閉じた・Esc・トレイ。D-5): Notice(stop) を送る。</summary>
    public async Task StopShowingAsync()
    {
        if (Receiver is not { } receiver || Session is not { } session)
        {
            return;
        }

        try
        {
            await receiver.StopAsync(session.Closing).ConfigureAwait(false);
            Log.Write("Notice(stop) を送った");
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 切れた
        }

        Changed?.Invoke();
    }

    /// <summary>窓を元に戻した・開き直したとき(FR-7)。1 秒に 1 回までで、映していなければ送らない。</summary>
    public async Task RequestKeyframeAsync()
    {
        if (Receiver is not { } receiver || Session is not { } session)
        {
            return;
        }

        try
        {
            await receiver.RequestKeyframeAsync(session.Closing).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 切れた
        }
    }

    /// <summary>設定を保存し、効く物に反映する(値は変えた時点で呼ぶ)。</summary>
    public void ApplySettings(Settings next)
    {
        next = next.Normalize();
        var prev = Settings;
        Settings = next;
        _settingsStore.Save(next);

        if (prev.StartWithWindows != next.StartWithWindows)
        {
            ApplyRunKey(next.StartWithWindows);
        }

        if ((prev.UsbEnabled, prev.AdbPath) != (next.UsbEnabled, next.AdbPath))
        {
            _ = RestartAdbAsync();
        }

        if ((prev.Port, prev.LanEnabled) != (next.Port, next.LanEnabled))
        {
            _ = ReconfigureAsync(next, prev.Port != next.Port);
        }

        // language は次の起動から。window・keepWindowOnDisconnect・snapshotDir は読む側が毎回 Settings を見る
        Changed?.Invoke();
    }

    /// <summary>スリープから戻った(TabSpan の §10): 待ち受けと adb の見回りを作り直す(眠っている間に、端末側の待ち受けは消えている)。</summary>
    private void OnResume()
    {
        Log.Write("スリープから戻った");
        _ = ReconfigureAsync(Settings, portChanged: false);
        Watcher?.StartOver();
    }

    /// <summary>既定の復帰の口: SystemEvents.PowerModeChanged の Resume だけを拾う(static の事なので Dispose で外す)。</summary>
    private static IDisposable WatchPowerResume(Action resumed)
    {
        void OnPower(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                resumed();
            }
        }

        SystemEvents.PowerModeChanged += OnPower;
        return new Unsubscriber(() => SystemEvents.PowerModeChanged -= OnPower);
    }

    private sealed class Unsubscriber(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>使えなかった物を RetryEvery ごとにやり直す: 待ち受けのポートと探索の UDP(ほかのアプリが放した後)、台帳の保存。adb は StartAdbAsync が自分でやり直す。</summary>
    private async Task RetryAsync(CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(RetryEvery, ct).ConfigureAwait(false);
            if (PortUnavailable)
            {
                await ReconfigureAsync(Settings, portChanged: false).ConfigureAwait(false);
            }
            else if (DiscoveryUnavailable)
            {
                await _server.RetryDiscoveryAsync().ConfigureAwait(false);
                if (!DiscoveryUnavailable)
                {
                    Log.Write("探索の UDP を使えるようになった");
                    Changed?.Invoke();
                }
            }

            if (_devicesUnsaved)
            {
                SaveDevices();
            }
        }
    }

    private async Task ReconfigureAsync(Settings next, bool portChanged)
    {
        try
        {
            await _server.ReconfigureAsync(next.Port, next.LanEnabled).ConfigureAwait(false);
            PortUnavailable = false;
            Log.Write($"待ち受けを作り直した(ポート {next.Port}、LAN {(next.LanEnabled ? "オン" : "オフ")})");
        }
        catch (SocketException ex)
        {
            if (!PortUnavailable || portChanged)
            {
                Log.Write($"ポート {next.Port} を使えない: {ex.SocketErrorCode}"); // やり直しのたびには書かない
            }

            PortUnavailable = true;
        }

        if (portChanged)
        {
            await RestartAdbAsync().ConfigureAwait(false);
        }

        Changed?.Invoke();
    }

    /// <summary>端末を解除する(FR-4)。つないでいれば Bye(unpaired)。</summary>
    public async Task UnpairAsync(string deviceId)
    {
        await _server.UnpairAsync(deviceId).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public IDisposable OpenPairing(Func<PairingPrompt, CancellationToken, Task<bool>> decide) => _server.OpenPairing(decide);

    public Task DisconnectAsync() => _server.DisconnectAsync();

    private void ApplyRunKey(bool enabled)
    {
        try
        {
            StartupRegistration.Apply(_runKey, enabled, Environment.ProcessPath ?? "");
            Log.Write($"Windows の起動時に開始する: {(enabled ? "オン" : "オフ")}");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Write($"自動起動の設定を書けない: {ex.Message}");
        }
    }

    private async Task RestartAdbAsync()
    {
        await _adbGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _adbStop.CancelAsync().ConfigureAwait(false);
            await _adbLoop.ConfigureAwait(false);
            if (Watcher is { } w)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await w.RemoveAllAsync(cleanup.Token).ConfigureAwait(false);
            }

            Watcher = null;
            AdbMissing = false;
            _adbStop.Dispose();
            _adbStop = new CancellationTokenSource();
            if (Settings.UsbEnabled && !_stop.IsCancellationRequested)
            {
                _adbLoop = Loops.KeepAsync("adb の見回り", StartAdbAsync, Log.Write, _adbStop.Token);
            }
        }
        finally
        {
            _adbGate.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>adb を探して見回る。ct の取り消し(USB を切った・adb の設定を変えた・終了)まで。</summary>
    private async Task StartAdbAsync(CancellationToken ct)
    {
        string? adb;
        while ((adb = await AdbLocator.FindAsync(Settings.AdbPath, Environment.GetEnvironmentVariable("PATH"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _adbRunner, ct).ConfigureAwait(false)) is null)
        {
            if (!AdbMissing)
            {
                AdbMissing = true;
                Log.Write("adb が見つからない");
                Changed?.Invoke();
            }

            await Task.Delay(RetryEvery, ct).ConfigureAwait(false); // 後から入れた・入れ替えの途中だった adb を拾う
        }

        if (AdbMissing)
        {
            AdbMissing = false;
            Log.Write("adb が見つかった");
        }

        // CamPane の FR-1 は TabSpan の FR-7(am start)を含まない。reverse だけを張る
        Watcher = new AdbWatcher(_adbRunner, adb, Settings.Port, () => false, Log.Write, () => Session is not null, _clock);
        Watcher.Changed += () => Changed?.Invoke();
        Changed?.Invoke();
        await Watcher.RunAsync(AdbPoll, ct).ConfigureAwait(false);
    }

    private async Task OnSessionAsync(LinkSession session, CancellationToken ct)
    {
        var receiver = new StreamReceiver((t, p, c) => session.SendAsync(t, p, c), _createDecoder, _clock, () => session.Latency.OffsetUs, Log.Write);
        receiver.ConfigReceived += config =>
        {
            ConfigReceived?.Invoke(receiver, config, session.DeviceName);
            Changed?.Invoke();
        };
        receiver.DecodeFailed += () =>
        {
            DecodeFailed?.Invoke();
            Changed?.Invoke();
        };
        Volatile.Write(ref _receiver, receiver);
        Changed?.Invoke();
        try
        {
            await foreach (var f in session.Incoming.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (await receiver.OnFrameAsync(f, ct).ConfigureAwait(false) is { } reason)
                {
                    await session.CloseAsync(reason).ConfigureAwait(false);
                    return;
                }
            }
        }
        finally
        {
            Volatile.Write(ref _receiver, null);
            receiver.Dispose();
            LastSecond = null;
            SessionEnded?.Invoke();
            Changed?.Invoke();
        }
    }

    /// <summary>台帳を書く。書けなくても例外にせず(解除もペアリングも今すぐ効かせる)、RetryAsync が書き直す。</summary>
    private void SaveDevices()
    {
        lock (_saveLock)
        {
            try
            {
                DeviceStore.Save(_paths.Devices, _registry.Entries);
                _devicesUnsaved = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!_devicesUnsaved)
                {
                    Log.Write($"端末の一覧を保存できない(直るまでやり直す): {ex.GetType().Name}");
                }

                _devicesUnsaved = true;
            }
        }
    }

    /// <summary>映像の窓の位置・大きさ・選んだ状態を保存する(FR-6)。</summary>
    public void SaveWindow(WindowSettings window) => ApplySettings(Settings with { Window = window });

    public async ValueTask DisposeAsync()
    {
        _resumeWatch.Dispose();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _retryLoop.ConfigureAwait(false); // 閉じた後に待ち受けを作り直さない
        await _adbGate.WaitAsync().ConfigureAwait(false);
        await _adbStop.CancelAsync().ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false); // Bye(shutdown)
        await _adbLoop.ConfigureAwait(false);
        if (Watcher is { } w)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await w.RemoveAllAsync(cleanup.Token).ConfigureAwait(false);
        }

        if (_devicesUnsaved)
        {
            SaveDevices(); // まだ書けていなければ、終わる前にもう 1 回
        }

        _adbStop.Dispose();
        _stop.Dispose();
    }
}
