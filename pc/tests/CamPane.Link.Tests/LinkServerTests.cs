// ループバックの TLS で、偽の端末とサーバーのやり取り(ペアリング → Hello → Ping/Pong、busy、遮断、受け付けの時間切れ、usb_only)を確かめる。
// CamPane で足した物: app の無い・違う Hello(CamPane の AC-1)、認証の前の StreamConfig・VideoFrame(AC-2)、PC から送れる type(AC-5)。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CamPane.Core;

namespace CamPane.Link.Tests;

public sealed class LinkServerTests
{
    [Fact]
    public async Task Pairing_then_hello_then_ping_pong()
    {
        var sessionStarted = new TaskCompletionSource<LinkSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = Harness.Start((s, ct) =>
        {
            sessionStarted.TrySetResult(s);
            return Task.Delay(Timeout.Infinite, ct);
        });
        string? shownOnPc = null;
        using var window = h.Server.OpenPairing((prompt, _) =>
        {
            shownOnPc = prompt.Code;
            return Task.FromResult(true);
        });

        // ペアリング
        const string deviceId = "6f1c2d4e-0000-4000-8000-000000000001";
        byte[] token;
        await using (var d = await h.ConnectAsync())
        {
            var clientNonce = RandomNumberGenerator.GetBytes(16);
            await d.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, deviceId, "偽の端末", Convert.ToBase64String(clientNonce)));
            var challenge = await d.ReadJsonAsync<PairChallengeMsg>(MessageType.PairChallenge);
            Assert.Equal(h.Identity.PcInstanceId, challenge.PcInstanceId);
            var shownOnDevice = PairingCode.Compute(d.CertDer, deviceId, clientNonce, Convert.FromBase64String(challenge.ServerNonce));
            token = Convert.FromBase64String((await d.ReadJsonAsync<PairAcceptMsg>(MessageType.PairAccept)).Token);
            Assert.Equal(shownOnDevice, shownOnPc);
            Assert.Equal(32, token.Length);
            Assert.Null(await d.ReadAsync()); // PC が閉じる
        }

        Assert.Single(h.Registry.Entries);
        Assert.True(h.Saves >= 1);

        // Hello → HelloAck → Ping/Pong
        await using (var d = await h.ConnectAsync())
        {
            await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello(deviceId, token));
            var ack = await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck);
            Assert.True(ack.Ok);
            Assert.Equal(h.Identity.PcInstanceId, ack.PcInstanceId);
            var session = await sessionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(session.IsUsb);
            Assert.Same(session, h.Server.Active);

            var ping = await d.ReadAsync();
            Assert.Equal((byte)MessageType.Ping, ping!.Value.Type);
            var t1 = Messages.ParsePing(ping.Value.Payload.Span);
            await d.SendAsync(MessageType.Pong, Messages.Pong(t1, 123));
            await WaitUntil(() => session.Latency.RttUs is not null);

            await d.SendJsonAsync(MessageType.Bye, new ReasonMsg("user"));
            await WaitUntil(() => h.Server.Active is null);
        }

        // AC-31: ログにトークンも秘密鍵も出ていない
        var all = string.Join("\n", h.Logs);
        Assert.DoesNotContain(Convert.ToBase64String(token), all, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString(token), all, StringComparison.OrdinalIgnoreCase);
        // 秘密鍵は書き出せない形で読まれているので、identity.bin を解いた PFX から書き出せる形で読み直す
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(h.Identity.FilePath), null, DataProtectionScope.CurrentUser);
        var pfx = plain[(8 + BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(4)))..];
        using var exportable = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        using var key = exportable.GetECDsaPrivateKey()!;
        var secret = key.ExportParameters(includePrivateParameters: true).D!;
        foreach (var bytes in new[] { secret, key.ExportPkcs8PrivateKey(), pfx })
        {
            Assert.DoesNotContain(Convert.ToBase64String(bytes), all, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(bytes), all, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Wrong_token_gets_auth_and_never_a_session_frame()
    {
        var handlerCalls = 0;
        await using var h = Harness.Start(async (s, ct) =>
        {
            Interlocked.Increment(ref handlerCalls);
            await s.SendAsync(MessageType.RequestKeyframe, Array.Empty<byte>(), ct);
        });
        h.AddDevice("dev-1");

        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", RandomNumberGenerator.GetBytes(32)));
        var types = new List<byte>();
        while (await d.ReadAsync() is { } f)
        {
            types.Add(f.Type);
        }

        Assert.Equal([(byte)MessageType.HelloAck], types);
        Assert.Equal(0, handlerCalls);
        Assert.Null(h.Server.Active);
    }

    [Fact]
    public async Task Hello_without_token_and_unknown_device_get_auth()
    {
        await using var h = Harness.Start();
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("nobody", null));
        var ack = await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck);
        Assert.Equal((false, "auth"), (ack.Ok, ack.Reason));
    }

    [Fact]
    public async Task Too_large_frame_closes_without_waiting_for_the_body()
    {
        await using var h = Harness.Start();
        await using var d = await h.ConnectAsync();
        var header = new byte[5];
        header[0] = (byte)MessageType.Hello;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(1), FrameCodec.MaxPayload + 1);
        await d.Stream.WriteAsync(header);
        await d.Stream.FlushAsync();
        Assert.Null(await d.ReadAsync(timeoutMs: 3000)); // 中身を送らないまま閉じられる
    }

    [Fact]
    public async Task Second_hello_while_streaming_gets_busy()
    {
        await using var h = Harness.Start();
        var t1 = h.AddDevice("dev-1");
        var t2 = h.AddDevice("dev-2");
        await using var first = await h.ConnectAsync();
        await first.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", t1));
        Assert.True((await first.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);

        await using var second = await h.ConnectAsync();
        await second.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-2", t2));
        var ack = await second.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck);
        Assert.Equal((false, "busy"), (ack.Ok, ack.Reason));
        Assert.Null(await second.ReadAsync());
    }

    [Fact]
    public async Task Unknown_type_is_skipped_and_version_is_checked()
    {
        await using var h = Harness.Start();
        await using var d = await h.ConnectAsync();
        await d.SendAsync((MessageType)0x7E, [1, 2, 3]);
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", null, version: 2));
        var ack = await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck);
        Assert.Equal((false, "version"), (ack.Ok, ack.Reason));
        Assert.Contains(h.Logs, l => l.Contains("0x7E", StringComparison.Ordinal));
    }

    // CamPane の AC-1: app の無い Hello と、app が tabspan の Hello に reason=version。トークンが正しくても通さない
    [Theory]
    [InlineData(null)]
    [InlineData("tabspan")]
    [InlineData("deskslate")]
    [InlineData("CamPane")]
    public async Task Hello_without_app_or_with_another_app_gets_version(string? app)
    {
        var handlerCalls = 0;
        await using var h = Harness.Start((_, ct) =>
        {
            Interlocked.Increment(ref handlerCalls);
            return Task.Delay(Timeout.Infinite, ct);
        });
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token, app: app));
        var ack = await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck);
        Assert.Equal((false, "version"), (ack.Ok, ack.Reason));
        Assert.Null(await d.ReadAsync());
        Assert.Equal(0, handlerCalls);
        Assert.Null(h.Server.Active);
    }

    // CamPane の AC-2(INV-5): 認証の前に来た StreamConfig と VideoFrame では、偽のデコーダーを 1 回も呼ばずに閉じる
    [Theory]
    [InlineData(MessageType.StreamConfig)]
    [InlineData(MessageType.VideoFrame)]
    public async Task AC2_video_before_auth_closes_without_touching_the_decoder(MessageType first)
    {
        var decoders = new CountingDecoders();
        await using var h = Harness.Start(Receive(decoders));
        await using var d = await h.ConnectAsync();
        await d.SendAsync(first, first == MessageType.StreamConfig ? Config() : KeyFrame(0));
        await TrySendVideoAsync(d);
        Assert.Null(await d.ReadAsync()); // 何も返さずに閉じる
        Assert.Equal((0, 0), (decoders.Created, decoders.Decodes));
        Assert.Null(h.Server.Active);
    }

    [Fact]
    public async Task AC2_video_after_a_wrong_token_never_reaches_the_decoder()
    {
        var decoders = new CountingDecoders();
        await using var h = Harness.Start(Receive(decoders));
        h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", RandomNumberGenerator.GetBytes(32)));
        await TrySendVideoAsync(d);
        while (await d.ReadAsync() is { } f)
        {
            // 断りの返事。PC は映像を読まずに閉じるので、届かないこともある(理由は Wrong_token_gets_auth_and_never_a_session_frame が見る)
            Assert.Equal("auth", Messages.FromJson<HelloAckMsg>(f.Payload.Span).Reason);
        }

        Assert.Equal((0, 0), (decoders.Created, decoders.Decodes));
    }

    [Fact]
    public async Task 認証の後の映像はデコーダーに届き_範囲の外の_StreamConfig_は_Bye_decoder()
    {
        var decoders = new CountingDecoders();
        await using var h = Harness.Start(Receive(decoders));
        var token = h.AddDevice("dev-1");
        await using (var d = await h.ConnectAsync())
        {
            await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
            Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
            await TrySendVideoAsync(d);
            await WaitUntil(() => decoders.Decodes >= 2); // SPS・PPS と、キーフレーム
            await d.SendAsync(MessageType.StreamConfig, Config(width: 5000));
            Assert.Equal("decoder", await ReadByeAsync(d));
        }

        await WaitUntil(() => h.Server.Active is null);
    }

    [Fact]
    public async Task AC5_PC_から送らない_type_と_stop_でない_Notice_は書き込み口で断る()
    {
        var tried = new TaskCompletionSource<Exception?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = Harness.Start(async (s, ct) =>
        {
            async Task<Exception?> Try(MessageType t, byte[] p)
            {
                try
                {
                    await s.SendAsync(t, p, ct);
                    return null;
                }
                catch (InvalidOperationException ex)
                {
                    return ex;
                }
            }

            tried.TrySetResult([
                await Try(MessageType.StreamConfig, Config()),
                await Try(MessageType.VideoFrame, KeyFrame(0)),
                await Try(MessageType.Notice, """{"kind":"touchEnabled","value":true}"""u8.ToArray()),
                await Try(MessageType.Hello, Messages.ToJson(FakeDevice.Hello("x", null))),
                await Try(MessageType.Notice, Messages.StopNotice()),
                await Try(MessageType.RequestKeyframe, []),
                await Try(MessageType.Stats, Messages.ToJson(new StatsMsg(1, 0, 0))),
            ]);
            await Task.Delay(Timeout.Infinite, ct);
        });
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        var results = await tried.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(results[..4], r => Assert.IsType<InvalidOperationException>(r));
        Assert.All(results[4..], Assert.Null);
        var seen = new List<MessageType>();
        while (seen.Count < 3 && await d.ReadAsync(timeoutMs: 3000) is { } f) // ReadAsync が type を確かめる
        {
            if (f.Type != (byte)MessageType.Ping)
            {
                seen.Add((MessageType)f.Type);
            }
        }

        Assert.Equal([MessageType.Notice, MessageType.RequestKeyframe, MessageType.Stats], seen);
    }

    /// <summary>偽のデコーダーを作った数と、Decode を呼んだ数。</summary>
    internal sealed class CountingDecoders
    {
        private int _created, _decodes;

        public int Created => Volatile.Read(ref _created);

        public int Decodes => Volatile.Read(ref _decodes);

        public IVideoDecoder Create()
        {
            Interlocked.Increment(ref _created);
            return new Decoder(this);
        }

        private sealed class Decoder(CountingDecoders owner) : IVideoDecoder
        {
            public void Decode(ReadOnlySpan<byte> accessUnit, long timestampUs, DecodedPicture onPicture) => Interlocked.Increment(ref owner._decodes);

            public void Dispose()
            {
            }
        }
    }

    /// <summary>App と同じ形で、セッションの枠を映像の受け手に渡す。</summary>
    internal static Func<LinkSession, CancellationToken, Task> Receive(CountingDecoders decoders) => async (s, ct) =>
    {
        using var receiver = new StreamReceiver((t, p, c) => s.SendAsync(t, p, c), decoders.Create, SystemClock.Instance, () => s.Latency.OffsetUs, _ => { });
        await foreach (var f in s.Incoming.ReadAllAsync(ct))
        {
            if (await receiver.OnFrameAsync(f, ct) is { } reason)
            {
                await s.CloseAsync(reason);
                return;
            }
        }
    };

    internal static byte[] Config(int width = 1280) => Messages.ToJson(new StreamConfigMsg(width, 720, 30, "baseline",
        Convert.ToBase64String(Convert.FromHexString("6742e033ab402802dc80")), Convert.ToBase64String(Convert.FromHexString("28ee3c80")), "back", 0));

    internal static byte[] KeyFrame(uint seq) => Messages.VideoFrame(seq, true, 0, 0, [0, 0, 0, 1, 0x65, 0x88, 0x84]);

    /// <summary>StreamConfig とキーフレームを送る。PC が先に閉じていれば黙る。</summary>
    private static async Task TrySendVideoAsync(FakeDevice d)
    {
        try
        {
            await d.SendAsync(MessageType.StreamConfig, Config());
            await d.SendAsync(MessageType.VideoFrame, KeyFrame(0));
        }
        catch (IOException)
        {
            // 閉じられた
        }
    }

    private static async Task<string?> ReadByeAsync(FakeDevice d)
    {
        while (await d.ReadAsync() is { } f)
        {
            if (f.Type == (byte)MessageType.Bye)
            {
                return Messages.FromJson<ReasonMsg>(f.Payload.Span).Reason;
            }
        }

        return null;
    }

    /// <summary>端末が送り続けていて、読むのが少し遅れても、Bye は届く(読み残したまま閉じると RST になり、送った Bye ごと捨てられる)。</summary>
    [Fact]
    public async Task The_goodbye_arrives_while_the_tablet_keeps_sending()
    {
        await using var h = Harness.Start();
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        using var stop = new CancellationTokenSource();
        var sending = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await d.SendAsync(MessageType.VideoFrame, new byte[64 * 1024]);
            }
        });
        await Task.Delay(50);
        var closing = h.Server.DisconnectAsync();
        await Task.Delay(200); // 間に adb が入る時や、端末が忙しい時
        Assert.Equal("user", await ReadByeAsync(d));
        await stop.CancelAsync();
        await sending;
        await d.DisposeAsync();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Pair_request_when_not_accepting()
    {
        await using var h = Harness.Start();
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, "dev-1", "偽の端末", Convert.ToBase64String(new byte[16])));
        Assert.Equal("not_accepting", (await d.ReadJsonAsync<ReasonMsg>(MessageType.PairReject)).Reason);
    }

    [Fact]
    public async Task Pairing_window_times_out_with_denied()
    {
        await using var h = Harness.Start();
        using var window = h.Server.OpenPairing((_, ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => true, TaskScheduler.Default), TimeSpan.FromMilliseconds(500));
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, "dev-1", "偽の端末", Convert.ToBase64String(new byte[16])));
        await d.ReadJsonAsync<PairChallengeMsg>(MessageType.PairChallenge);
        Assert.Equal("denied", (await d.ReadJsonAsync<ReasonMsg>(MessageType.PairReject)).Reason);
        Assert.Empty(h.Registry.Entries);
    }

    [Fact]
    public async Task Pairing_when_full_and_second_request_busy()
    {
        await using var h = Harness.Start();
        var release = new TaskCompletionSource<bool>();
        using var window = h.Server.OpenPairing((_, _) => release.Task);

        await using var first = await h.ConnectAsync();
        await first.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, "dev-a", "a", Convert.ToBase64String(new byte[16])));
        await first.ReadJsonAsync<PairChallengeMsg>(MessageType.PairChallenge);

        await using var second = await h.ConnectAsync();
        await second.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, "dev-b", "b", Convert.ToBase64String(new byte[16])));
        Assert.Equal("busy", (await second.ReadJsonAsync<ReasonMsg>(MessageType.PairReject)).Reason);
        release.SetResult(false);
        Assert.Equal("denied", (await first.ReadJsonAsync<ReasonMsg>(MessageType.PairReject)).Reason);

        for (var i = 0; i < DeviceRegistry.MaxDevices; i++)
        {
            h.AddDevice($"dev-{i}");
        }

        await using var eleventh = await h.ConnectAsync();
        await eleventh.SendJsonAsync(MessageType.PairRequest, new PairRequestMsg(1, "dev-new", "x", Convert.ToBase64String(new byte[16])));
        Assert.Equal("full", (await eleventh.ReadJsonAsync<ReasonMsg>(MessageType.PairReject)).Reason);
    }

    [Fact]
    public async Task Pair_request_from_lan_gets_usb_only()
    {
        // TLS の後の扱いだけを、平文のソケットと LAN のアドレスで確かめる(AC-5)
        await using var h = Harness.Start();
        using var window = h.Server.OpenPairing((_, _) => Task.FromResult(true));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptTcpClientAsync();
        var serve = h.Server.ServeAsync(server.GetStream(), IPAddress.Parse("192.168.10.20"), CancellationToken.None);

        var stream = client.GetStream();
        await FrameCodec.WriteAsync(stream, (byte)MessageType.PairRequest,
            Messages.ToJson(new PairRequestMsg(1, "dev-lan", "x", Convert.ToBase64String(new byte[16]))), CancellationToken.None);
        var f = await FrameCodec.ReadAsync(stream, CancellationToken.None);
        Assert.Equal((byte)MessageType.PairReject, f!.Value.Type);
        Assert.Equal("usb_only", Messages.FromJson<ReasonMsg>(f.Value.Payload.Span).Reason);
        await serve;
        Assert.Empty(h.Registry.Entries);
    }

    [Fact]
    public async Task Five_failures_block_the_address()
    {
        var clock = new FakeClock();
        await using var h = Harness.Start(clock: clock);
        for (var i = 0; i < AuthThrottle.MaxFailures; i++)
        {
            await using var d = await h.ConnectAsync();
            await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("nobody", new byte[32]));
            Assert.Equal("auth", (await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Reason);
        }

        await using (var blocked = await h.ConnectAsync())
        {
            Assert.Equal("blocked", (await blocked.ReadJsonAsync<ReasonMsg>(MessageType.Bye)).Reason);
        }

        clock.NowUs += 61_000_000;
        await using var after = await h.ConnectAsync();
        await after.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("nobody", new byte[32]));
        Assert.Equal("auth", (await after.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Reason);
    }

    [Fact]
    public async Task One_failed_accept_does_not_stop_listening()
    {
        // 待っている間に相手が消えると、受ける側に例外が来る。それで待ち受けをやめると、アプリを起動し直すまでつながらない
        var calls = 0;
        await using var h = Harness.Start(options: new LinkOptions
        {
            Accept = (l, ct) => calls++ < 2 ? throw new SocketException((int)SocketError.ConnectionReset) : l.AcceptTcpClientAsync(ct),
        });
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        Assert.Single(h.Logs, l => l.Contains("ConnectionReset", StringComparison.Ordinal)); // 続けて失敗しても 1 行だけ
    }

    [Fact]
    public async Task A_device_list_that_cannot_be_saved_does_not_keep_the_tablet_out()
    {
        await using var h = Harness.Start();
        var token = h.AddDevice("dev-1");
        h.OnSave = () => throw new IOException("ディスクがいっぱい(偽)"); // 最後に使った時刻の保存
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
    }

    [Theory]
    [InlineData(true)] // 映像を受ける側で起きた
    [InlineData(false)] // 接続の側で起きた。受けないまま残ると、終了の時に DisposeAsync が投げ、AppHost の残りの後片付け(reverse を外す・台帳の保存)が飛ぶ
    public async Task An_unexpected_failure_is_logged_without_its_text_and_does_not_break_the_shutdown(bool inHandler)
    {
        await using var h = Harness.Start(inHandler ? (_, _) => throw new ArgumentException("ひみつの文字") : null);
        if (!inHandler)
        {
            h.Server.Changed += () => throw new ArgumentException("ひみつの文字");
        }

        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        Assert.Null(await d.ReadAsync());

        await h.Server.DisposeAsync();
        Assert.Single(h.Logs, l => l.Contains("ArgumentException (", StringComparison.Ordinal)); // 型と場所だけ
        Assert.DoesNotContain(h.Logs, l => l.Contains("ひみつ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_same_tablet_replaces_its_own_dead_session()
    {
        // 無線が切れると、PC はしばらく(5 秒)気づかない。その間につなぎ直してきた同じ端末を busy で断らない
        var (live, most) = (0, 0);
        await using var h = Harness.Start(async (_, ct) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref live));
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                await Task.Delay(100, CancellationToken.None); // 後片付け(デコーダーを閉じるなど)
                Interlocked.Decrement(ref live);
            }
        });
        var token = h.AddDevice("dev-1");
        await using var first = await h.ConnectAsync();
        await first.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await first.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        await WaitUntil(() => live == 1);
        var old = h.Server.Active;

        await using var second = await h.ConnectAsync();
        await second.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await second.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        await WaitUntil(() => live == 1);
        Assert.NotSame(old, h.Server.Active);
        Assert.Equal(1, most); // 前の分が片付いてから始める
        while (await first.ReadAsync() is { } f)
        {
            Assert.Equal((byte)MessageType.Ping, f.Type); // 前の線は、断りを送らずに閉じる
        }

        // トークンの合わない接続は、つないでいる端末を追い出せない(閉じ始めてもいない)
        var now = h.Server.Active!;
        await using var forged = await h.ConnectAsync();
        await forged.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", new byte[32]));
        Assert.Equal("auth", (await forged.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Reason);
        Assert.False(now.Closing.IsCancellationRequested);
        Assert.Same(now, h.Server.Active);
    }

    [Fact]
    public async Task No_pong_closes_the_session()
    {
        await using var h = Harness.Start(options: new LinkOptions { PingInterval = TimeSpan.FromMilliseconds(100), PongTimeout = TimeSpan.FromMilliseconds(600) });
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        while (await d.ReadAsync(timeoutMs: 5000) is { } f)
        {
            Assert.Equal((byte)MessageType.Ping, f.Type); // Pong を返さない
        }

        await WaitUntil(() => h.Server.Active is null);
    }

    [Fact]
    public async Task Incoming_frames_reach_the_handler_and_shutdown_sends_bye()
    {
        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = Harness.Start(async (s, ct) =>
        {
            await foreach (var f in s.Incoming.ReadAllAsync(ct))
            {
                received.TrySetResult(f);
            }
        });
        var token = h.AddDevice("dev-1");
        await using var d = await h.ConnectAsync();
        await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
        Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
        await d.SendAsync(MessageType.VideoFrame, KeyFrame(0));
        Assert.Equal((byte)MessageType.VideoFrame, (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).Type);

        await h.DisposeAsync();
        string? bye = null;
        while (await d.ReadAsync() is { } f)
        {
            if (f.Type == (byte)MessageType.Bye)
            {
                bye = Messages.FromJson<ReasonMsg>(f.Payload.Span).Reason;
            }
        }

        Assert.Equal("shutdown", bye);
    }

    /// <summary>枠を送っている最中に終えても、最後の Bye は毎回届く(送りかけの枠を取り消すと相手が後を読めない・閉じる口を 2 か所が同時に呼ぶ、の 2 つの競り合い)。</summary>
    [Fact]
    public async Task Shutdown_sends_bye_even_while_frames_are_being_sent()
    {
        for (var i = 0; i < 20; i++)
        {
            var h = Harness.Start(async (s, ct) =>
            {
                while (true)
                {
                    await s.SendAsync(MessageType.Stats, new byte[200], ct);
                    await Task.Yield();
                }
            }, new LinkOptions { PingInterval = TimeSpan.FromMilliseconds(1) });
            var token = h.AddDevice("dev-1");
            await using var d = await h.ConnectAsync();
            await d.SendJsonAsync(MessageType.Hello, FakeDevice.Hello("dev-1", token));
            Assert.True((await d.ReadJsonAsync<HelloAckMsg>(MessageType.HelloAck)).Ok);
            var last = Task.Run(async () =>
            {
                Frame? before = null;
                while (before?.Type != (byte)MessageType.Bye && await d.ReadAsync() is { } f)
                {
                    before = f;
                }

                await d.DisposeAsync(); // 本物の端末と同じく、Bye を読んだら閉じる
                return before;
            });
            await Task.Delay(i % 10);

            await h.DisposeAsync();

            Assert.Equal((byte)MessageType.Bye, (await last)!.Value.Type);
        }
    }

    [Fact]
    public void Tls_allows_only_12_and_13() =>
        Assert.Equal(System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13, LinkServer.AllowedProtocols);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }
}
