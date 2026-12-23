// 枠の書き込み(FrameWriter): 相手が受け取らずに詰まり、待つのをやめた後の始末。DeskSlate 40b8e0e の同じ名前の試験から写した。
using System.Net;
using System.Runtime.CompilerServices;
using CamPane.Core;

namespace CamPane.Link.Tests;

public sealed class FrameWriterTests
{
    private const string Cut = "詰まっていた書き込みが切れた(試験)";

    [Fact]
    public async Task A_write_that_breaks_after_we_stopped_waiting_leaves_no_forgotten_failure()
    {
        var forgotten = 0;
        void Note(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.InnerExceptions.Any(x => x.Message == Cut)) // ほかの試験の物は数えない
            {
                Interlocked.Increment(ref forgotten);
            }
        }

        TaskScheduler.UnobservedTaskException += Note;
        try
        {
            await StopWaitingThenBreakAsync();
            for (var i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Equal(0, forgotten);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Note;
        }
    }

    /// <summary>閉じる口を 2 か所が同時に呼んだ時(切断のボタンと終了など)、後の方が先に戻ると、呼んだ側が接続を片付けて、書きかけの Bye が届かない。</summary>
    [Fact]
    public async Task The_second_close_does_not_return_before_the_first_one_is_done()
    {
        await using var stream = new StuckStream();
        var session = new LinkSession(stream, new FrameWriter(stream), IPAddress.Loopback, FakeDevice.Hello("dev-1", null), new SessionMachine(), new LinkOptions(), SystemClock.Instance, _ => { });
        var first = session.CloseAsync("user"); // Bye の書き込みが詰まっている
        var second = session.CloseAsync("shutdown");
        Assert.Equal((false, false), (first.IsCompleted, second.IsCompleted));
        stream.Break();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task StopWaitingThenBreakAsync()
    {
        await using var stream = new StuckStream();
        var writer = new FrameWriter(stream);
        using var cancel = new CancellationTokenSource();
        var send = writer.SendAsync(MessageType.Ping, Messages.Ping(1), cancel.Token).AsTask();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);

        // 書き終わるまでは、次の枠を割り込ませない(途中まで書いた枠の後ろに混ざる)
        await writer.TrySendAsync(MessageType.Bye, default, CancellationToken.None);
        Assert.Equal(1, stream.Writes);
        stream.Break();
        await writer.SendAsync(MessageType.Ping, Messages.Ping(2), CancellationToken.None);
        Assert.Equal(2, stream.Writes);
    }

    /// <summary>1 回目の書き込みだけ、Break まで終わらない流れ。</summary>
    private sealed class StuckStream : MemoryStream
    {
        private readonly TaskCompletionSource _stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Writes { get; private set; }

        public void Break() => _stuck.SetException(new IOException(Cut));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ++Writes == 1 ? new ValueTask(_stuck.Task) : ValueTask.CompletedTask;
    }
}
