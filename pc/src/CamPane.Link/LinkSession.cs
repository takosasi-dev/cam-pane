// 認証の済んだ 1 本のセッション: 1 秒ごとの Ping と 5 秒の Pong の時間切れ、受けた枠の振り分け(知らない type は読み飛ばす)、Bye。
// 書き込みは FrameWriter の 1 本にまとめ、PC から送ってよい type だけを通す(CamPane の INV-6・AC-5)。映像の枠は Incoming で外へ回す。
// DeskSlate 9965eec から写し、40b8e0e までの直しを合わせた(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
using System.Net;
using System.Threading.Channels;
using CamPane.Core;

namespace CamPane.Link;

/// <summary>1 本の流れへの書き込みを 1 つずつにする。PC から送ってよい枠だけを通す(INV-6)。</summary>
internal sealed class FrameWriter(Stream stream)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async ValueTask SendAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (!Messages.PcMaySend(type, payload.Span))
        {
            throw new InvalidOperationException($"PC から {type} は送らない(INV-6)");
        }

        var bytes = FrameCodec.Encode((byte)type, payload.Span);
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        var write = WriteAsync(bytes);
        try
        {
            await write.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // もう誰も待たない。流れを閉じると失敗して終わるので、忘れた失敗として残さない
            _ = write.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>
    /// 書き始めた枠は取り消さない(待つのをやめるだけ)。暗号の後・送る前に取り消すと、相手は後の枠(終わりの Bye など)を読めなくなる。
    /// 相手が受け取らずに詰まった時は、流れを閉じると終わる。
    /// </summary>
    private async Task WriteAsync(byte[] bytes)
    {
        try
        {
            await stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
            await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>断りや Bye のように、届かなくてもよい枠を 1 秒だけ試す。</summary>
    public async ValueTask TrySendAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            await SendAsync(type, payload, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 相手が先に閉じた。閉じる処理はこのまま続ける
        }
    }
}

public sealed class LinkSession
{
    /// <summary>Bye を送った後、端末が閉じるのを待つ長さ。</summary>
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(1);

    private readonly Stream _stream;
    private readonly FrameWriter _writer;
    private readonly SessionMachine _machine;
    private readonly LinkOptions _options;
    private readonly IClock _clock;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _closing = new();
    private readonly Channel<Frame> _incoming = Channel.CreateBounded<Frame>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closeDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _readEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastPongUs;
    private int _closed;

    internal LinkSession(Stream stream, FrameWriter writer, IPAddress remote, HelloMsg hello, SessionMachine machine, LinkOptions options, IClock clock, Action<string> log)
    {
        _stream = stream;
        _writer = writer;
        _machine = machine;
        _options = options;
        _clock = clock;
        _log = log;
        Hello = hello;
        IsUsb = IPAddress.IsLoopback(remote);
    }

    public HelloMsg Hello { get; }

    public string DeviceName => Hello.DeviceName;

    /// <summary>リモートがループバックなら USB(adb reverse)、それ以外は LAN。</summary>
    public bool IsUsb { get; }

    /// <summary>Ping/Pong から出した往復の時間と時計のずれ(RttUs・OffsetUs)。</summary>
    public LatencyStats Latency { get; } = new();

    /// <summary>Link が扱わない端末からの枠(StreamConfig・VideoFrame)。256 件を超えると古い方から捨てる。セッションが終わると閉じる。</summary>
    public ChannelReader<Frame> Incoming => _incoming.Reader;

    /// <summary>セッションが終わるときに取り消される。</summary>
    public CancellationToken Closing => _closing.Token;

    /// <summary>後片付け(デコーダーを閉じるなど)まで済み、LinkServer.Active から外れたら終わる。</summary>
    internal Task Ended => _ended.Task;

    internal void MarkEnded() => _ended.TrySetResult();

    /// <summary>枠を 1 つ送る。認証の後にしか、この口は無い(INV-4)。</summary>
    public ValueTask SendAsync(MessageType type, ReadOnlyMemory<byte> payload, CancellationToken ct) => _writer.SendAsync(type, payload, ct);

    /// <summary>
    /// Bye(reason) を送り、端末が閉じるのを 1 秒まで待って閉じる。reason が null なら送らずにすぐ閉じる。何度呼んでもよく、どの呼び出しも閉じ終わってから戻る
    /// (先に戻ると、呼んだ側が接続を片付けてしまい、もう一方が送っている途中の Bye が届かない)。
    /// </summary>
    public async Task CloseAsync(string? reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            await _closeDone.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            if (reason is not null)
            {
                _log($"Bye({reason}) を送って閉じる");
                await _writer.TrySendAsync(MessageType.Bye, Messages.ToJson(new ReasonMsg(reason)), CancellationToken.None).ConfigureAwait(false);
            }

            await _closing.CancelAsync().ConfigureAwait(false);
            _machine.Close(); // 上より後: ReadLoopAsync が、閉じる途中に届いた枠と、おかしな枠を見分けられるように
            _incoming.Writer.TryComplete();
            if (reason is not null)
            {
                // 読み残したまま閉じると RST になり、送った Bye も端末に届く前に捨てられる。その間に届いた物は ReadLoopAsync が読み捨てる
                await Task.WhenAny(_readEnded.Task, Task.Delay(GoodbyeTimeout)).ConfigureAwait(false);
            }

            await _stream.DisposeAsync().ConfigureAwait(false); // 読みと書きの待ちを終わらせる
        }
        finally
        {
            _closeDone.SetResult();
        }
    }

    internal async Task RunAsync(Func<LinkSession, CancellationToken, Task> handler, CancellationToken serverCt)
    {
        Volatile.Write(ref _lastPongUs, _clock.NowUs);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(serverCt, _closing.Token);
        var tasks = new[] { ReadLoopAsync(), PingLoopAsync(link.Token), RunHandlerAsync(handler, link.Token) };
        await Task.WhenAny(tasks).ConfigureAwait(false);
        await CloseAsync(serverCt.IsCancellationRequested ? "shutdown" : null).ConfigureAwait(false);
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task RunHandlerAsync(Func<LinkSession, CancellationToken, Task> handler, CancellationToken ct)
    {
        try
        {
            await handler(this, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // 外の処理(映像)の失敗でアプリを落とさない。ログに残してセッションを閉じる
        catch (Exception ex)
        {
            _log($"セッションの処理が止まった: {Loops.Describe(ex)}");
        }
#pragma warning restore CA1031
    }

    /// <summary>流れが閉じるまで読む(取り消しでは止めない: Bye を送った後も、端末が閉じるまで読み捨てる)。</summary>
    private async Task ReadLoopAsync()
    {
        var unknown = new HashSet<byte>(); // 種類ごとに 1 回だけログに書く(新しい端末が、続けて送ってくるかもしれない)
        try
        {
            while (await FrameCodec.ReadAsync(_stream, CancellationToken.None).ConfigureAwait(false) is { } f)
            {
                if (!Enum.IsDefined((MessageType)f.Type))
                {
                    if (unknown.Add(f.Type))
                    {
                        _log($"知らない type 0x{f.Type:X2} の枠を読み飛ばした");
                    }

                    continue;
                }

                var type = (MessageType)f.Type;
                if (!_machine.Accepts(type))
                {
                    if (_closing.IsCancellationRequested)
                    {
                        continue;
                    }

                    _log($"認証の後に受けない {type} が来たので閉じる");
                    return;
                }

                switch (type)
                {
                    case MessageType.Pong:
                        var (t1, t2) = Messages.ParsePong(f.Payload.Span);
                        var now = _clock.NowUs;
                        Latency.AddPong(t1, t2, now);
                        Volatile.Write(ref _lastPongUs, now);
                        break;
                    case MessageType.Bye:
                        _log($"端末から Bye を受けた: {LinkServer.LogName(ReasonOf(f))}");
                        return;
                    default:
                        _incoming.Writer.TryWrite(f);
                        break;
                }
            }

            if (!_closing.IsCancellationRequested)
            {
                _log("端末が接続を閉じた");
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or FormatException or FrameTooLargeException or OperationCanceledException or ObjectDisposedException)
        {
            if (!_closing.IsCancellationRequested)
            {
                _log($"受信を止めた: {ex.GetType().Name}: {ex.Message}");
            }
        }
        finally
        {
            _readEnded.TrySetResult();
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        var timeoutUs = (long)_options.PongTimeout.TotalMicroseconds;
        try
        {
            while (true)
            {
                await Task.Delay(_options.PingInterval, ct).ConfigureAwait(false);
                if (_clock.NowUs - Volatile.Read(ref _lastPongUs) > timeoutUs)
                {
                    _log($"{_options.PongTimeout.TotalSeconds:0} 秒 Pong が来ないので閉じる");
                    return;
                }

                // 書き込みが詰まって Pong の時間切れまで送れなければ、それも切れたと見る
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(_options.PongTimeout);
                await SendAsync(MessageType.Ping, Messages.Ping(_clock.NowUs), limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (!ct.IsCancellationRequested)
            {
                _log($"Ping を送れないので閉じる: {ex.GetType().Name}");
            }
        }
    }

    private static string ReasonOf(Frame f)
    {
        try
        {
            return Messages.FromJson<ReasonMsg>(f.Payload.Span).Reason;
        }
        catch (FormatException)
        {
            return "(読めない)";
        }
    }
}
