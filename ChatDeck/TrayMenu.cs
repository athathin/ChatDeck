using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace ChatDeck;

/// <summary>
/// The tray icon's right-click menu in ChatDeck's own look: the app's dark colors and font, an icon per item (the same icon font as the
/// app's sections), the accent color for ticks, rounded highlights and rounded corners.
/// </summary>
internal static class TrayMenu
{
    // (read each time: the look can change while ChatDeck runs)
    private static Color Panel => DeckUpdates.Theme.Map(Color.FromArgb(0x1D, 0x1F, 0x28));
    private static Color Hover => DeckUpdates.Theme.Map(Color.FromArgb(0x30, 0x34, 0x4A));
    private static Color Line => DeckUpdates.Theme.Map(Color.FromArgb(0x35, 0x39, 0x48));
    private static Color Text => DeckUpdates.Theme.Map(Color.FromArgb(0xF2, 0xF2, 0xF7));
    private static Color Muted => DeckUpdates.Theme.Map(Color.FromArgb(0x9A, 0x9D, 0xB0));
    private static Color Accent => DeckUpdates.Theme.Map(Color.FromArgb(0x7C, 0x5C, 0xFF));

    public const string OpenGlyph = "\uE8A7", ChatGlyph = "\uE8BD", CodeGlyph = "\uE943", FreeGlyph = "\uE950", QuickGlyph = "\uE945", ExitGlyph = "\uE7E8";

    private const string CheckGlyph = "";

    /// <summary>Segoe Fluent Icons (Windows 11), else Segoe MDL2 Assets: picked once.</summary>
    private static readonly Font IconFont = new Font("Segoe Fluent Icons", 10.5f) is { Name: "Segoe Fluent Icons" } fluent ? fluent : new Font("Segoe MDL2 Assets", 10.5f);

    public static void Style(Forms.ContextMenuStrip menu)
    {
        menu.Renderer = new Renderer();
        menu.Font = new Font("Segoe UI", 10f);
        menu.BackColor = Panel;
        menu.ForeColor = Text;
        DeckUpdates.Theme.Changed += () => { menu.BackColor = Panel; menu.ForeColor = Text; };
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.Padding = new Forms.Padding(4, 6, 4, 6);
        menu.Opened += (_, _) => Native.RoundSmall(menu.Handle, (Line.B << 16) | (Line.G << 8) | Line.R);
    }

    /// <summary>An item with an icon (drawn by the renderer from its tag).</summary>
    public static Forms.ToolStripMenuItem Item(string text, string glyph, EventHandler click, bool check = false)
    {
        var item = new GlyphItem(text) { Tag = glyph, Checked = check };
        item.Click += click;
        return item;
    }

    private const int IconWidth = 34, TickWidth = 26;

    /// <summary>A menu item with room for its icon on the left and the tick on the right.</summary>
    private sealed class GlyphItem(string text) : Forms.ToolStripMenuItem(text)
    {
        /// <summary>The menu's width (set by Fit), so every highlight reaches the right edge, not just the widest item's.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Wide { get; set; }

        public override Size GetPreferredSize(Size constrainingSize)
        {
            var text = Forms.TextRenderer.MeasureText(Text, Font);
            return new Size(Math.Max(Wide, Math.Max(190, text.Width + IconWidth + TickWidth + 20)), 34);
        }
    }

    public static Forms.ToolStripSeparator Separator() => new();

    /// <summary>Sizes the menu to its items (its own layout ignores their room for icon and tick). Call after filling it.</summary>
    public static void Fit(Forms.ContextMenuStrip menu)
    {
        var width = 0;
        var height = menu.Padding.Vertical + 2;
        foreach (Forms.ToolStripItem item in menu.Items)
        {
            if (item is GlyphItem g) g.Wide = 0; // measured afresh each time (Fit runs again when an item's text changes)
            var size = item.GetPreferredSize(Size.Empty);
            if (item is GlyphItem) width = Math.Max(width, size.Width);
            height += size.Height + item.Margin.Vertical;
        }
        // every item spans the whole menu: Windows lays items out from x=0 but separators from x=2, so the renderer
        // places highlights and lines by the menu's edges (Inset), not the item's, and they all line up
        var full = width + menu.Padding.Horizontal;
        foreach (Forms.ToolStripItem item in menu.Items)
        {
            if (item is GlyphItem glyph) glyph.Wide = full;
            else
            {
                item.AutoSize = false;
                item.Width = full;
            }
        }
        // exactly the items plus the padding (the 1-pixel border is drawn over the padding), so no gap on the right
        menu.AutoSize = false;
        menu.Size = new Size(full, height);
        menu.PerformLayout();
    }

    /// <summary>Gap between the menu's edge and a highlight, the same on both sides.</summary>
    private const int Inset = 5;

    private sealed class Renderer : Forms.ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) => e.Graphics.Clear(Panel);

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Line);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(Inset - e.Item.Bounds.X, 1, (e.ToolStrip?.Width ?? e.Item.Width) - 2 * Inset, e.Item.Height - 2);
            using var path = Rounded(r, 6);
            using var brush = new SolidBrush(Hover);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Line);
            var y = e.Item.Height / 2;
            var left = Inset + 6 - e.Item.Bounds.X;
            e.Graphics.DrawLine(pen, left, y, left + (e.ToolStrip?.Width ?? e.Item.Width) - 2 * (Inset + 6), y);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var bounds = e.Item.ContentRectangle;
            var color = e.Item.Enabled ? Text : Muted;

            if (e.Item.Tag is string glyph)
            {
                var iconRect = new Rectangle(bounds.X, bounds.Y, IconWidth, bounds.Height);
                Forms.TextRenderer.DrawText(g, glyph, IconFont, iconRect, e.Item is Forms.ToolStripMenuItem { Checked: true } ? Accent : Muted,
                    Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.NoPadding);
            }
            var textRect = new Rectangle(bounds.X + IconWidth, bounds.Y, bounds.Width - IconWidth - TickWidth, bounds.Height);
            Forms.TextRenderer.DrawText(g, e.Text, e.TextFont, textRect, color,
                Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.EndEllipsis | Forms.TextFormatFlags.NoPrefix);

            if (e.Item is Forms.ToolStripMenuItem { Checked: true })
            {
                var tickRect = new Rectangle(bounds.Right - TickWidth, bounds.Y, TickWidth, bounds.Height);
                Forms.TextRenderer.DrawText(g, CheckGlyph, IconFont, tickRect, Accent,
                    Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.NoPadding);
            }
        }

        // ticks are drawn on the right with the text (no check margin)
        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e) { }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}

