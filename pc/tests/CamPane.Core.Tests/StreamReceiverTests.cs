// 映像の受け手を偽のデコーダーと偽の時計で確かめる: StreamConfig の検査と前の VideoFrame を捨てる(AC-3)、
// 復号のエラーで RequestKeyframe・間引き・10 秒に 3 回で Notice(stop)(AC-4)、送る type が決まりの中だけ(AC-5)、SPS の書き足し、seq の飛び、Stats。
using System.Text;

namespace CamPane.Core.Tests;

internal sealed class FakeDecoder : IVideoDecoder
{
    public List<byte[]> Fed { get; } = [];
    public bool Disposed { get; private set; }
    public Func<bool> Fail { get; set; } = () => false;

    public void Decode(ReadOnlySpan<byte> accessUnit, long timestampUs, DecodedPicture onPicture)
    {
        Fed.Add(accessUnit.ToArray());
        if (Fail())
        {
            throw new VideoDecoderException("偽のエラー");
        }

        if (AnnexB.Split(accessUnit, out _).Any(n => n.IsSlice))
        {
            onPicture([1, 2, 3], new FrameLayout(16, 16, 16, 0, 0, 16, 16));
        }
    }

    public void Dispose() => Disposed = true;
}

internal sealed class ReceiverRig
{
    public static readonly byte[] SpsBytes = Convert.FromHexString("6742e033ab402802dc80");
    public static readonly byte[] PpsBytes = Convert.FromHexString("28ee3c80");

    public ReceiverRig(long? offsetUs = 0)
    {
        Receiver = new StreamReceiver(
            (t, p, _) =>
            {
                Assert.True(Messages.PcMaySend(t, p), $"PC から送らない {t}"); // AC-5
                Sent.Add((t, p));
                return ValueTask.CompletedTask;
            },
            () =>
            {
                var d = new FakeDecoder { Fail = () => FailDecodes };
                Decoders.Add(d);
                return d;
            },
            Clock, () => offsetUs, Logs.Add);
        Receiver.Sink = (_, _, t) => Pictures.Add(t);
    }

    public FakeClock Clock { get; } = new();
    public StreamReceiver Receiver { get; }
    public List<(MessageType Type, byte[] Payload)> Sent { get; } = [];
    public List<FakeDecoder> Decoders { get; } = [];
    public List<PictureTiming> Pictures { get; } = [];
    public List<string> Logs { get; } = [];
    public bool FailDecodes { get; set; }

    public int SentCount(MessageType t) => Sent.Count(s => s.Type == t);

    public static string ConfigJson(int width = 1280, int height = 720, int fps = 30, int rotation = 0) =>
        $$"""{"width":{{width}},"height":{{height}},"fps":{{fps}},"profile":"baseline","sps":"{{Convert.ToBase64String(SpsBytes)}}","pps":"{{Convert.ToBase64String(PpsBytes)}}","camera":"back","rotationDegrees":{{rotation}}}""";

    public ValueTask<string?> ConfigAsync(string json) => Receiver.OnFrameAsync(new Frame((byte)MessageType.StreamConfig, Encoding.UTF8.GetBytes(json)), default);

    public static byte[] KeyData => [0, 0, 0, 1, .. SpsBytes, 0, 0, 0, 1, .. PpsBytes, 0, 0, 0, 1, 0x65, 0x88, 0x84, 0, 0, 0, 1, 0x65, 0x40, 0x84];

    public static byte[] DeltaData => [0, 0, 0, 1, 0x41, 0x9A, 0x01, 0, 0, 0, 1, 0x41, 0x40, 0x01];

    public ValueTask<string?> VideoAsync(uint seq, bool key, long sendUs = 0) =>
        Receiver.OnFrameAsync(new Frame((byte)MessageType.VideoFrame, Messages.VideoFrame(seq, key, sendUs - 100, sendUs, key ? KeyData : DeltaData)), default);
}

public class StreamReceiverTests
{
    [Fact]
    public async Task AC3_StreamConfig_の前の_VideoFrame_は捨て_デコーダーを作らない()
    {
        var rig = new ReceiverRig();
        Assert.Null(await rig.VideoAsync(0, key: true));
        Assert.Null(await rig.VideoAsync(1, key: false));
        Assert.Empty(rig.Decoders);
        Assert.Equal(2, rig.Receiver.TakeSecond().Dropped);
        Assert.Empty(rig.Sent);
    }

