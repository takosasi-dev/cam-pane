// 端末と PC の間のメッセージの番号(仕様書 §9.2)、映像のメッセージ(StreamConfig・VideoFrame・Stats・Notice(stop))の中身と変換。
// PC から端末へ送ってよい type の決まり(INV-6・AC-5)もここに置き、Link の書き込み口が毎回これで確かめる。
// VideoFrame は [seq u32][flags u8][captureUs i64][sendUs i64][data](BE)。形は TabSpan v0.4.0 の Messages.cs から写した。
using System.Buffers.Binary;
using System.Text.Json;

namespace CamPane.Core;

public enum MessageType : byte
{
    // 接続・ペアリング(TabSpan の仕様書 §9.3 と同じ番号。中身の型は LinkMessages.cs)
    Hello = 0x01,
    HelloAck = 0x02,
    PairRequest = 0x03,
    PairChallenge = 0x04,
    PairAccept = 0x05,
    PairReject = 0x06,

    // 映像(向きは TabSpan と逆。StreamConfig と VideoFrame は端末から、RequestKeyframe と Stats は PC から)
    StreamConfig = 0x10,
    VideoFrame = 0x11,
    RequestKeyframe = 0x12,
    Stats = 0x13,

    Ping = 0x30,
    Pong = 0x31,
    Bye = 0x3F,
    Notice = 0x40,
}

/// <summary>Bye・HelloAck・PairReject の reason(TabSpan の §9.3 の表のうち CamPane が使う物)。</summary>
public static class Reasons
{
    public const string Version = "version";
    public const string Auth = "auth";
    public const string Busy = "busy";
    public const string Blocked = "blocked";
    public const string Unpaired = "unpaired";
    public const string Decoder = "decoder";
    public const string Shutdown = "shutdown";
    public const string User = "user";
}

/// <summary>sps・pps は開始コードの無い NAL を Base64。profile は baseline・main・high、camera は back・front。rotationDegrees は 0・90・180・270。</summary>
public sealed record StreamConfigMsg(int Width, int Height, int Fps, string Profile, string Sps, string Pps, string Camera, int RotationDegrees);

/// <summary>PC → 端末、1 秒ごと。その 1 秒に画面に出した数・捨てた数・復号のエラーの数。</summary>
public sealed record StatsMsg(int Shown, int Dropped, int DecoderErrors);

/// <summary>VideoFrame の中身。Data は 1 アクセスユニット丸ごとの Annex B(キーフレームなら SPS・PPS が前に付く)。時刻は端末の単調な時計の µs。</summary>
public readonly record struct VideoFrameMsg(uint Seq, bool Key, long CaptureUs, long SendUs, ReadOnlyMemory<byte> Data);

public static partial class Messages
{
    public const int VideoFrameHeaderSize = 21; // seq 4 + flags 1 + captureUs 8 + sendUs 8
    public const string NoticeStop = "stop";

    private static readonly JsonElement JsonNull = JsonDocument.Parse("null").RootElement.Clone();

    /// <summary>Notice(stop) の中身 {"kind":"stop","value":null}。</summary>
    public static byte[] StopNotice() => ToJson(new NoticeMsg(NoticeStop, JsonNull));

    public static byte[] VideoFrame(uint seq, bool key, long captureUs, long sendUs, ReadOnlySpan<byte> annexB)
    {
        var p = new byte[VideoFrameHeaderSize + annexB.Length];
        BinaryPrimitives.WriteUInt32BigEndian(p, seq);
        p[4] = key ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(p.AsSpan(5), captureUs);
        BinaryPrimitives.WriteInt64BigEndian(p.AsSpan(13), sendUs);
        annexB.CopyTo(p.AsSpan(VideoFrameHeaderSize));
        return p;
    }

    public static VideoFrameMsg ParseVideoFrame(ReadOnlyMemory<byte> p)
    {
        if (p.Length < VideoFrameHeaderSize)
        {
            throw new FormatException($"VideoFrame が {p.Length} バイトしかない");
        }

        var s = p.Span;
        return new VideoFrameMsg(BinaryPrimitives.ReadUInt32BigEndian(s), (s[4] & 1) != 0,
            BinaryPrimitives.ReadInt64BigEndian(s[5..]), BinaryPrimitives.ReadInt64BigEndian(s[13..]), p[VideoFrameHeaderSize..]);
    }

    /// <summary>
    /// PC から端末へ送ってよい枠か(INV-6・AC-5): HelloAck・ペアリングの返事・RequestKeyframe・Stats・Ping・Bye と、kind が stop の Notice だけ。
    /// 端末のカメラを開かせる指示は持たない。
    /// </summary>
    public static bool PcMaySend(MessageType type, ReadOnlySpan<byte> payload) => type switch
    {
        MessageType.HelloAck or MessageType.PairChallenge or MessageType.PairAccept or MessageType.PairReject
            or MessageType.RequestKeyframe or MessageType.Stats or MessageType.Ping or MessageType.Bye => true,
        MessageType.Notice => IsStopNotice(payload),
        _ => false,
    };

    private static bool IsStopNotice(ReadOnlySpan<byte> payload)
    {
        try
        {
            return FromJson<NoticeMsg>(payload).Kind == NoticeStop;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
