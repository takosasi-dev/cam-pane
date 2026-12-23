// TLS の待ち受け(lanEnabled が偽なら 127.0.0.1 だけ)と LAN の探索、認証までのやり取り(Hello の照合、ペアリング、遮断、別の端末の 2 本目の busy)。
// 認証の済んだ接続だけを LinkSession にして onSession に渡す。Hello の app が "campane" でなければ HelloAck(reason=version)(CamPane §9.2)。
// DeskSlate 9965eec から写し、40b8e0e までの直しを合わせた(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。映像の型は参照しない。
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using CamPane.Core;

namespace CamPane.Link;

public sealed record LinkOptions
{
    /// <summary>既定のポート。端末のアプリは、USB(127.0.0.1)でつなぐ先と探索(UDP)の宛先に、いつもこの番号を使う。</summary>
    public const int DefaultPort = 47817;

    public int Port { get; init; } = DefaultPort;

    /// <summary>探索を待つ UDP のポート。端末は PC が番号を変えた事を知らないので、Port を変えても動かさない。テストだけが変える。</summary>
    internal int DiscoveryPort { get; init; } = DefaultPort;

    /// <summary>接続を 1 つ受ける。テストだけが、失敗する物に替える。</summary>
    internal Func<TcpListener, CancellationToken, ValueTask<TcpClient>> Accept { get; init; } = (listener, ct) => listener.AcceptTcpClientAsync(ct);

    /// <summary>FR-2: 真なら 0.0.0.0 で待ち、UDP の探索に返事をする。</summary>
    public bool LanEnabled { get; init; }

    /// <summary>LanEnabled のとき待つアドレス。テストだけが 127.0.0.1 に変える(0.0.0.0 で待たないため)。</summary>
    internal IPAddress LanBindAddress { get; init; } = IPAddress.Any;
    public string PcName { get; init; } = Environment.MachineName;

    /// <summary>HelloAck に載せる PC 側の版。呼ぶ側(App)が自分の版を渡す。</summary>
    public string AppVersion { get; init; } = "0.0.0";
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan PongTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan FirstFrameTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>テストだけが真にする: 127.0.0.1 からの接続も、同じ相手の本数に数える。</summary>
    internal bool CountUsb { get; init; }
}

/// <summary>ペアリングの要求。Code は両方の画面に出す 6 桁。</summary>
public sealed record PairingPrompt(string DeviceId, string DeviceName, string Code);

public sealed class LinkServer : IAsyncDisposable
{
    /// <summary>INV-5: TLS 1.2 と 1.3 だけ。</summary>
    public const SslProtocols AllowedProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    public static readonly TimeSpan PairingWindowLength = TimeSpan.FromSeconds(120);

    /// <summary>認証の前に受ける枠の中身の上限。Hello も PairRequest も 1 KB に満たないので、知らない相手に 1 本 4 MiB の場所を取らせない。</summary>
    internal const int MaxBeforeAuth = 64 * 1024;

    /// <summary>認証の前に読み飛ばす、知らない type の枠の数。</summary>
    internal const int MaxSkippedBeforeAuth = 8;

    /// <summary>LAN の同じ相手から同時に受ける接続の数(USB は数えない)。超えた分は TLS も始めずに閉じる。</summary>
    internal const int MaxPerAddress = 8;

    /// <summary>同じ端末がつなぎ直してきた時に、前の接続の後片付けを待つ上限。</summary>
    public static readonly TimeSpan TakeOverTimeout = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromMilliseconds(200);

    private readonly List<Identity> _createdIdentities = []; // 作り直しで作った物(閉じるときに Dispose する)
    private readonly SemaphoreSlim _gate = new(1, 1); // 待ち受けの作り直しと鍵の作り直しを 1 つずつ
    private LinkOptions _options;
    private Identity _identity;
    private readonly DeviceRegistry _registry;
    private readonly Action _saveRegistry;
    private readonly AuthThrottle _throttle;
    private readonly IClock _clock;
    private readonly Action<string> _log;
    private readonly Func<LinkSession, CancellationToken, Task> _onSession;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private readonly Dictionary<IPAddress, int> _perAddress = []; // LAN の相手ごとの、今の接続の数(lock は自分)
    private readonly HashSet<IPAddress> _tooMany = [];            // 上限で断った事をログに書いた相手(1 本も無くなったら忘れる)
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private DiscoveryResponder? _discovery;
    private LinkSession? _active;
    private PairingWindow? _pairing;

