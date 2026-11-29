using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    /// The dock's size and magnification, on two sliders. The docks follow while a slider moves;
    /// the space they keep free on the screen (and config.json) follows when it is let go.
    class DockSettingsWindow : Form
    {
        public const int MinSize = 24, MaxSize = 96;
        public const double MaxMagnify = 2.2;

        class Slider
        {
            public string Label, Low, High;
            public double Min, Max, Value;
            public RectangleF Track, Row;
        }

        public bool IsOpen;

        float dpiScale = 1f;
        int W, H, P;
        Slider size, magnify;
        Slider[] sliders;
        Slider dragging, focus;
        int hoverClose;   // 0 no, 1 yes
        bool light = true, previewDirty;
        double commitDue = -1, showcaseOffDue = -1;
        RectangleF closeRect;
        WinTimer timer;
        Stopwatch watch = Stopwatch.StartNew();
        Font title, label, small, glyph;
        Color bg, text, dim, track, hoverColor;
        static readonly Color Accent = Color.FromArgb(255, 36, 118, 238);

        public DockSettingsWindow()
        {
            Text = "DeskDock.Settings";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            size = new Slider();
            size.Label = L.T("Méret", "Size"); size.Low = L.T("Kicsi", "Small"); size.High = L.T("Nagy", "Large");
            size.Min = MinSize; size.Max = MaxSize;
            magnify = new Slider();
            magnify.Label = L.T("Nagyítás", "Magnification"); magnify.Low = L.T("Ki", "Off"); magnify.High = L.T("Nagy", "Large");
            magnify.Min = 1.0; magnify.Max = MaxMagnify;
            sliders = new Slider[] { size, magnify };
            focus = size;
            timer = new WinTimer();
            timer.Interval = 30;
            timer.Tick += delegate { Tick(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;   // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        int U(double v) { return (int)Math.Round(v * dpiScale); }

        void Metrics()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            P = U(22);
            W = U(380);
            float y = P + U(34);
            foreach (Slider s in sliders)
            {
                s.Row = new RectangleF(P, y, W - 2 * P, U(62));
                s.Track = new RectangleF(P + U(52), y + U(34), W - 2 * P - U(104), U(4));
                y += U(70);
            }
            H = (int)y + U(8);
            closeRect = new RectangleF(W - P - U(18), P - U(5), U(26), U(26));
            if (title == null)
            {
                title = DockWindow.MakeFont(15f * dpiScale, FontStyle.Bold);
                label = DockWindow.MakeFont(13f * dpiScale, FontStyle.Regular);
                small = DockWindow.MakeFont(11.5f * dpiScale, FontStyle.Regular);
                glyph = new Font("Segoe Fluent Icons", 10f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch { }
            light = !(v is int) || (int)v != 0;
            bg = light ? Color.FromArgb(247, 247, 249) : Color.FromArgb(40, 40, 44);
            text = light ? Color.FromArgb(28, 28, 32) : Color.FromArgb(242, 242, 246);
            dim = light ? Color.FromArgb(120, 120, 128) : Color.FromArgb(160, 160, 168);
            track = light ? Color.FromArgb(48, 0, 0, 0) : Color.FromArgb(60, 255, 255, 255);
            hoverColor = light ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255);
            BackColor = bg;
        }

        void ReadValues()
        {
            Config c = App.Cfg;
            size.Value = Math.Max(MinSize, Math.Min(MaxSize, c.IconSize));
            magnify.Value = c.Magnify ? Math.Max(1.0, Math.Min(MaxMagnify, c.MaxScale)) : 1.0;
        }

        /// Opens on the display the pointer is on, above its dock.
        public void Open()
        {
            Metrics();
            ReadValues();
            Rectangle scr = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(scr.Left + (scr.Width - W) / 2, scr.Bottom - H - U(150), W, H);
            IsOpen = true;
            Show();
            Activate();
            if (Native.GetForegroundWindow() != Handle && !Native.SetForegroundWindow(Handle))
            {
                Native.TapKey(0x12);   // an Alt tap lifts the foreground lock
                Native.SetForegroundWindow(Handle);
            }
            timer.Start();
            Invalidate();
        }

        public void CloseSettings()
        {
            if (!IsOpen) return;
            IsOpen = false;
            dragging = null;
            App.SetShowcase(false);
            if (previewDirty) { App.PreviewDockSizes(); previewDirty = false; }
            if (commitDue > 0) { commitDue = -1; App.CommitDockSizes(); }
            timer.Stop();
            Hide();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            CloseSettings();
        }

        // ------------------------------------------------------------ values

        void SetValue(Slider s, double v, bool settled)
        {
            v = Math.Max(s.Min, Math.Min(s.Max, v));
            if (s == size) v = Math.Round(v);
            else if (v < 1.04) v = 1.0;   // the left end means: no magnification
            bool changed = v != s.Value;
            s.Value = v;
            Config c = App.Cfg;
            if (s == size) c.IconSize = (int)v;
            else if (v <= 1.0) c.Magnify = false;   // keep the last strength for the on/off switch in the menu
            else { c.Magnify = true; c.MaxScale = Math.Round(v, 2); }
            if (changed) { previewDirty = true; Invalidate(); }
            // Moving the reserved space (and every maximised window with it) waits until the slider is let go.
            commitDue = watch.Elapsed.TotalMilliseconds + (settled ? 350 : 100000);
        }

        void Tick()
        {
            if (previewDirty)
            {
                previewDirty = false;
                App.PreviewDockSizes();
            }
            if (commitDue > 0 && watch.Elapsed.TotalMilliseconds >= commitDue)
            {
                commitDue = -1;
                App.CommitDockSizes();
            }
            if (showcaseOffDue > 0 && dragging == null && watch.Elapsed.TotalMilliseconds >= showcaseOffDue)
            {
                showcaseOffDue = -1;
                App.SetShowcase(false);
            }
        }

        double ValueAt(Slider s, float x)
        {
            double t = (x - s.Track.Left) / s.Track.Width;
            return s.Min + Math.Max(0, Math.Min(1, t)) * (s.Max - s.Min);
        }

        float KnobX(Slider s)
        {
            return s.Track.Left + (float)((s.Value - s.Min) / (s.Max - s.Min)) * s.Track.Width;
        }

        // ------------------------------------------------------------ drawing

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (StringFormat sf = new StringFormat())
            using (SolidBrush tb = new SolidBrush(text))
            using (SolidBrush db = new SolidBrush(dim))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(L.T("Dokk", "Dock"), title, tb, new RectangleF(P - U(1), P - U(6), W, U(28)), sf);

                if (hoverClose == 1) using (GraphicsPath p = Gfx.Rounded(closeRect, closeRect.Width / 2)) using (SolidBrush hb = new SolidBrush(hoverColor)) g.FillPath(hb, p);
                sf.Alignment = StringAlignment.Center;
                g.DrawString("", glyph, tb, new RectangleF(closeRect.X, closeRect.Y + 1, closeRect.Width, closeRect.Height), sf);

                foreach (Slider s in sliders)
                {
                    sf.Alignment = StringAlignment.Near;
                    g.DrawString(s.Label, label, tb, new RectangleF(s.Row.X, s.Row.Y, s.Row.Width, U(22)), sf);
                    float cy = s.Track.Y + s.Track.Height / 2;
                    sf.Alignment = StringAlignment.Far;
                    g.DrawString(s.Low, small, db, new RectangleF(s.Row.X - U(4), cy - U(11), s.Track.Left - s.Row.X - U(6), U(22)), sf);
                    sf.Alignment = StringAlignment.Near;
                    g.DrawString(s.High, small, db, new RectangleF(s.Track.Right + U(10), cy - U(11), s.Row.Right - s.Track.Right, U(22)), sf);
                    PaintSlider(g, s);
                }
            }
        }

        void PaintSlider(Graphics g, Slider s)
        {
            RectangleF t = s.Track;
            float kx = KnobX(s), cy = t.Y + t.Height / 2;
            using (GraphicsPath p = Gfx.Rounded(t, t.Height / 2))
            using (SolidBrush b = new SolidBrush(track)) g.FillPath(b, p);
            RectangleF fill = new RectangleF(t.X, t.Y, Math.Max(t.Height, kx - t.X), t.Height);
            using (GraphicsPath p = Gfx.Rounded(fill, t.Height / 2))
            using (SolidBrush b = new SolidBrush(Accent)) g.FillPath(b, p);
            float r = U(10);
            RectangleF knob = new RectangleF(kx - r, cy - r, 2 * r, 2 * r);
            for (int k = 3; k >= 1; k--)
            {
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(16, 0, 0, 0)))
                    g.FillEllipse(sb, knob.X - k * 0.6f, knob.Y - k * 0.6f + U(1), knob.Width + k * 1.2f, knob.Height + k * 1.2f);
            }
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, knob);
            using (Pen pen = new Pen(Color.FromArgb(s == dragging ? 110 : 60, 0, 0, 0), 1f)) g.DrawEllipse(pen, knob);
            if (s == focus && dragging == null && ContainsFocus)
            {
                using (Pen pen = new Pen(Color.FromArgb(90, Accent), U(2))) g.DrawEllipse(pen, RectangleF.Inflate(knob, U(2.5), U(2.5)));
            }
        }

        /// Diagnostics: the window drawn into a picture, nothing shown on screen.
        public Bitmap Preview()
        {
            Metrics();
            ReadValues();
            Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b)) OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, W, H)));
            return b;
        }

        // ------------------------------------------------------------ mouse and keys

        Slider SliderAt(Point p)
        {
            foreach (Slider s in sliders)
            {
                RectangleF hit = RectangleF.FromLTRB(s.Track.Left - U(14), s.Track.Top - U(16), s.Track.Right + U(14), s.Track.Bottom + U(16));
                if (hit.Contains(p)) return s;
            }
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (closeRect.Contains(e.Location)) { CloseSettings(); return; }
            Slider s = SliderAt(e.Location);
            if (s == null) return;
            dragging = s; focus = s;
            Capture = true;
            if (s == magnify) App.SetShowcase(true);
            SetValue(s, ValueAt(s, e.X), false);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging != null) { SetValue(dragging, ValueAt(dragging, e.X), false); return; }
            int hc = closeRect.Contains(e.Location) ? 1 : 0;
            if (hc != hoverClose) { hoverClose = hc; Invalidate(); }
            Cursor = SliderAt(e.Location) != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging == null) return;
            Slider s = dragging;
            dragging = null;
            Capture = false;
            SetValue(s, s.Value, true);
            if (s == magnify) App.SetShowcase(false);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Slider s = SliderAt(PointToClient(Cursor.Position)) ?? focus;
            focus = s;
            Step(s, e.Delta > 0 ? 1 : -1);
        }

        void Step(Slider s, int dir)
        {
            double step = s == size ? 2 : 0.05;
            SetValue(s, s.Value + dir * step, true);
            if (s == magnify)
            {
                // show the new magnification for a moment, as when the slider is dragged
                App.SetShowcase(true);
                showcaseOffDue = watch.Elapsed.TotalMilliseconds + 900;
            }
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Escape) { CloseSettings(); return true; }
            if (k == Keys.Left || k == Keys.Down) { Step(focus, -1); return true; }
            if (k == Keys.Right || k == Keys.Up) { Step(focus, 1); return true; }
            if (k == Keys.Tab) { focus = focus == size ? magnify : size; Invalidate(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
