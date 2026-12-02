// 映像の描き方(D-6・FR-6・AC-6): 回転(0/90/180/270、時計回り)と左右の反転(回した後の画面の左右)を当て、縦横比を保って枠の中央に収める変換。
// 同じ決まりで、撮る(FR-8)の BGRA の並べ替えと、窓の大きさを縦横比に合わせる計算(WM_SIZING)も行う。OS は呼ばない。
// 変換は WPF の Matrix と同じ並び: x' = x*M11 + y*M21 + OffsetX、y' = x*M12 + y*M22 + OffsetY(映像の画素 → 枠の座標)。
namespace CamPane.Core;

public readonly record struct Affine(double M11, double M12, double M21, double M22, double OffsetX, double OffsetY)
{
    public (double X, double Y) Map(double x, double y) => (x * M11 + y * M21 + OffsetX, x * M12 + y * M22 + OffsetY);
}

/// <summary>枠の中で絵が占める矩形(X・Y・Width・Height)と、映像の画素からその矩形への変換。</summary>
public sealed record ViewPlacement(double X, double Y, double Width, double Height, Affine Transform);

public static class ViewTransform
{
    /// <summary>端末の rotationDegrees と、PC 側の回転の設定を足す(§9.2)。90 の倍数でない値は呼ぶ側が先に断る。</summary>
    public static int TotalRotation(int deviceRotation, int userRotation) => (((deviceRotation + userRotation) % 360) + 360) % 360;

    /// <summary>回した後の幅と高さ。</summary>
    public static (int Width, int Height) Rotated(int width, int height, int rotation) => rotation is 90 or 270 ? (height, width) : (width, height);

    /// <summary>映像 width×height を rotation 回し、mirror なら左右を返した絵を、areaW×areaH の中央に縦横比を保って最大の大きさで置く。</summary>
    public static ViewPlacement Fit(int width, int height, int rotation, bool mirror, double areaW, double areaH)
    {
        var (rw, rh) = Rotated(width, height, rotation);
        var s = Math.Min(areaW / rw, areaH / rh);
        var (dw, dh) = (rw * s, rh * s);
        var (x0, y0) = ((areaW - dw) / 2, (areaH - dh) / 2);
        var m = rotation switch
        {
            90 => new Affine(0, 1, -1, 0, height, 0),
            180 => new Affine(-1, 0, 0, -1, width, height),
            270 => new Affine(0, -1, 1, 0, 0, width),
            _ => new Affine(1, 0, 0, 1, 0, 0),
        };
        if (mirror)
        {
            m = m with { M11 = -m.M11, M21 = -m.M21, OffsetX = rw - m.OffsetX };
        }

        m = new Affine(m.M11 * s, m.M12 * s, m.M21 * s, m.M22 * s, (m.OffsetX * s) + x0, (m.OffsetY * s) + y0);
        return new ViewPlacement(x0, y0, dw, dh, m);
    }

    /// <summary>
    /// BGRA(上の行から、1 画素 4 バイト)を、Fit と同じ回転と反転で並べ替える(撮る。FR-8)。戻り値の幅と高さは Rotated と同じ。
    /// 元の画素 (x, y) は、Fit の変換で画素の中心が落ちる先の画素へ行く。
    /// </summary>
    public static (byte[] Bgra, int Width, int Height) Apply(ReadOnlySpan<byte> bgra, int width, int height, int rotation, bool mirror)
    {
        if (bgra.Length < width * height * 4)
        {
            throw new ArgumentException("BGRA が大きさに足りない", nameof(bgra));
        }

        var (rw, rh) = Rotated(width, height, rotation);
        var output = new byte[rw * rh * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (dx, dy) = rotation switch
                {
                    90 => (height - 1 - y, x),
                    180 => (width - 1 - x, height - 1 - y),
                    270 => (y, width - 1 - x),
                    _ => (x, y),
                };
                if (mirror)
                {
                    dx = rw - 1 - dx;
                }

                bgra.Slice(((y * width) + x) * 4, 4).CopyTo(output.AsSpan(((dy * rw) + dx) * 4, 4));
            }
        }

        return (output, rw, rh);
    }

    /// <summary>
    /// 窓の縁をつまんで大きさを変えている途中(WM_SIZING)の窓の矩形を、中身(client)の縦横比 aspect(幅 / 高さ)に合わせて直す。
    /// edge は WMSZ_*(1 左・2 右・3 上・4 左上・5 右上・6 下・7 左下・8 右下)。frameW・frameH は窓と中身の大きさの差。動かしている辺の反対側は動かさない。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) Sizing(int edge, int left, int top, int right, int bottom, int frameW, int frameH, double aspect)
    {
        var cw = Math.Max(1, right - left - frameW);
        var ch = Math.Max(1, bottom - top - frameH);
        if (edge is 3 or 6)
        {
            cw = (int)Math.Round(ch * aspect); // 上か下の辺だけ: 高さに幅を合わせ、右へ伸ばす
            return (left, top, left + cw + frameW, bottom);
        }

        ch = (int)Math.Round(cw / aspect); // 左右の辺と角: 幅に高さを合わせる
        return edge is 4 or 5 ? (left, bottom - ch - frameH, right, bottom) : (left, top, right, top + ch + frameH);
    }
}

/// <summary>保存してある窓の位置が今の画面の外なら、主モニターの作業領域の中央に置き直す(§9.3)。座標は DIP。</summary>
public static class WindowPlacement
{
    /// <summary>窓と画面全体(仮想画面)が、縦横とも minVisible 以上重なっていればそのまま、そうでなければ work の中央。</summary>
    public static (double X, double Y) Fix(double x, double y, double width, double height,
        (double X, double Y, double Width, double Height) virtualScreen, (double X, double Y, double Width, double Height) work, double minVisible = 48)
    {
        var overlapW = Math.Min(x + width, virtualScreen.X + virtualScreen.Width) - Math.Max(x, virtualScreen.X);
        var overlapH = Math.Min(y + height, virtualScreen.Y + virtualScreen.Height) - Math.Max(y, virtualScreen.Y);
        // ponytail: 仮想画面は全モニターを囲む矩形なので、モニターの間の隙間に置かれた窓は見逃す。困ったらモニターごとに見る
        return overlapW >= minVisible && overlapH >= minVisible
            ? (x, y)
            : (work.X + ((work.Width - width) / 2), work.Y + ((work.Height - height) / 2));
    }
}
