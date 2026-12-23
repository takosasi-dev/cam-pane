// 寿命の間回す輪の受け皿(Loops)の確かめ: 思わぬ例外で止まっても、ログに残してやり直す。例外の文はログに書かない。取り消せばすぐ戻る。
// DeskSlate 40b8e0e の同じ名前の試験から写した。
using System.Collections.Concurrent;

namespace CamPane.Core.Tests;

public sealed class LoopsTests
{
    private readonly ConcurrentQueue<string> _log = new();

    [Fact]
    public async Task 思わぬ例外で止まっても_ログに残してやり直し_取り消しで戻る()
    {
        using var stop = new CancellationTokenSource();
        var starts = 0;
        var running = new TaskCompletionSource();
        var keep = Loops.KeepAsync("見本の輪", async ct =>
        {
            if (++starts < 3)
            {
                await Task.Yield();
                throw new InvalidOperationException("ひみつの文字");
            }

            running.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }, _log.Enqueue, stop.Token, TimeSpan.FromMilliseconds(5));

        await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.CancelAsync();
        await keep.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, starts);
        Assert.Equal(2, _log.Count);
        Assert.All(_log, line =>
        {
            Assert.StartsWith("見本の輪が止まったので、やり直す: InvalidOperationException (", line, StringComparison.Ordinal);
            Assert.DoesNotContain("ひみつ", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task 自分で終わった輪は_やり直さない()
    {
        var starts = 0;
        await Loops.KeepAsync("見本の輪", _ =>
        {
            starts++;
            return Task.CompletedTask;
        }, _log.Enqueue, CancellationToken.None, TimeSpan.FromMilliseconds(5));

        Assert.Equal((1, 0), (starts, _log.Count));
    }

    [Fact]
    public async Task やり直しを待っている間でも_取り消せばすぐ戻り_止めている途中の失敗は書かない()
    {
        using var stop = new CancellationTokenSource();
        var keep = Loops.KeepAsync("見本の輪", _ => throw new InvalidOperationException(), _log.Enqueue, stop.Token, TimeSpan.FromMinutes(5));
        Assert.Single(_log);
        await stop.CancelAsync();
        await keep.WaitAsync(TimeSpan.FromSeconds(10));

        using var stopping = new CancellationTokenSource();
        await Loops.KeepAsync("見本の輪", async _ =>
        {
            await stopping.CancelAsync();
            throw new InvalidOperationException();
        }, _log.Enqueue, stopping.Token).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(_log);
    }

    [Fact]
    public void 例外の書き方は_型と場所だけで_包まれていれば元の物()
    {
        static void Fail() => throw new FormatException("ひみつの文字");
        var ex = Assert.Throws<FormatException>(Fail);
        var text = Loops.Describe(new InvalidOperationException("外側のひみつ", ex));

        Assert.StartsWith("InvalidOperationException <- FormatException (", text, StringComparison.Ordinal);
        Assert.Contains("Fail", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ひみつ", text, StringComparison.Ordinal);
    }
}
