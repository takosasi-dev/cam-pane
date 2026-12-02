// 窓の題の帯を暗くし(Theme.xaml の地の色)、枠なしの窓の角を丸める(Windows 11 の DWM。古い版では黙って無視)。TabSpan v0.4.0 の Theme.cs から写して足した。
// 動き(出る・消える・明滅・光)もここ。SystemParameters.ClientAreaAnimation が偽なら動かさず、終わりの値をすぐ置く。
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace CamPane.App;

internal static class Theme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33; // Windows 11 から
    private const int DwmwaCaptionColor = 35; // Windows 11 から
    private const int CaptionBgr = 0x0020170F; // #0F1720(Bg)を COLORREF(0x00BBGGRR)で
    private const int CornerDefault = 0, CornerRound = 2, CornerRoundSmall = 3;

    /// <summary>窓の HWND ができた時に、題の帯を暗い色にする。</summary>
    public static void UseDarkTitleBar(Window window) => window.SourceInitialized += (_, _) =>
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int));
        var color = CaptionBgr;
        _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref color, sizeof(int));
    };

    /// <summary>枠なしの窓の角を丸める(影は DWM が付ける)。HWND がまだ無ければ何もしない(作った後に呼び直す)。</summary>
    public static void UseRoundCorners(Window window, bool round)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var value = round ? CornerRound : CornerDefault;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref value, sizeof(int));
    }

    /// <summary>WinForms の窓(トレイのメニュー)の角を小さく丸める。</summary>
    public static void RoundCorners(IntPtr hwnd, bool small)
    {
        var value = small ? CornerRoundSmall : CornerRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref value, sizeof(int));
    }

    /// <summary>動きを使うか(Windows の「アニメーションを表示する」)。確かめでは偽にして、止まった絵を撮る。</summary>
    public static bool Animate { get; set; } = SystemParameters.ClientAreaAnimation;

    /// <summary>透明度を ms かけて to へ。動かさないときはすぐ置く。</summary>
    public static void Fade(UIElement element, double to, int ms = 160)
    {
        if (!Animate)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = to;
            return;
        }

        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>ゆっくりの明滅(送信中の灯)。on が偽、または動かさないときは点けたまま止める。</summary>
    public static void Breathe(UIElement element, bool on)
    {
        if (!on || !Animate)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            return;
        }

        if (element.HasAnimatedProperties)
        {
            return; // もう動いている
        }

        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(1100))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
    }

    /// <summary>一瞬の光(撮ったとき): from から 0 へ。動かさないときは光らせない。</summary>
    public static void Blink(UIElement element, double from = 0.8, int ms = 220)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0;
        if (Animate)
        {
            element.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
