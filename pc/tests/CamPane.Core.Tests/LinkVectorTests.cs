// docs\test-vectors\frames.json(Android の単体テストも同じ中身を使う)と pairing.json を、Core の実装で確かめる。
// frames.json の hex は JSON の文字から Python で計算した(C# の実装を通していない)。pairing は SHA-256 を直接呼んだ値とも比べる。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CamPane.Core.Tests;

public class VectorTests
{
    private static JsonElement Load(string name) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "test-vectors", name))).RootElement;

    private static byte[] Hex(JsonElement e, string key) => Convert.FromHexString(e.GetProperty(key).GetString()!);

    [Fact]
    public async Task frames_の枠を符号化と読み取りの両方で確かめる()
    {
        var frames = Load("frames.json").EnumerateArray().Where(e => e.TryGetProperty("payloadHex", out _)).ToList();
        Assert.True(frames.Count >= 8);
        foreach (var e in frames)
        {
            var type = (byte)e.GetProperty("type").GetInt32();
            var payload = Hex(e, "payloadHex");
            var encoded = Hex(e, "encodedHex");

            Assert.Equal(encoded, FrameCodec.Encode(type, payload));
            using var s = new MemoryStream(encoded);
            var f = await FrameCodec.ReadAsync(s, default);
            Assert.Equal(type, f!.Value.Type);
            Assert.Equal(payload, f.Value.Payload.ToArray());
            Assert.Null(await FrameCodec.ReadAsync(s, default));

            AssertPayloadRoundTrips(type, payload);
        }
    }

    // 中身の型で読み、書き直すとバイトまで同じになる(キーの名前と並び、null を書かないこと、エスケープ)
    private static void AssertPayloadRoundTrips(byte type, byte[] payload)
    {
        byte[]? again = (MessageType)type switch
        {
            MessageType.Hello => Messages.ToJson(Messages.FromJson<HelloMsg>(payload)),
            MessageType.HelloAck => Messages.ToJson(Messages.FromJson<HelloAckMsg>(payload)),
            MessageType.PairRequest => Messages.ToJson(Messages.FromJson<PairRequestMsg>(payload)),
            MessageType.PairChallenge => Messages.ToJson(Messages.FromJson<PairChallengeMsg>(payload)),
            MessageType.PairAccept => Messages.ToJson(Messages.FromJson<PairAcceptMsg>(payload)),
            MessageType.PairReject or MessageType.Bye => Messages.ToJson(Messages.FromJson<ReasonMsg>(payload)),
            MessageType.Notice => Messages.ToJson(Messages.FromJson<NoticeMsg>(payload)),
            MessageType.StreamConfig => Messages.ToJson(Messages.FromJson<StreamConfigMsg>(payload)),
            MessageType.Stats => Messages.ToJson(Messages.FromJson<StatsMsg>(payload)),
            MessageType.VideoFrame => VideoAgain(payload),
            MessageType.RequestKeyframe => [],
            MessageType.Ping => Messages.Ping(Messages.ParsePing(payload)),
            MessageType.Pong => PongAgain(payload),
            _ => null, // 知らない type は枠だけ
        };
        if (again is not null)
        {
            Assert.Equal(Encoding.UTF8.GetString(payload), Encoding.UTF8.GetString(again));
            Assert.Equal(payload, again);
        }
    }

    private static byte[] PongAgain(byte[] p)
    {
        var (t1, t2) = Messages.ParsePong(p);
        return Messages.Pong(t1, t2);
    }

    private static byte[] VideoAgain(byte[] p)
    {
        var v = Messages.ParseVideoFrame(p);
        return Messages.VideoFrame(v.Seq, v.Key, v.CaptureUs, v.SendUs, v.Data.Span);
    }

    [Fact]
    public void frames_の映像の枠は_書いた値どおりに読め_Notice_stop_と_StreamConfig_はバイトまで同じ()
    {
        var all = Load("frames.json").EnumerateArray().ToDictionary(e => e.GetProperty("name").GetString()!);
        foreach (var name in new[] { "video_frame_key", "video_frame_delta_big_values" })
        {
            var e = all[name];
            var expected = e.GetProperty("video");
            var v = Messages.ParseVideoFrame(Hex(e, "payloadHex"));
            Assert.Equal(expected.GetProperty("seq").GetUInt32(), v.Seq);
            Assert.Equal(expected.GetProperty("key").GetBoolean(), v.Key);
            Assert.Equal(expected.GetProperty("captureUs").GetInt64(), v.CaptureUs);
            Assert.Equal(expected.GetProperty("sendUs").GetInt64(), v.SendUs);
            Assert.Equal(Hex(expected, "dataHex"), v.Data.ToArray());
        }

        Assert.Equal(Hex(all["notice_stop"], "payloadHex"), Messages.StopNotice());
        Assert.Equal(Hex(all["stats"], "payloadHex"), Messages.ToJson(new StatsMsg(30, 1, 0)));
        var config = Messages.FromJson<StreamConfigMsg>(Hex(all["stream_config"], "payloadHex"));
        Assert.True(StreamReceiver.TryValidate(config, out var sps, out var pps));
        Assert.Equal(("baseline", "back", 90, 7, 8), (config.Profile, config.Camera, config.RotationDegrees, sps[0] & 0x1F, pps[0] & 0x1F));
        Assert.Equal(Hex(all["request_keyframe_empty"], "payloadHex"), Array.Empty<byte>());
    }

    [Fact]
    public async Task frames_の長さの上限ちょうどは読めて_超えは中身を読まずに例外()
    {
        var cases = Load("frames.json").EnumerateArray().Where(e => e.TryGetProperty("headerHex", out _)).ToList();
        Assert.Contains(cases, e => !e.GetProperty("tooLarge").GetBoolean());
        Assert.Contains(cases, e => e.GetProperty("tooLarge").GetBoolean());
        foreach (var e in cases)
        {
            var header = Hex(e, "headerHex");
            if (e.GetProperty("tooLarge").GetBoolean())
            {
                using var s = new MemoryStream([.. header, 1, 2, 3]);
                await Assert.ThrowsAsync<FrameTooLargeException>(async () => await FrameCodec.ReadAsync(s, default));
                Assert.Equal(FrameCodec.HeaderSize, s.Position); // ヘッダーの後ろは 1 バイトも読んでいない
            }
            else
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
                using var s = new MemoryStream([.. header, .. new byte[length]]);
                var f = await FrameCodec.ReadAsync(s, default);
                Assert.Equal(FrameCodec.MaxPayload, f!.Value.Payload.Length);
            }
        }
    }

    [Fact]
    public void pairing_の_6_桁が実装とも_仕様の式の直接の計算とも合う()
    {
        var cases = Load("pairing.json").EnumerateArray().ToList();
        Assert.True(cases.Count >= 3);
        Assert.Contains(cases, e => e.GetProperty("code").GetString()!.StartsWith('0'));
        foreach (var e in cases)
        {
            var cert = Hex(e, "certDerHex");
            var deviceId = e.GetProperty("deviceId").GetString()!;
            var cn = Hex(e, "clientNonceHex");
            var sn = Hex(e, "serverNonceHex");
            var expected = e.GetProperty("code").GetString()!;

            var hash = SHA256.HashData([.. cert, .. Encoding.UTF8.GetBytes(deviceId), .. cn, .. sn]);
            var direct = (BinaryPrimitives.ReadUInt32BigEndian(hash) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

            Assert.Equal(expected, direct);
            Assert.Equal(expected, PairingCode.Compute(cert, deviceId, cn, sn));
        }
    }
}
