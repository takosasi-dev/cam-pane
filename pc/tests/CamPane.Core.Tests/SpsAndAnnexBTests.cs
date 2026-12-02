// Annex B の区切りと、SPS の読み書き(並べ替えなしの書き足し)を確かめる。CamPane の Probe(Phase 0)のテストから写した。
// SPS のバイトは、dtab = 端末の撮った映像の先頭、ffmpeg = libx264 で合成の絵から作った物(絵は含まない)。
namespace CamPane.Core.Tests;

public class SpsAndAnnexBTests
{
    private static readonly byte[] DtabSps = Convert.FromHexString("6742e033ab402802dc80");
    private static readonly byte[] MainSps = Convert.FromHexString("674d401fd9005005bb0110000003001000000303c0f1832480");
    private static readonly byte[] HighSps = Convert.FromHexString("6764000dacb20283f60220000003002000000781e28549");
    private static readonly byte[] High444Sps = Convert.FromHexString("67f4000d919b28283f6022000003000200000300781e28532c");

    [Fact]
    public void 開始コードが_3_バイトでも_4_バイトでも区切り_前のごみは数えて捨てる()
    {
        byte[] data = [0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x68, 3, 0, 0, 1, 0x65, 9];
        var nals = AnnexB.Split(data, out var leading);
        Assert.Equal(0, leading);
        Assert.Equal([new Nal(0, 6, 7), new Nal(6, 6, 8), new Nal(12, 5, 5)], nals);
        Assert.Equal(data.Length, nals.Sum(n => n.Length));

        Assert.Equal([new Nal(2, 4, 1)], AnnexB.Split([9, 9, 0, 0, 1, 0x41], out leading));
        Assert.Equal(2, leading);
        Assert.Empty(AnnexB.Split([1, 2, 3, 0, 0, 2], out _));
        Assert.Equal([new Nal(0, 3, -1)], AnnexB.Split([0, 0, 1], out _));
    }

    [Fact]
    public void VUI_の無い_SPS_に並べ替えなしの_bitstream_restriction_を足し_読み直して合う()
    {
        var before = Sps.Parse(DtabSps);
        Assert.Equal((66, 0, 1, false), (before.ProfileIdc, before.PicOrderCntType, before.MaxNumRefFrames, before.Vui));

        var (nal, _) = Sps.AddReorderLimit(DtabSps);
        var after = Sps.Parse(nal!);

        Assert.Equal(before with { Vui = true, BitstreamRestriction = true, MaxNumReorderFrames = 0, MaxDecFrameBuffering = 1, RestrictionFlagBit = after.RestrictionFlagBit }, after);
    }

    [Theory]
    [InlineData("main", 77, 1, 3, 79, 44, 11, 0)]
    [InlineData("high", 100, 1, 3, 19, 14, 9, 0)]
    [InlineData("high444", 244, 3, 4, 19, 14, 9, 2)]
    public void VUI_のある_SPS_は_bitstream_restriction_だけを直し_ほかは_ビットのまま残す(
        string name, int profile, int chroma, int maxRef, int width, int height, int mvLength, int reorder)
    {
        var sps = name switch { "main" => MainSps, "high" => HighSps, _ => High444Sps };
        var before = Sps.Parse(sps);
        Assert.Equal(
            (profile, chroma, maxRef, width, height, true, true, mvLength, reorder, maxRef),
            (before.ProfileIdc, before.ChromaFormatIdc, before.MaxNumRefFrames, before.WidthInMbsMinus1, before.HeightInMapUnitsMinus1,
             before.Vui, before.BitstreamRestriction, before.Log2MaxMvLengthHorizontal, before.MaxNumReorderFrames, before.MaxDecFrameBuffering));

        var (nal, _) = Sps.AddReorderLimit(sps);
        var after = Sps.Parse(nal!);

        Assert.Equal(before with { MaxNumReorderFrames = 0, MaxDecFrameBuffering = maxRef }, after);
        var whole = before.RestrictionFlagBit / 8;
        Assert.Equal(Sps.Unescape(sps)[..whole], Sps.Unescape(nal!)[..whole]);
    }

    [Fact]
    public void エミュレーション防止の_03_を外して_付け直すと元に戻る()
    {
        byte[] rbsp = [0x67, 0, 0, 0, 0, 0, 1, 0, 0, 2, 0, 0, 3, 0, 0, 4, 9];
        var escaped = Sps.Escape(rbsp);
        Assert.Equal([0x67, 0, 0, 3, 0, 0, 3, 0, 1, 0, 0, 3, 2, 0, 0, 3, 3, 0, 0, 4, 9], escaped);
        Assert.Equal(rbsp, Sps.Unescape(escaped));
    }

    [Fact]
    public void 流れの中の_SPS_だけを書き換え_ほかの_NAL_はそのまま()
    {
        byte[] stream = [0, 0, 0, 1, .. DtabSps, 0, 0, 0, 1, 0x28, 0xEE, 0x3C, 0x80, 0, 0, 0, 1, 0x65, 0x88, 0x84];
        var (data, notes) = Sps.RewriteStream(stream, AnnexB.Split(stream, out _));
        var nals = AnnexB.Split(data, out _);
        Assert.Single(notes);
        Assert.Equal([7, 8, 5], nals.Select(n => n.Type));
        Assert.Equal(0, Sps.Parse(data.AsSpan(nals[0].Offset + 4, nals[0].Length - 4)).MaxNumReorderFrames);
        Assert.Equal(stream[^11..], data[^11..]);
    }
}
