// 多重起動の防止: ユーザーごとの名前付き Mutex を持てた方だけが動く。2 つ目は名前付きのイベントで先の方へ「前に出して」と合図して終わる。
// 名前は Local\CamPane-<ユーザーの SID>(確かめでは別の名前を渡す)。合図を受けたら activated を(スレッドプールから)呼ぶ。
// TabSpan v0.4.0 の SingleInstance.cs から写した。
using System.Security.Principal;

namespace CamPane.Platform;

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly RegisteredWaitHandle _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle signal, Action activated)
    {
        _mutex = mutex;
        _signal = signal;
        _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => activated(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public static string DefaultName => $@"Local\CamPane-{WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName}";

    /// <summary>先に動いている物が無ければ持ち主になって返す。あれば合図を送って null。</summary>
    public static SingleInstance? TryAcquire(string name, Action activated)
    {
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        if (!createdNew)
        {
            signal.Set();
            signal.Dispose();
            mutex.Dispose();
            return null;
        }

        return new SingleInstance(mutex, signal, activated);
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _signal.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
