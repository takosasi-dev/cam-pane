// 撮る(FR-8・D-7・INV-4): 反転と回転を当てた 1 枚を PNG で保存する。名前は CamPane_<yyyyMMdd_HHmmss>.png(同じ秒なら _2、_3 …)。
// 保存先の既定は利用者のピクチャの下の CamPane。保存するのは呼ばれた 1 枚だけで、映像を溜めない。
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CamPane.Platform;

public static class Snapshot
{
    /// <summary>設定の snapshotDir が空なら、ピクチャの下の CamPane。</summary>
    public static string DirectoryFor(string configured) =>
        string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "CamPane")
            : configured;

    /// <summary>BGRA(上の行から)を PNG で書き、書いたファイルの場所を返す。書けなければ IOException・UnauthorizedAccessException など。</summary>
    public static string Save(ReadOnlySpan<byte> bgra, int width, int height, string directory, DateTime localNow)
    {
        Directory.CreateDirectory(directory);
        var stem = "CamPane_" + localNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, stem + ".png");
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(directory, $"{stem}_{n}.png");
        }

        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(bgra.Slice(y * width * 4, width * 4).ToArray(), 0, data.Scan0 + (y * data.Stride), width * 4);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            bmp.Save(file, ImageFormat.Png);
        }

        return path;
    }
}
