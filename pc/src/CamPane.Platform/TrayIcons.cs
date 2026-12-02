// トレイのアイコンの絵(FR-9): カメラの形で、状態を形と色の両方で分ける。待機 = 輪郭、接続中 = 輪郭にレンズの点、映している = 塗り、問題あり = 右下に警告の三角。
// 色は Theme.xaml の状態の色と同じ。線は画素の格子にそろえる(16px でにじませない)。重なりは透明の隙間で切り離す(TabSpan v0.4.0 の Tray.DrawIcon にならった)。
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CamPane.Platform;

public enum TrayState
{
    Waiting,
    Connected,
    Showing,
    Problem,
}

public static class TrayIcons
{
    /// <summary>レンズの中心(16 を 1 辺とした目盛り。16px では画素の真ん中)。確かめが同じ所の画素を見る。</summary>
    public const float LensX = 8.5f, LensY = 8.5f;

    /// <summary>状態の色(Theme.xaml の StateWaitingBrush・StateConnectedBrush・StateStreamingBrush・StateProblemBrush)。</summary>
    public static Color ColorOf(TrayState state) => state switch
    {
        TrayState.Waiting => Color.FromArgb(0x8F, 0xA3, 0xB5),
        TrayState.Connected => Color.FromArgb(0x5B, 0x9B, 0xF0),
        TrayState.Showing => Color.FromArgb(0x2E, 0xC4, 0xB6),
        _ => Color.FromArgb(0xF5, 0xA5, 0x24),
    };

    public static Icon Draw(TrayState state, int size)
    {
        var color = ColorOf(state);
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half; // 画素 x は x〜x+1(中心は x+0.5)
            g.Clear(Color.Transparent);
            var u = size / 16f;
            var w = MathF.Max(1, MathF.Round(1.1f * u)); // 16px = 1、24・32px = 2
            // 線の中心を、奇数の太さなら画素の中心、偶数なら画素の境に置く(にじまない)
            float A(float v) => w % 2 == 1 ? MathF.Floor(v * u) + 0.5f : MathF.Round(v * u);
            using var brush = new SolidBrush(color);
            using var clear = new SolidBrush(Color.Transparent);
            using var pen = new Pen(color, w);

            // 本体(16px で x 1〜15、y 4〜13 の画素)と、上のファインダーの出っ張り
            var body = RectangleF.FromLTRB(A(1), A(4), A(15), A(13.5f));
            using var bodyPath = RoundRect(body, 2 * u);
            var top = body.Top - (w / 2);
            g.FillRectangle(brush, RectangleF.FromLTRB(MathF.Round(3.5f * u), MathF.Round(2 * u), MathF.Round(7.5f * u), top + w));
            // レンズ: 映している = 塗りの中に透明の輪(内側は塗り)、接続中 = 輪と点、待機・問題あり = 輪だけ
            var (cx, cy, r) = (LensX * u, LensY * u, 3 * u);
            if (state == TrayState.Showing)
            {
                // 本体・輪の外・輪の内を交互の塗りで重ね、輪の所だけ抜く(SourceCopy で消すより縁がきれい)
                using var shape = new GraphicsPath(FillMode.Alternate);
                shape.AddPath(bodyPath, false);
                shape.AddEllipse(cx - r - (w / 2), cy - r - (w / 2), (2 * r) + w, (2 * r) + w);
                shape.AddEllipse(cx - r + (w / 2), cy - r + (w / 2), (2 * r) - w, (2 * r) - w);
                g.FillPath(brush, shape);
            }
            else
            {
                g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
            }

            g.DrawPath(pen, bodyPath);
            if (state == TrayState.Connected)
            {
                var dot = 1.5f * u;
                g.FillEllipse(brush, cx - dot, cy - dot, 2 * dot, 2 * dot);
            }

            if (state == TrayState.Problem)
            {
                // 警告の三角(右下)。「!」の線が画素にそろうよう、頂点を線と同じ列に置いて左右対称に
                var x = A(11);
                PointF[] tri = [new(x, 7.5f * u), new(16 * u, 16 * u), new((2 * x) - (16 * u), 16 * u)];
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = new GraphicsPath())
                {
                    gap.AddPolygon(tri);
                    using var widen = new Pen(Color.Black, 2.4f * u) { LineJoin = LineJoin.Round };
                    gap.Widen(widen);
                    g.FillPath(clear, gap);
                }

                g.FillPolygon(clear, tri);
                g.CompositingMode = CompositingMode.SourceOver;
                g.FillPolygon(brush, tri);
                using var ink = new Pen(Color.FromArgb(0x0F, 0x17, 0x20), w);
                g.DrawLine(ink, x, MathF.Round(10.5f * u), x, MathF.Round(13.2f * u));
                g.DrawLine(ink, x, MathF.Round(14 * u), x, MathF.Round(15 * u));
            }
        }

        var handle = bmp.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone(); // 写しを持ち、元のハンドルはすぐ返す
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
