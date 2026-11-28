using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskDock
{
    /// Rounded, flat pop-up menus with a blue highlight.
    static class Menus
    {
        static Font font;

        public static ContextMenuStrip Create()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            Style(m);
            return m;
        }

        public static void Style(ToolStripDropDownMenu m)
        {
            if (font == null) font = new Font("Segoe UI", 9.75f);
            m.Renderer = new MenuRenderer();
            m.Font = font;
            m.ShowImageMargin = false;
            m.ShowCheckMargin = true;
            m.Padding = new Padding(0, 5, 0, 5);
        }

        public static void Style(ToolStripMenuItem parent)
        {
            ToolStripDropDownMenu dd = parent.DropDown as ToolStripDropDownMenu;
            if (dd != null) Style(dd);
        }

        public static ToolStripMenuItem Add(ToolStripItemCollection items, string text, EventHandler click)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            mi.Padding = new Padding(2, 3, 8, 3);
            if (click != null) mi.Click += click;
            items.Add(mi);
            return mi;
        }
    }

    class MenuRenderer : ToolStripProfessionalRenderer
    {
        bool light;
        Color bg, text, disabled, sep;
        static readonly Color Accent = Color.FromArgb(255, 36, 118, 238);

        public MenuRenderer()
        {
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch { }
            light = !(v is int) || (int)v != 0;
            bg = light ? Color.FromArgb(247, 247, 248) : Color.FromArgb(44, 44, 46);
            text = light ? Color.FromArgb(28, 28, 30) : Color.FromArgb(240, 240, 242);
            disabled = light ? Color.FromArgb(160, 160, 164) : Color.FromArgb(120, 120, 124);
            sep = light ? Color.FromArgb(222, 222, 226) : Color.FromArgb(72, 72, 76);
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            int round = 2;   // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(e.ToolStrip.Handle, 33, ref round, 4);
            using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(5, 1, e.Item.Width - 10, e.Item.Height - 2);
            using (GraphicsPath p = Gfx.Rounded(r, 5))
            using (SolidBrush b = new SolidBrush(Accent)) e.Graphics.FillPath(b, p);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool sel = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            e.TextColor = sel ? Color.White : (e.Item.Enabled ? text : disabled);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(sep)) e.Graphics.DrawLine(p, 12, y, e.Item.Width - 12, y);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            bool sel = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            Rectangle r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(sel ? Color.White : text, 1.7f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - 4.5f, cy), new PointF(cx - 1.5f, cy + 3.2f), new PointF(cx + 4.5f, cy - 3.6f) });
            }
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            bool sel = e.Item != null && e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            e.ArrowColor = sel ? Color.White : text;
            base.OnRenderArrow(e);
        }
    }
}
