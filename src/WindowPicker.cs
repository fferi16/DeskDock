using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    /// The windows of one app, shown above its dock icon with live previews, like the taskbar does.
    /// Appears when the pointer rests on (or clicks) an app that has more than one window.
    class WindowPicker : Form
    {
        class Card
        {
            public IntPtr H, Thumb;
            public RectangleF R, ThumbR, CloseR;
            public string Title = "";
            public bool Minimized;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct THUMBPROPS
        {
            public int dwFlags;
            public RECT rcDestination, rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS props);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

        public bool IsOpen;
        public DockItem Item;

        float dpiScale = 1f;
        List<Card> cards = new List<Card>();
        int hover = -1;
        bool hoverClose, listMode, light = true;
        Rectangle screen, iconColumn;
        int anchorBottom, pad;
        WinTimer timer;
        Stopwatch watch = Stopwatch.StartNew();
        double outsideSince = -1, holdUntil = -1;
        Font font, glyphFont;
        Color bg, text, hoverColor;

        DockWindow dock;   // the dock this picker belongs to

        public WindowPicker(DockWindow owner)
        {
            dock = owner;
            Text = "DeskDock.Windows";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            timer = new WinTimer();
            timer.Interval = 80;
            timer.Tick += delegate { Tick(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;   // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        int U(double v) { return (int)Math.Round(v * dpiScale); }

        /// iconColumn: the strip of screen from the icon down to the screen edge; the pointer may travel through it.
        public void ShowFor(DockItem item, Rectangle iconColumn, int anchorBottom, Rectangle screen, double holdMs)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            if (font == null)
            {
                font = DockWindow.MakeFont(12.5f * dpiScale, FontStyle.Regular);
                glyphFont = new Font("Segoe Fluent Icons", 10f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch { }
            light = !(v is int) || (int)v != 0;
            bg = light ? Color.FromArgb(246, 246, 248) : Color.FromArgb(42, 42, 46);
            text = light ? Color.FromArgb(28, 28, 32) : Color.FromArgb(242, 242, 246);
            hoverColor = light ? Color.FromArgb(22, 0, 0, 0) : Color.FromArgb(30, 255, 255, 255);
            BackColor = bg;

            if (IsOpen && Item != item) DropThumbs();
            Item = item;
            this.iconColumn = iconColumn;
            this.anchorBottom = anchorBottom;
            this.screen = screen;
            pad = U(8);
            hover = -1; hoverClose = false;
            outsideSince = -1;
            holdUntil = holdMs > 0 ? watch.Elapsed.TotalMilliseconds + holdMs : -1;
            if (!IsHandleCreated) CreateHandle();
            Rebuild();
            if (!IsOpen)
            {
                IsOpen = true;
                Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                timer.Start();
            }
            Invalidate();
        }

        public void ClosePicker()
        {
            if (!IsOpen) return;
            IsOpen = false;
            timer.Stop();
            DropThumbs();
            cards.Clear();
            Hide();
            Item = null;
            if (dock != null && dock.IsHandleCreated) dock.Render();
        }

        void DropThumbs()
        {
            foreach (Card c in cards)
            {
                if (c.Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; }
            }
        }

        bool SameWindows()
        {
            if (Item == null || cards.Count != Item.Windows.Count) return false;
            foreach (Card c in cards) { if (!Item.Windows.Contains(c.H)) return false; }
            return true;
        }

        /// Lays the cards out (keeping their order), sizes and places the window, attaches the live previews.
        void Rebuild()
        {
            // keep the cards whose windows still exist, add the new ones at the end
            for (int i = cards.Count - 1; i >= 0; i--)
            {
                if (!Item.Windows.Contains(cards[i].H))
                {
                    if (cards[i].Thumb != IntPtr.Zero) DwmUnregisterThumbnail(cards[i].Thumb);
                    cards.RemoveAt(i);
                }
            }
            foreach (IntPtr win in Item.Windows)
            {
                bool known = false;
                foreach (Card c in cards) { if (c.H == win) { known = true; break; } }
                if (known) continue;
                Card n = new Card();
                n.H = win;
                cards.Add(n);
            }
            int count = cards.Count;
            if (count == 0) return;

            int maxW = (int)(screen.Width * 0.94);
            int gapC = U(4);
            int cardW = Math.Min(U(214), (maxW - 2 * pad - (count - 1) * gapC) / count);
            listMode = cardW < U(150);
            int w, h;
            if (listMode)
            {
                int rowH = U(34);
                w = U(380);
                h = 2 * pad + count * rowH;
                for (int i = 0; i < count; i++)
                {
                    Card c = cards[i];
                    c.R = new RectangleF(pad, pad + i * rowH, w - 2 * pad, rowH);
                    c.ThumbR = RectangleF.Empty;
                    c.CloseR = new RectangleF(c.R.Right - U(28), c.R.Y + (rowH - U(22)) / 2f, U(22), U(22));
                }
            }
            else
            {
                int thumbH = (int)((cardW - U(16)) * 0.60);
                int cardH = U(34) + thumbH + U(8);
                w = 2 * pad + count * cardW + (count - 1) * gapC;
                h = 2 * pad + cardH;
                for (int i = 0; i < count; i++)
                {
                    Card c = cards[i];
                    c.R = new RectangleF(pad + i * (cardW + gapC), pad, cardW, cardH);
                    c.ThumbR = new RectangleF(c.R.X + U(8), c.R.Y + U(34), cardW - U(16), thumbH);
                    c.CloseR = new RectangleF(c.R.Right - U(28), c.R.Y + U(6), U(22), U(22));
                }
            }

            int cx = iconColumn.Left + iconColumn.Width / 2;
            int x = cx - w / 2;
            if (x + w > screen.Right - U(8)) x = screen.Right - U(8) - w;
            if (x < screen.Left + U(8)) x = screen.Left + U(8);
            Native.SetWindowPos(Handle, IntPtr.Zero, x, anchorBottom - h, w, h, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);

            foreach (Card c in cards)
            {
                c.Title = Native.WindowText(c.H);
                c.Minimized = Native.IsIconic(c.H);
                if (listMode || c.Minimized)
                {
                    if (c.Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; }
                    continue;
                }
                if (c.Thumb == IntPtr.Zero && DwmRegisterThumbnail(Handle, c.H, out c.Thumb) != 0) { c.Thumb = IntPtr.Zero; continue; }
                SIZE src;
                if (DwmQueryThumbnailSourceSize(c.Thumb, out src) != 0 || src.cx <= 0 || src.cy <= 0) continue;
                float sc = Math.Min(c.ThumbR.Width / src.cx, c.ThumbR.Height / src.cy);
                float tw = src.cx * sc, th = src.cy * sc;
                float tx = c.ThumbR.X + (c.ThumbR.Width - tw) / 2, ty = c.ThumbR.Y + (c.ThumbR.Height - th) / 2;
                THUMBPROPS p = new THUMBPROPS();
                p.dwFlags = 0x1 | 0x4 | 0x8 | 0x10;   // destination, opacity, visible, whole window
                p.rcDestination = new RECT((int)tx, (int)ty, (int)(tx + tw), (int)(ty + th));
                p.opacity = 255;
                p.fVisible = true;
                p.fSourceClientAreaOnly = false;
                DwmUpdateThumbnailProperties(c.Thumb, ref p);
            }
            Invalidate();
        }

        void Tick()
        {
            if (!IsOpen || Item == null) return;
            if (!SameWindows())
            {
                if (Item.Windows.Count == 0) { ClosePicker(); return; }
                Rebuild();
            }
            else
            {
                // a window was minimised or restored meanwhile
                foreach (Card c in cards) { if (c.Minimized != Native.IsIconic(c.H)) { Rebuild(); break; } }
            }
            double now = watch.Elapsed.TotalMilliseconds;
            if (holdUntil > 0 && now < holdUntil) return;
            Point p = Cursor.Position;
            Rectangle me = Rectangle.Inflate(Bounds, U(10), U(10));
            Rectangle corridor = Rectangle.FromLTRB(Math.Min(me.Left, iconColumn.Left), me.Bottom - 2, Math.Max(me.Right, iconColumn.Right), iconColumn.Top + 2);
            bool inside = me.Contains(p) || iconColumn.Contains(p) || corridor.Contains(p);
            if (inside) outsideSince = -1;
            else if (outsideSince < 0) outsideSince = now;
            else if (now - outsideSince > 380) ClosePicker();
        }

        // ------------------------------------------------------------ drawing

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            Bitmap icon = Item != null ? (Item.IconBig ?? Item.IconRest) : null;
            using (StringFormat sf = new StringFormat())
            using (SolidBrush tb = new SolidBrush(text))
            using (SolidBrush hb = new SolidBrush(hoverColor))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                for (int i = 0; i < cards.Count; i++)
                {
                    Card c = cards[i];
                    if (i == hover) using (GraphicsPath p = Gfx.Rounded(c.R, U(8))) g.FillPath(hb, p);
                    float rowH = listMode ? c.R.Height : U(34);
                    int isz = U(16);
                    if (icon != null) g.DrawImage(icon, c.R.X + U(9), c.R.Y + (rowH - isz) / 2, isz, isz);
                    g.DrawString(c.Title, font, tb, new RectangleF(c.R.X + U(30), c.R.Y - 1, c.R.Width - U(30) - U(30), rowH), sf);
                    if (i == hover)
                    {
                        if (hoverClose) using (GraphicsPath p = Gfx.Rounded(c.CloseR, U(5))) using (SolidBrush rb = new SolidBrush(Color.FromArgb(255, 226, 60, 52))) g.FillPath(rb, p);
                        using (StringFormat cf = new StringFormat())
                        using (SolidBrush cb = new SolidBrush(hoverClose ? Color.White : text))
                        {
                            cf.Alignment = StringAlignment.Center; cf.LineAlignment = StringAlignment.Center;
                            g.DrawString("", glyphFont, cb, new RectangleF(c.CloseR.X, c.CloseR.Y + 1, c.CloseR.Width, c.CloseR.Height), cf);
                        }
                    }
                    if (!listMode && (c.Minimized || c.Thumb == IntPtr.Zero))
                    {
                        // no live picture of a minimised window: show the app icon instead
                        using (GraphicsPath p = Gfx.Rounded(c.ThumbR, U(6))) g.FillPath(hb, p);
                        int big = (int)Math.Min(c.ThumbR.Height * 0.5f, U(56));
                        if (icon != null) g.DrawImage(icon, c.ThumbR.X + (c.ThumbR.Width - big) / 2, c.ThumbR.Y + (c.ThumbR.Height - big) / 2, big, big);
                    }
                }
            }
        }

        // ------------------------------------------------------------ mouse

        int Hit(Point p, out bool onClose)
        {
            onClose = false;
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].R.Contains(p)) { onClose = cards[i].CloseR.Contains(p); return i; }
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool oc;
            int h = Hit(e.Location, out oc);
            if (h != hover || oc != hoverClose) { hover = h; hoverClose = oc; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; hoverClose = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            bool oc;
            int i = Hit(e.Location, out oc);
            if (i < 0) return;
            IntPtr h = cards[i].H;
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && oc))
            {
                Native.PostMessage(h, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_CLOSE, IntPtr.Zero);
                holdUntil = watch.Elapsed.TotalMilliseconds + 600;   // stay while the list updates
            }
            else if (e.Button == MouseButtons.Left)
            {
                ClosePicker();
                DockWindow.ActivateWindow(h);
            }
        }
    }
}