    [Theory]
    [InlineData(8, 720, 30, 0)]
    [InlineData(5000, 720, 30, 0)]
    [InlineData(1280, 8, 30, 0)]
    [InlineData(1280, 4097, 30, 0)]
    [InlineData(1280, 720, 0, 0)]
    [InlineData(1280, 720, 61, 0)]
    [InlineData(1280, 720, 30, 45)]
    public async Task AC3_範囲の外の_StreamConfig_は_decoder_で断る(int width, int height, int fps, int rotation)
    {
        var rig = new ReceiverRig();
        var opened = 0;
        rig.Receiver.ConfigReceived += _ => opened++;
        Assert.Equal("decoder", await rig.ConfigAsync(ReceiverRig.ConfigJson(width, height, fps, rotation)));
        Assert.Equal(0, opened);
        Assert.Null(rig.Receiver.Config);
        Assert.Null(await rig.VideoAsync(0, key: true));
        Assert.Empty(rig.Decoders);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"width":1280}""")]
    [InlineData("""{"width":1280,"height":720,"fps":30,"profile":"baseline","sps":"***","pps":"KO48gA==","camera":"back","rotationDegrees":0}""")]
    public async Task 読めない_StreamConfig_も_decoder_で断る(string json)
    {
        Assert.Equal("decoder", await new ReceiverRig().ConfigAsync(json));
    }

    [Theory]
    [InlineData(16, 16, 1)]
    [InlineData(4096, 4096, 60)]
    public async Task 範囲の端の_StreamConfig_は受ける(int width, int height, int fps)
    {
        var rig = new ReceiverRig();
        StreamConfigMsg? opened = null;
        rig.Receiver.ConfigReceived += c => opened = c;
        Assert.Null(await rig.ConfigAsync(ReceiverRig.ConfigJson(width, height, fps)));
        Assert.Equal((width, height, fps), (opened!.Width, opened.Height, opened.Fps));
    }

    [Fact]
    public async Task キーフレームから復号し_SPS_に並べ替えなしを書き足し_最初の絵までの枚数を数える()
    {
        var rig = new ReceiverRig(offsetUs: 1_000);
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: false); // 最初がキーフレームでなければ捨てて RequestKeyframe
        Assert.Empty(rig.Decoders);
        Assert.Equal(1, rig.SentCount(MessageType.RequestKeyframe));

        rig.Clock.NowUs = 5_000;
        await rig.VideoAsync(1, key: true, sendUs: 5_500); // PC の 5000 = 端末の 6000。送信から復号まで 500
        await rig.VideoAsync(2, key: false);
        var d = Assert.Single(rig.Decoders);
        Assert.Equal(3, d.Fed.Count); // StreamConfig の SPS・PPS、キーフレーム、次のフレーム
        foreach (var au in d.Fed.Take(2))
        {
            var sps = AnnexB.Split(au, out _).First(n => n.Type == 7);
            Assert.Equal(0, Sps.Parse(au.AsSpan(sps.Offset + 4, sps.Length - 4)).MaxNumReorderFrames); // 帯域の外と中の両方に書き足す
        }

        Assert.Equal([1u, 2u], rig.Pictures.Select(p => p.Seq));
        var s = rig.Receiver.TakeSecond();
        Assert.Equal((2, 1, 2, (int?)1, 1280, 720), (s.Decoded, s.Dropped, s.DecodeLatency.Count, s.FirstPictureAfter, s.Width, s.Height));
        Assert.Equal(500, s.DecodeLatency.P50Us); // 2 つ目(sendUs 0)は 6000。p50 は小さい方

    }

    [Fact]
    public async Task AC4_復号のエラーで作り直して_RequestKeyframe_1_秒に_3_回のエラーで送るのは_1_回()
    {
        var rig = new ReceiverRig();
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: true);
        rig.FailDecodes = true;
        await rig.VideoAsync(1, key: false); // エラー 1(0 秒)
        Assert.Equal(1, rig.SentCount(MessageType.RequestKeyframe));
        Assert.True(rig.Decoders[0].Disposed);

        rig.Clock.NowUs = 300_000;
        await rig.VideoAsync(2, key: true); // エラー 2
        rig.Clock.NowUs = 600_000;
        await rig.VideoAsync(3, key: true); // エラー 3: 10 秒に 3 回なので Notice(stop)
        Assert.Equal(1, rig.SentCount(MessageType.RequestKeyframe));
        Assert.Equal(1, rig.SentCount(MessageType.Notice));
        Assert.Equal(3, rig.Receiver.TakeSecond().DecoderErrors);
    }

    [Fact]
    public async Task AC4_10_秒に_3_回のエラーで_Notice_stop_を送り_次の_StreamConfig_まで捨てる_10_秒を過ぎた分は数えない()
    {
        var rig = new ReceiverRig();
        var failed = 0;
        rig.Receiver.DecodeFailed += () => failed++;
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        rig.FailDecodes = true;
        uint seq = 0;
        foreach (var t in new long[] { 0, 9_000_000, 10_500_000, 15_000_000 })
        {
            rig.Clock.NowUs = t;
            await rig.VideoAsync(seq++, key: true);
        }

        // 0 秒の分は 10.5 秒の時点で 10 秒より前なので外れる。9・10.5・15 秒で 3 回
        Assert.Equal(1, rig.SentCount(MessageType.Notice));
        Assert.Equal("""{"kind":"stop","value":null}""", Encoding.UTF8.GetString(rig.Sent.Single(s => s.Type == MessageType.Notice).Payload));
        Assert.Equal(1, failed);
        Assert.Equal(3, rig.SentCount(MessageType.RequestKeyframe));
        Assert.Null(rig.Receiver.Config);

        var decoders = rig.Decoders.Count;
        rig.FailDecodes = false;
        await rig.VideoAsync(seq++, key: true);
        Assert.Equal(decoders, rig.Decoders.Count); // 止めた後は捨てる
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: true);
        Assert.Single(rig.Pictures);
    }

    [Fact]
    public async Task seq_が飛んだらデコーダーを作り直し_キーフレームまで捨てる()
    {
        var rig = new ReceiverRig();
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: true);
        await rig.VideoAsync(1, key: false);
        await rig.VideoAsync(5, key: false); // 2〜4 が抜けた
        await rig.VideoAsync(6, key: false);
        await rig.VideoAsync(7, key: true);
        Assert.Equal([0u, 1u, 7u], rig.Pictures.Select(p => p.Seq));
        Assert.Equal(2, rig.Decoders.Count);
        Assert.Equal(1, rig.SentCount(MessageType.RequestKeyframe)); // 1 秒に 1 回まで
        Assert.Equal(2, rig.Receiver.TakeSecond().Dropped);
    }

    [Fact]
    public async Task 止めると_Notice_stop_を送り_StreamConfig_の前に戻る_RequestKeyframe_は映している間だけ()
    {
        var rig = new ReceiverRig();
        Assert.False(await rig.Receiver.RequestKeyframeAsync(default));
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: true);
        Assert.True(await rig.Receiver.RequestKeyframeAsync(default));
        Assert.False(await rig.Receiver.RequestKeyframeAsync(default)); // 1 秒に 1 回
        rig.Clock.NowUs = 1_000_000;
        Assert.True(await rig.Receiver.RequestKeyframeAsync(default));

        await rig.Receiver.StopAsync(default);
        Assert.Equal(MessageType.Notice, rig.Sent[^1].Type);
        Assert.Null(rig.Receiver.Config);
        Assert.True(rig.Decoders[0].Disposed);
        await rig.VideoAsync(1, key: false);
        await rig.VideoAsync(2, key: true);
        Assert.Single(rig.Pictures);
        rig.Clock.NowUs = 5_000_000;
        Assert.False(await rig.Receiver.RequestKeyframeAsync(default));
    }

    [Fact]
    public async Task Stats_は_1_秒の_shown_dropped_decoderErrors_を送り_表示の遅れを測る()
    {
        var rig = new ReceiverRig(offsetUs: -2_000); // 端末の時計が PC より 2 ms 遅れている
        await rig.ConfigAsync(ReceiverRig.ConfigJson());
        await rig.VideoAsync(0, key: true, sendUs: 1_000);
        rig.Clock.NowUs = 4_000; // 端末の 2000 に表示: 送信から 1 ms
        rig.Receiver.MarkShown(rig.Pictures[0]);
        await rig.VideoAsync(1, key: true); // seq は続いている
        await rig.VideoAsync(3, key: false); // 飛んだので捨てる
        var s = await rig.Receiver.SendStatsAsync(default);
        Assert.Equal("""{"shown":1,"dropped":1,"decoderErrors":0}""", Encoding.UTF8.GetString(rig.Sent[^1].Payload));
        Assert.Equal((1, 1_000L), (s.ShownLatency.Count, s.ShownLatency.P50Us));
        await rig.Receiver.SendStatsAsync(default); // 数え直している
        Assert.Equal("""{"shown":0,"dropped":0,"decoderErrors":0}""", Encoding.UTF8.GetString(rig.Sent[^1].Payload));
    }

    [Fact]
    public void AC5_PC_から送れる_type_と_Notice_の_kind()
    {
        var allowed = new[]
        {
            MessageType.HelloAck, MessageType.PairChallenge, MessageType.PairAccept, MessageType.PairReject,
            MessageType.RequestKeyframe, MessageType.Stats, MessageType.Ping, MessageType.Bye,
        };
        foreach (var t in Enum.GetValues<MessageType>())
        {
            Assert.Equal(allowed.Contains(t), Messages.PcMaySend(t, []));
        }

        Assert.True(Messages.PcMaySend(MessageType.Notice, Messages.StopNotice()));
        Assert.False(Messages.PcMaySend(MessageType.Notice, """{"kind":"start","value":null}"""u8));
        Assert.False(Messages.PcMaySend(MessageType.Notice, """{"kind":"touchEnabled","value":true}"""u8));
        Assert.False(Messages.PcMaySend(MessageType.Notice, "{"u8));
        Assert.False(Messages.PcMaySend((MessageType)0x50, []));
    }
}
