// H.264 の Annex B の並びを、開始コード(00 00 01、または 00 00 00 01)で NAL に区切る。OS は呼ばない。
// CamPane の Probe(Phase 0)の AnnexB.cs から、ファイルを読む部分を除いて写した。映像の中身はどこにも書かない。
namespace CamPane.Core;

/// <summary>1 つの NAL。Offset と Length は開始コードを含む。Type は nal_unit_type(中身が空なら -1)。</summary>
public readonly record struct Nal(int Offset, int Length, int Type)
{
    /// <summary>絵のスライス(1 = IDR でない絵、5 = IDR の絵)かどうか。</summary>
    public bool IsSlice => Type is 1 or 5;
}

public static class AnnexB
{
    /// <summary>開始コードの位置で区切る。各 NAL は、自分の開始コードの先頭から、次の開始コードの手前までとする。leading は最初の開始コードより前のバイト数。</summary>
    public static List<Nal> Split(ReadOnlySpan<byte> data, out int leading)
    {
        ReadOnlySpan<byte> startCode = [0, 0, 1];
        var nals = new List<Nal>();
        leading = 0;
        var start = -1;   // 今の NAL の開始コードの先頭
        var payload = 0;  // 今の NAL の中身(開始コードの次)の先頭
        var search = 0;
        while (true)
        {
            var found = data[search..].IndexOf(startCode);
            if (found < 0)
            {
                break;
            }

            var code = search + found;
            // 4 バイトの開始コード(00 00 00 01)の先頭の 00 は、次の NAL の側に付ける。
            var codeStart = code > payload && data[code - 1] == 0 ? code - 1 : code;
            if (start >= 0)
            {
                nals.Add(Make(data, start, payload, codeStart));
            }
            else
            {
                leading = codeStart;
            }

            start = codeStart;
            payload = code + 3;
            search = payload;
        }

        if (start >= 0)
        {
            nals.Add(Make(data, start, payload, data.Length));
        }

        return nals;
    }

    private static Nal Make(ReadOnlySpan<byte> data, int start, int payload, int end) =>
        new(start, end - start, payload < end ? data[payload] & 0x1F : -1);
}

/// <summary>
/// 復号した絵の並び。Width・Height は符号化の大きさ(バッファの中の並び)、Visible… は見せる範囲(display aperture)。
/// NV12 は、Y の面(Stride × Height)のすぐ後ろに、U と V が交互に並ぶ面(Stride × Height / 2)が続く。
/// </summary>
public readonly record struct FrameLayout(int Width, int Height, int Stride, int CropX, int CropY, int VisibleWidth, int VisibleHeight)
{
    public int MinLength => Stride * (Height + ((Height + 1) / 2));
}
