// トレイ(FR-9): 状態(待機・接続中・映している・問題あり)を形と色で分けたアイコン(Platform の TrayIcons)と、ツールチップと暗い配色のメニュー。
// メニュー: 今の状態(押せない見出し) / 開く / 映像を止める(映している間だけ) / 終了。ダブルクリックで開く。Show() を呼ぶまでアイコンは出ない(確かめでは出さない)。
// 色は Theme.xaml のトークンと同じ値を ToolStripProfessionalRenderer の色の表に渡す。形は TabSpan v0.4.0 の Tray.cs にならった。
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using CamPane.Platform;
using Forms = System.Windows.Forms;

namespace CamPane.App;

public sealed class Tray : IDisposable
{
    private const int MaxTipLength = 63; // NotifyIcon.Text の上限(超えると例外)

    // Theme.xaml のトークンと同じ値
    private static readonly Color Surface = Color.FromArgb(0x18, 0x22, 0x2E);
    private static readonly Color Line = Color.FromArgb(0x2A, 0x37, 0x46);
    private static readonly Color LineHover = Color.FromArgb(0x3C, 0x4F, 0x63);
    private static readonly Color Hover = Color.FromArgb(0x27, 0x36, 0x47);
    private static readonly Color Text = Color.FromArgb(0xE6, 0xED, 0xF3);
    private static readonly Color TextMuted = Color.FromArgb(0x8F, 0xA3, 0xB5);
    private static readonly Color Danger = Color.FromArgb(0xF0, 0x61, 0x6D);

    private readonly Forms.NotifyIcon _icon = new();
    private readonly Forms.ToolStripMenuItem _header;
    private readonly Forms.ToolStripMenuItem _stopShowing;
    private readonly Dictionary<HostState, Icon> _icons = [];
    private readonly Dictionary<HostState, Bitmap> _headerImages = [];

    public Tray(Action open, Action stopShowing, Action exit)
    {
        foreach (var s in Enum.GetValues<HostState>())
        {
            _icons[s] = TrayIcons.Draw(ToTray(s), Forms.SystemInformation.SmallIconSize.Width);
            using var small = TrayIcons.Draw(ToTray(s), 16);
            _headerImages[s] = small.ToBitmap();
        }

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new DarkRenderer(),
            BackColor = Surface,
            ForeColor = Text,
            Padding = new Forms.Padding(2, 4, 2, 4),
            Font = new Font("Yu Gothic UI", 9.5f),
        };
        _header = new Forms.ToolStripMenuItem("") { Enabled = false };
        var openItem = new Forms.ToolStripMenuItem(Strings.Get("Tray_Open"), Glyph('', Text), (_, _) => open());
        openItem.Font = new Font(menu.Font, FontStyle.Bold); // 既定の行(太字)。字体はメニューと同じ
        _stopShowing = new Forms.ToolStripMenuItem(Strings.Get("Tray_StopShowing"), Glyph('', Danger), (_, _) => stopShowing()) { Tag = Danger };
        var exitItem = new Forms.ToolStripMenuItem(Strings.Get("Tray_Exit"), Glyph('', TextMuted), (_, _) => exit());
        menu.Items.AddRange([_header, new Forms.ToolStripSeparator(), openItem, _stopShowing, new Forms.ToolStripSeparator(), exitItem]);
        menu.HandleCreated += (_, _) => Theme.RoundCorners(menu.Handle, small: true);
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => open();
        Update(HostState.Waiting, Strings.Get("Tray_Waiting"));
    }

    public HostState State { get; private set; }

    public string Tip => _icon.Text;

    public bool StopShowingVisible => _stopShowing.Available;

    /// <summary>確かめ用: 右クリックのメニュー(開かずに絵にする)。</summary>
    internal Forms.ContextMenuStrip Menu => _icon.ContextMenuStrip!;

    public void Show() => _icon.Visible = true;

    internal static TrayState ToTray(HostState s) => s switch
    {
        HostState.Waiting => TrayState.Waiting,
        HostState.Connected => TrayState.Connected,
        HostState.Showing => TrayState.Showing,
        _ => TrayState.Problem,
    };

    /// <summary>部品の状態からアイコン・ツールチップ・メニューを描き直す。</summary>
    public void Refresh(AppHost host)
    {
        var name = host.Session?.DeviceName ?? "";
        var tip = host.State switch
        {
            HostState.Waiting => Strings.Get("Tray_Waiting"),
            HostState.Problem => Strings.Get("Tray_Problem"),
            HostState.Showing => Strings.Format("Tray_Showing", name),
            _ => Strings.Format("Tray_Connected", name),
        };
        Update(host.State, tip);
    }

    internal void Update(HostState state, string tip)
    {
        State = state;
        _icon.Icon = _icons[state];
        _icon.Text = tip.Length > MaxTipLength ? tip[..(MaxTipLength - 1)] + "…" : tip;
        _header.Text = tip;
        _header.Image = _headerImages[state];
        _stopShowing.Available = state == HostState.Showing;
    }

    /// <summary>Segoe Fluent Icons(無ければ MDL2)の字形を 16px の絵にする。どちらも無ければ絵なし。</summary>
    private static Bitmap? Glyph(char glyph, Color color)
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            using var font = new Font(name, 12, GraphicsUnit.Pixel);
            if (font.Name != name)
            {
                continue; // 入っていない(別の字体に置き換わった)
            }

            var bmp = new Bitmap(16, 16);
            using var g = Graphics.FromImage(bmp);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var brush = new SolidBrush(color);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(glyph.ToString(), font, brush, new RectangleF(0, 0, 16, 16), format);
            return bmp;
        }

        return null;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        foreach (var i in _icons.Values)
        {
            i.Dispose();
        }

        foreach (var b in _headerImages.Values)
        {
            b.Dispose();
        }
    }

    /// <summary>暗い配色の色の表(ToolStripProfessionalRenderer に渡す)。</summary>
    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;

        public override Color ImageMarginGradientBegin => Surface;

        public override Color ImageMarginGradientMiddle => Surface;

        public override Color ImageMarginGradientEnd => Surface;

        public override Color MenuBorder => LineHover;

        public override Color MenuItemBorder => Hover;

        public override Color MenuItemSelected => Hover;

        public override Color SeparatorDark => Line;

        public override Color SeparatorLight => Surface;
    }

    /// <summary>行は乗ったときだけ角の丸い地、文字は明るく(押せない見出しは薄く、止めるは赤)、区切りは細い線。</summary>
    private sealed class DarkRenderer() : Forms.ToolStripProfessionalRenderer(new DarkColors())
    {
        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                return;
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Hover);
            using var path = new GraphicsPath();
            var r = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            const float D = 8;
            path.AddArc(r.X, r.Y, D, D, 180, 90);
            path.AddArc(r.Right - D, r.Y, D, D, 270, 90);
            path.AddArc(r.Right - D, r.Bottom - D, D, D, 0, 90);
            path.AddArc(r.X, r.Bottom - D, D, D, 90, 90);
            path.CloseFigure();
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? TextMuted : e.Item.Tag is Color c ? c : Text;
            base.OnRenderItemText(e);
        }

        // 押せない見出しの絵(状態のアイコン)も灰色にせずそのまま描く
        protected override void OnRenderItemImage(Forms.ToolStripItemImageRenderEventArgs e)
        {
            if (e.Image is not null)
            {
                e.Graphics.DrawImage(e.Image, e.ImageRectangle);
            }
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(LineHover);
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
    }
}
