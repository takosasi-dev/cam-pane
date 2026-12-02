// アプリの部品の配線: 設定・ログ・identity・台帳を読み、待ち受け(Link)と adb の見回り(reverse だけ。am start はしない)を始め、
// つながった端末の映像を受け手(Core)とデコーダー(Platform)に渡す。窓は作らない(映像の窓は App が ConfigReceived を受けて開く)。
// 画面からは状態を読み、設定の反映・端末の追加と解除・切断・映すのを止める、を頼む。Changed などのイベントは UI 以外のスレッドからも来る。
using System.IO;
using System.Net.Sockets;
using CamPane.Core;
using CamPane.Link;
using CamPane.Platform;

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
    private CancellationTokenSource _adbStop = new();
    private Task _adbLoop = Task.CompletedTask;
    private StreamReceiver? _receiver;

    /// <param name="runKey">自動起動の書き込み先(既定は HKCU の Run キー)。</param>
    /// <param name="adbRunner">adb を呼ぶ口(既定は本物のプロセス)。</param>
    /// <param name="clock">時計(既定は本物)。</param>
    /// <param name="createDecoder">H.264 のデコーダー(既定は Media Foundation)。</param>
    public AppHost(IRunKey? runKey = null, IAdbRunner? adbRunner = null, IClock? clock = null, Func<IVideoDecoder>? createDecoder = null)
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
            _adbLoop = StartAdbAsync(_adbStop.Token);
        }
    }

    public FileLog Log { get; }

    public Settings Settings { get; private set; }

    public bool PortUnavailable { get; private set; }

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
            PortUnavailable = true;
            Log.Write($"ポート {next.Port} を使えない: {ex.SocketErrorCode}");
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
                _adbLoop = StartAdbAsync(_adbStop.Token);
            }
        }
        finally
        {
            _adbGate.Release();
        }

        Changed?.Invoke();
    }

    private async Task StartAdbAsync(CancellationToken ct)
    {
        try
        {
            var adb = await AdbLocator.FindAsync(Settings.AdbPath, Environment.GetEnvironmentVariable("PATH"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _adbRunner, ct).ConfigureAwait(false);
            if (adb is null)
            {
                AdbMissing = true;
                Log.Write("adb が見つからない");
                Changed?.Invoke();
                return;
            }

            // CamPane の FR-1 は TabSpan の FR-7(am start)を含まない。reverse だけを張る
            Watcher = new AdbWatcher(_adbRunner, adb, Settings.Port, () => false, Log.Write);
            Watcher.Changed += () => Changed?.Invoke();
            Changed?.Invoke();
            await Watcher.RunAsync(AdbPoll, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 止めた(USB を切った・adb の設定を変えた・終了)
        }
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

    private void SaveDevices()
    {
        lock (_saveLock)
        {
            DeviceStore.Save(_paths.Devices, _registry.Entries);
        }
    }

    /// <summary>映像の窓の位置・大きさ・選んだ状態を保存する(FR-6)。</summary>
    public void SaveWindow(WindowSettings window) => ApplySettings(Settings with { Window = window });

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _adbGate.WaitAsync().ConfigureAwait(false);
        await _adbStop.CancelAsync().ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false); // Bye(shutdown)
        await _adbLoop.ConfigureAwait(false);
        if (Watcher is { } w)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await w.RemoveAllAsync(cleanup.Token).ConfigureAwait(false);
        }

        _adbStop.Dispose();
        _stop.Dispose();
    }
}