    public LinkServer(LinkOptions options, Identity identity, DeviceRegistry registry, Action saveRegistry, AuthThrottle throttle, IClock clock,
        Action<string> log, Func<LinkSession, CancellationToken, Task> onSession)
    {
        _options = options;
        _identity = identity;
        _registry = registry;
        _saveRegistry = saveRegistry;
        _throttle = throttle;
        _clock = clock;
        _log = log;
        _onSession = onSession;
    }

    /// <summary>つないでいる(認証の済んだ)端末。無ければ null。</summary>
    public LinkSession? Active => Volatile.Read(ref _active);

    // 台帳や設定を変えた後に、つないでいる端末を見る時に使う(変えた事より先に読むと、ちょうど握手を終えた端末を見逃す)
    private LinkSession? ActiveAfterChange() => Interlocked.CompareExchange(ref _active, null, null);

    /// <summary>実際に待ち受けているポート(0 を渡したテスト用)。</summary>
    public int Port => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? 0;

    /// <summary>今の鍵(ResetIdentityAsync で替わる)。</summary>
    public Identity Identity => Volatile.Read(ref _identity);

    /// <summary>探索の UDP の待ち場所(LAN のときだけ。テスト用)。</summary>
    public IPEndPoint? DiscoveryEndPoint => _discovery?.LocalEndPoint;

    /// <summary>LAN がオンなのに、探索の UDP を使えない(ほかのアプリが使っている)。端末はこの PC を見つけられないが、アドレスを知っていればつながる。</summary>
    public bool DiscoveryFailed { get; private set; }

    /// <summary>セッションの始まりと終わり(画面の更新用)。</summary>
    public event Action? Changed;

