// PC 側のセッションの状態(Hello 待ち → ペアリング中 / 認証済み(Streaming) → 終了)と、状態ごとに端末から受けてよい type。
// 認証済みの間に受けるのは StreamConfig・VideoFrame・Pong・Bye だけ(CamPane の INV-5)。enum に無い type は false(呼ぶ側が先に分ける)。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
namespace CamPane.Core;

public enum SessionState { AwaitingHello, Pairing, Streaming, Closed }

public sealed class SessionMachine
{
    private readonly Lock _lock = new();
    private SessionState _state = SessionState.AwaitingHello;

    public SessionState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    /// <summary>今の状態で、端末から受けてよい type か。PC から端末へ送る type はどの状態でも false。</summary>
    public bool Accepts(MessageType t) => State switch
    {
        SessionState.AwaitingHello => t is MessageType.Hello or MessageType.PairRequest or MessageType.Bye,
        SessionState.Pairing => t is MessageType.Bye,
        // CamPane の INV-5: 映像は認証の済んだ間だけ。認証の前に来たら、呼ぶ側が接続を閉じる(AC-2)
        SessionState.Streaming => t is MessageType.StreamConfig or MessageType.VideoFrame or MessageType.Pong or MessageType.Bye,
        _ => false,
    };

    /// <summary>PairRequest を受け付けた(USB 経由だけ、の確かめは呼ぶ側。INV-5)。AwaitingHello からだけ。</summary>
    public void BeginPairing() => Move(SessionState.AwaitingHello, SessionState.Pairing);

    /// <summary>Hello のトークンが合い、HelloAck(ok=true) を送る。AwaitingHello からだけ。</summary>
    public void Authenticate() => Move(SessionState.AwaitingHello, SessionState.Streaming);

    /// <summary>どの状態からでも終了へ。何度呼んでもよい。</summary>
    public void Close()
    {
        lock (_lock)
        {
            _state = SessionState.Closed;
        }
    }

    private void Move(SessionState from, SessionState to)
    {
        lock (_lock)
        {
            if (_state != from)
            {
                throw new InvalidOperationException($"{_state} から {to} へは移れない");
            }

            _state = to;
        }
    }
}