    /// <summary>ListenPlanner の計画どおりに待ち受けを始める。ポートが使えなければ SocketException(呼ぶ側が画面に出す)。</summary>
    public void Start()
    {
        _gate.Wait();
        try
        {
            Listen();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// FR-2: 待ち受けを作り直す。ポートを変えたら今のセッションを Bye(shutdown。端末は新しい番号へつなぎ直す)で、LAN を切ったら LAN から来ているセッションを Bye(user) で閉じる。
    /// Start が失敗した後(ポートが使えない)でも呼んでよい。新しいポートが使えなければ SocketException(待ち受けは止まったまま)。
    /// </summary>
    public async Task ReconfigureAsync(int port, bool lanEnabled)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var portChanged = port != _options.Port;
            await StopListeningAsync().ConfigureAwait(false);
            Volatile.Write(ref _options, _options with { Port = port, LanEnabled = lanEnabled });
            if (ActiveAfterChange() is { } active)
            {
                if (!lanEnabled && !active.IsUsb)
                {
                    await active.CloseAsync("user").ConfigureAwait(false);
                }
                else if (portChanged)
                {
                    await active.CloseAsync("shutdown").ConfigureAwait(false);
                }
            }

            Listen();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>使えなかった探索だけをやり直す(待ち受けと、つないでいる端末には触らない)。</summary>
    public async Task RetryDiscoveryAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (DiscoveryFailed)
            {
                StartDiscovery();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>FR-4: 台帳から消し、その端末がつないでいれば Bye(unpaired) で閉じてから保存する。保存に失敗したら例外(再起動すると戻ってしまうので、画面が知らせる)。</summary>
    public async Task UnpairAsync(string deviceId)
    {
        var removed = _registry.Remove(deviceId);
        if (ActiveAfterChange() is { } active && active.Hello.DeviceId == deviceId)
        {
            await active.CloseAsync("unpaired").ConfigureAwait(false);
        }

        if (removed)
        {
            _log("端末のペアリングを解除した");
            _saveRegistry();
        }
    }

    /// <summary>§10: 鍵を作り直して台帳を空にし、つないでいる端末を Bye(unpaired) で閉じ、新しい鍵で待ち受け直す。</summary>
    public async Task ResetIdentityAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Active is { } active)
            {
                await active.CloseAsync("unpaired").ConfigureAwait(false);
            }

            foreach (var e in _registry.Entries)
            {
                _registry.Remove(e.DeviceId);
            }

            _saveRegistry();
            await StopListeningAsync().ConfigureAwait(false);
            var fresh = Identity.Recreate(Identity.FilePath, _clock);
            _createdIdentities.Add(fresh);
            Volatile.Write(ref _identity, fresh);
            _log("鍵を作り直し、台帳を空にした");
            Listen();
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    private void Listen()
    {
        var plan = ListenPlanner.For(_options.LanEnabled);
        var address = plan.Udp ? _options.LanBindAddress : plan.TcpAddress;
        var listener = new TcpListener(address, _options.Port);
        listener.Start();
        _listener = listener;
        DiscoveryFailed = false;
        if (plan.Udp)
        {
            StartDiscovery();
        }

        _log($"{address}:{Port} で待ち受けを始めた{(_discovery is null ? "" : "(UDP の探索にも返事をする)")}");
        _acceptLoop = AcceptLoopAsync(listener);
    }

    /// <summary>探索の返事を始める。UDP を使えなくても、TCP の待ち受けは続ける(USB と、アドレスを知っている端末はつながる)。</summary>
    private void StartDiscovery()
    {
        var discovery = new DiscoveryResponder(new IPEndPoint(_options.LanBindAddress, _options.DiscoveryPort),
            id => _registry.Entries.Any(e => e.DeviceId == id), Identity.PcInstanceId, () => Port, _log);
        try
        {
            discovery.Start();
            _discovery = discovery;
            DiscoveryFailed = false;
        }
        catch (SocketException ex)
        {
            if (!DiscoveryFailed)
            {
                _log($"探索の UDP {_options.DiscoveryPort} を使えない(待ち受けは続ける): {ex.SocketErrorCode}"); // やり直しのたびには書かない
            }

            DiscoveryFailed = true;
        }
    }

    /// <summary>待ち受けと探索だけを止める。つないでいる接続は残す。</summary>
    private async Task StopListeningAsync()
    {
        Interlocked.Exchange(ref _listener, null)?.Stop(); // 先に外す(受ける側は、自分の待ち受けが外れていたら終わる)
        if (Interlocked.Exchange(ref _discovery, null) is { } discovery)
        {
            await discovery.DisposeAsync().ConfigureAwait(false);
        }

        await (_acceptLoop ?? Task.CompletedTask).ConfigureAwait(false);
        _acceptLoop = null;
    }

    /// <summary>
    /// ペアリングの受け付けを開く(既定 120 秒)。要求が来たら decide を呼び、真なら許可。閉じる(Dispose)と受け付けを止め、処理中の要求は拒否になる。
    /// decide に渡す token は、時間切れ・閉じた・端末が切れたときに取り消される。
    /// </summary>
    public IDisposable OpenPairing(Func<PairingPrompt, CancellationToken, Task<bool>> decide, TimeSpan? length = null)
    {
        var window = new PairingWindow(decide, length ?? PairingWindowLength);
        Interlocked.Exchange(ref _pairing, window)?.Dispose();
        return window;
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        var failing = false;
        while (!_stop.IsCancellationRequested && ReferenceEquals(Volatile.Read(ref _listener), listener))
        {
            TcpClient client;
            try
            {
                client = await _options.Accept(listener, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                if (_stop.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _listener), listener))
                {
                    break; // 止めた
                }

                // 待っている間に相手が消えた、など。1 回の失敗で待ち受けをやめると、アプリを起動し直すまで誰もつながらない
                if (!failing)
                {
                    failing = true;
                    _log($"接続を受け損ねた(待ち受けは続ける): {(ex as SocketException)?.SocketErrorCode.ToString() ?? ex.GetType().Name}");
                }

                await Task.Delay(AcceptRetryDelay, CancellationToken.None).ConfigureAwait(false); // 失敗が続いても空回りしない
                continue;
            }

            failing = false;
            lock (_connections)
            {
                _connections.RemoveAll(t => t.IsCompleted);
                _connections.Add(HandleClientAsync(client));
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            IPAddress? counted = null;
            try
            {
                client.NoDelay = true; // D-12
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!IPAddress.IsLoopback(remote) || Volatile.Read(ref _options).CountUsb)
                {
                    if (!TryEnter(remote))
                    {
                        return;
                    }

                    counted = remote;
                }

                var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                await using (tls.ConfigureAwait(false))
                {
                    using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                    {
                        handshake.CancelAfter(_options.HandshakeTimeout);
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                        {
                            ServerCertificate = Identity.Certificate,
                            EnabledSslProtocols = AllowedProtocols,
                            ClientCertificateRequired = false,
                        }, handshake.Token).ConfigureAwait(false);
                    }

                    await ServeAsync(tls, remote, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                _log($"接続を閉じた: {ex.GetType().Name}: {ex.Message}");
            }
#pragma warning disable CA1031 // 1 本の接続の失敗を外へ出さない: 終了の時に DisposeAsync が投げ、呼ぶ側の残りの後片付け(reverse を外す・台帳の保存)が飛ぶ
            catch (Exception ex)
            {
                _log($"接続の処理で思わぬ例外: {Loops.Describe(ex)}");
            }
#pragma warning restore CA1031
            finally
            {
                if (counted is not null)
                {
                    Leave(counted);
                }
            }
        }
    }

    private bool TryEnter(IPAddress remote)
    {
        lock (_perAddress)
        {
            var n = _perAddress.GetValueOrDefault(remote);
            if (n < MaxPerAddress)
            {
                _perAddress[remote] = n + 1;
                return true;
            }

            if (_tooMany.Add(remote))
            {
                _log($"同じ相手からの接続が {MaxPerAddress} 本を超えたので断った"); // 断るたびには書かない(ログを埋めない)
            }

            return false;
        }
    }

    private void Leave(IPAddress remote)
    {
        lock (_perAddress)
        {
            if (--_perAddress[remote] == 0)
            {
                _perAddress.Remove(remote);
                _tooMany.Remove(remote);
            }
        }
    }

    /// <summary>TLS の済んだ 1 本の接続を扱う(テストは平文の流れと好きな remote で呼ぶ)。戻ったら接続は閉じてよい。</summary>
    public async Task ServeAsync(Stream stream, IPAddress remote, CancellationToken ct)
    {
        var key = remote.ToString();
        var writer = new FrameWriter(stream);
        if (_throttle.IsBlocked(key))
        {
            // FR-3: TLS の確立の直後に閉じる。端末が理由を出せるように Bye(blocked) だけ送る
            _log("認証の失敗が続いたアドレスからの接続を断った");
            await writer.TrySendAsync(MessageType.Bye, Messages.ToJson(new ReasonMsg("blocked")), ct).ConfigureAwait(false);
            return;
        }

        var machine = new SessionMachine();
        try
        {
            if (await ReadFirstAsync(stream, ct).ConfigureAwait(false) is not { } f)
            {
                return;
            }

            var type = (MessageType)f.Type;
            if (!machine.Accepts(type))
            {
                _log($"認証の前に {type} が来たので閉じる");
                _throttle.Fail(key);
                return;
            }

            // 名乗った名前は、画面・台帳・ログのどこに出してもよい形にしてから使う
            switch (type)
            {
                case MessageType.Hello:
                    var hello = Messages.FromJson<HelloMsg>(f.Payload.Span);
                    await HelloAsync(stream, writer, remote, machine, hello with { DeviceName = LogName(hello.DeviceName, "Android") }, ct).ConfigureAwait(false);
                    break;
                case MessageType.PairRequest:
                    var request = Messages.FromJson<PairRequestMsg>(f.Payload.Span);
                    await PairAsync(stream, writer, remote, machine, request with { DeviceName = LogName(request.DeviceName, "Android") }, ct).ConfigureAwait(false);
                    break;
                default: // Bye
                    break;
            }
        }
        catch (Exception ex) when (ex is FormatException or FrameTooLargeException or EndOfStreamException)
        {
            // INV-15・§10: 中身を読まずに閉じる。認証の前なので、認証の失敗として数える
            _log($"認証の前に読めない枠が来たので閉じる: {ex.GetType().Name}: {ex.Message}");
            _throttle.Fail(key);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            _log($"認証の前に切れた: {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 認証の前の、最初の意味のある枠を読む。閉じられたら null。知らない type は読み飛ばす(新しい端末のため)が、数は 8 個まで・待つ時間も延ばさない。
    /// 上限が無いと、ペアリングしていない相手が、枠を送り続けるだけで口を 1 つ塞ぎ、ログを増やし続けられる。
    /// </summary>
    private async Task<Frame?> ReadFirstAsync(Stream stream, CancellationToken ct)
    {
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        first.CancelAfter(_options.FirstFrameTimeout);
        for (var i = 0; i <= MaxSkippedBeforeAuth; i++)
        {
            var frame = await FrameCodec.ReadAsync(stream, MaxBeforeAuth, first.Token).ConfigureAwait(false);
            if (frame is not { } f || Enum.IsDefined((MessageType)f.Type))
            {
                return frame;
            }

            if (i < MaxSkippedBeforeAuth)
            {
                _log($"知らない type 0x{f.Type:X2} の枠を読み飛ばした");
            }
        }

        throw new FormatException("知らない type の枠が続いた");
    }

    private async Task HelloAsync(Stream stream, FrameWriter writer, IPAddress remote, SessionMachine machine, HelloMsg hello, CancellationToken ct)
    {
        var key = remote.ToString();
        // CamPane の仕様書 §9.2: app が無い・campane でない Hello も version で断る(トークンの照合より前。認証の失敗には数えない)
        if (hello.ProtocolVersion != Messages.ProtocolVersion || hello.App != Messages.App)
        {
            _log($"プロトコルの版かアプリが合わない(端末 {hello.ProtocolVersion}、PC {Messages.ProtocolVersion})");
            await writer.TrySendAsync(MessageType.HelloAck, Ack(false, "version"), ct).ConfigureAwait(false);
            return;
        }

        var token = DecodeBase64(hello.Token);
        if (token is null || !_registry.Verify(hello.DeviceId, token, _clock.UtcNow))
        {
            _throttle.Fail(key);
            _log($"認証に失敗した(端末 {LogName(hello.DeviceName)})");
            await writer.TrySendAsync(MessageType.HelloAck, Ack(false, "auth"), ct).ConfigureAwait(false);
            return;
        }

        CryptographicOperations.ZeroMemory(token);
        _throttle.Succeed(key);
        try
        {
            _saveRegistry(); // LastSeenAt
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"端末の一覧を保存できない: {ex.GetType().Name}"); // 最後に使った時刻だけなので、つなぐのは止めない
        }

        var session = new LinkSession(stream, writer, remote, hello, machine, _options, _clock, _log);
        if (!await TakeSlotAsync(session, ct).ConfigureAwait(false))
        {
            _log($"別の端末がつないでいるので断った(端末 {LogName(hello.DeviceName)})");
            await writer.TrySendAsync(MessageType.HelloAck, Ack(false, "busy"), ct).ConfigureAwait(false);
            return;
        }

        try
        {
            // 照合してから枠を取るまでの間に、解除されたか LAN を切られたかもしれない(その時はまだつないだ事になっておらず、閉じてもらえない)
            if (_registry.Entries.All(e => e.DeviceId != hello.DeviceId))
            {
                await writer.TrySendAsync(MessageType.HelloAck, Ack(false, "auth"), ct).ConfigureAwait(false);
                return;
            }

            if (!session.IsUsb && !Volatile.Read(ref _options).LanEnabled)
            {
                return;
            }

            machine.Authenticate();
            await writer.SendAsync(MessageType.HelloAck, Ack(true, null), ct).ConfigureAwait(false);
            _log($"{LogName(hello.DeviceName)} がつながった({(session.IsUsb ? "USB" : "LAN")})");
            Changed?.Invoke();
            await session.RunAsync(_onSession, ct).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _active, null);
            session.MarkEnded();
            _log($"{LogName(hello.DeviceName)} が切れた");
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// つないでいる端末の枠(1 つだけ)を取る。別の端末がいれば偽(busy)。
    /// 同じ端末がつなぎ直してきた時は、前の線はもう死んでいる(無線が切れると PC は 5 秒気づかない)ので、閉じて後片付けを待ってから替わる。
    /// トークンの照合が済んだ後にだけ呼ぶ(名乗るだけで追い出せないように)。
    /// </summary>
    private async Task<bool> TakeSlotAsync(LinkSession session, CancellationToken ct)
    {
        while (Interlocked.CompareExchange(ref _active, session, null) is { } other)
        {
            if (other.Hello.DeviceId != session.Hello.DeviceId)
            {
                return false;
            }

            _log("同じ端末がつなぎ直してきたので、前の接続を閉じる");
            try
            {
                await other.CloseAsync(null).ConfigureAwait(false);
                await other.Ended.WaitAsync(TakeOverTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        return true;
    }

    private async Task PairAsync(Stream stream, FrameWriter writer, IPAddress remote, SessionMachine machine, PairRequestMsg request, CancellationToken ct)
    {
        async Task Reject(string reason)
        {
            _log($"ペアリングを断った({reason})");
            await writer.TrySendAsync(MessageType.PairReject, Messages.ToJson(new ReasonMsg(reason)), ct).ConfigureAwait(false);
        }

        if (request.ProtocolVersion != Messages.ProtocolVersion)
        {
            await Reject("version").ConfigureAwait(false);
            return;
        }

        if (!IPAddress.IsLoopback(remote)) // INV-6
        {
            await Reject("usb_only").ConfigureAwait(false);
            return;
        }

        var window = Volatile.Read(ref _pairing);
        if (window is null || !window.IsOpen)
        {
            await Reject("not_accepting").ConfigureAwait(false);
            return;
        }

        if (!window.TryBegin())
        {
            await Reject("busy").ConfigureAwait(false);
            return;
        }

        try
        {
            if (_registry.IsFull && _registry.Entries.All(e => e.DeviceId != request.DeviceId))
            {
                await Reject("full").ConfigureAwait(false);
                return;
            }

            if (request.DeviceId.Length is 0 or > 64 || request.DeviceId.Any(c => c is <= ' ' or > '~'))
            {
                throw new FormatException("deviceId の形が合わない"); // 端末は UUID を送る。空白や日本語の入った ID では、LAN の探索に返事ができない
            }

            var clientNonce = DecodeBase64(request.ClientNonce) is { Length: 16 } n ? n : throw new FormatException("clientNonce が 16 バイトでない");
            machine.BeginPairing();
            var identity = Identity;
            var serverNonce = RandomNumberGenerator.GetBytes(16);
            await writer.SendAsync(MessageType.PairChallenge,
                Messages.ToJson(new PairChallengeMsg(identity.PcInstanceId, _options.PcName, Convert.ToBase64String(serverNonce))), ct).ConfigureAwait(false);
            var prompt = new PairingPrompt(request.DeviceId, request.DeviceName, PairingCode.Compute(identity.CertDer, request.DeviceId, clientNonce, serverNonce));
            _log($"ペアリングの要求: {LogName(request.DeviceName)}");

            // 決めるのを待つ間に端末が切れたら(Bye や切断)、決めるのを取り消す
            using var decision = CancellationTokenSource.CreateLinkedTokenSource(ct, window.Token);
            var watch = WatchForCloseAsync(stream, decision);
            bool approved;
            try
            {
                approved = await window.Decide(prompt, decision.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                approved = false;
            }

            var lost = watch.IsCompletedSuccessfully && watch.Result; // 時間切れ・閉じたことで読みを取り消しただけなら、端末はまだいる
            if (!approved || decision.IsCancellationRequested)
            {
                if (!lost)
                {
                    await Reject("denied").ConfigureAwait(false);
                }

                return;
            }

            var token = RandomNumberGenerator.GetBytes(32);
            try
            {
                _registry.Upsert(request.DeviceId, request.DeviceName, token, _clock.UtcNow);
                _saveRegistry();
                await writer.SendAsync(MessageType.PairAccept, Messages.ToJson(new PairAcceptMsg(Convert.ToBase64String(token))), ct).ConfigureAwait(false);
                _log($"ペアリングした: {LogName(request.DeviceName)}");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(token);
            }
        }
        finally
        {
            window.End();
        }
    }

    /// <summary>ペアリングの間に端末から何か来るか切れたら、決めるのを取り消す。端末の側で終わったなら真、こちらが読みを取り消したなら偽。</summary>
    private static async Task<bool> WatchForCloseAsync(Stream stream, CancellationTokenSource decision)
    {
        var lost = true;
        try
        {
            await FrameCodec.ReadAsync(stream, MaxBeforeAuth, decision.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or FormatException or FrameTooLargeException or EndOfStreamException)
        {
            // 切れた・読めない物が来た
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            lost = false; // 時間切れ・受け付けを閉じた・サーバーを止めた
        }

        try
        {
            await decision.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // ペアリングの処理はもう終わっている(接続を閉じたので読みが終わった)
        }

        return lost;
    }

    private byte[] Ack(bool ok, string? reason) =>
        Messages.ToJson(new HelloAckMsg(ok, reason, Identity.PcInstanceId, _options.PcName, _options.AppVersion, TouchEnabled: false, ok && Port is > 0 and var port ? port : null));

    private static byte[]? DecodeBase64(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var buffer = new byte[text.Length];
        return Convert.TryFromBase64String(text, buffer, out var written) ? buffer[..written] : null;
    }

    /// <summary>つないでいる端末に Bye(user) を送って切る(画面の「切断」)。</summary>
    public Task DisconnectAsync() => Active?.CloseAsync("user") ?? Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        Interlocked.Exchange(ref _listener, null)?.Stop();
        if (Interlocked.Exchange(ref _discovery, null) is { } discovery)
        {
            await discovery.DisposeAsync().ConfigureAwait(false);
        }

        Interlocked.Exchange(ref _pairing, null)?.Dispose();
        if (Active is { } active)
        {
            await active.CloseAsync("shutdown").ConfigureAwait(false);
        }

        Task[] pending;
        lock (_connections)
        {
            pending = [.. _connections];
        }

        try
        {
            await Task.WhenAll([.. pending, _acceptLoop ?? Task.CompletedTask]).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 終わらない接続があっても、終了は止めない(_stop は取り消し済みなので、残りはそのうち止まる)
            _log("5 秒で閉じ終わらない接続を残して終わる");
        }

        foreach (var created in _createdIdentities)
        {
            created.Dispose();
        }
    }

    private sealed class PairingWindow(Func<PairingPrompt, CancellationToken, Task<bool>> decide, TimeSpan length) : IDisposable
    {
        private readonly CancellationTokenSource _open = new(length);
        private int _busy;

        public bool IsOpen => !_open.IsCancellationRequested;

        public CancellationToken Token => _open.Token;

        public Task<bool> Decide(PairingPrompt prompt, CancellationToken ct) => decide(prompt, ct);

        public bool TryBegin() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;

        public void End() => Volatile.Write(ref _busy, 0);

        // CTS は Dispose しない(処理中の要求が Token を持っている)。取り消すだけ
        public void Dispose() => _open.Cancel();
    }

    /// <summary>ログに書く端末の名前・理由: 相手が決められる文字なので、制御文字と書式の文字(U+202E など)を落として 64 文字までにする。</summary>
    internal static string LogName(string? name, string empty = "(名前なし)")
    {
        // 文字の組(絵文字など)の途中で切らないよう、Rune で数える
        var clean = string.Concat((name ?? "").EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r)
            is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)).Take(64)).Trim();
        return clean.Length == 0 ? empty : clean;
    }
}