using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    /// The thin bar across the top: system menu, the app in front, status icons and the clock.
    class MenuBarWindow : LayeredForm
    {
        class Zone
        {
            public string Id;
            public RectangleF R;
        }

        public Config Cfg;
        public readonly string Device;   // the display this bar belongs to (\\.\DISPLAYn)
        float dpiScale = 1f;
        Rectangle screen;
        int barH;
        TextureBrush glass;
        int glassVersion = -1;
        public int BarHeight { get { return barH; } }
        public Rectangle ScreenBounds { get { return screen; } }
        public bool IsPrimary { get { return Device == Screen.PrimaryScreen.DeviceName; } }
        List<Zone> zones = new List<Zone>();
        string hoverId, openId;
        string appName = "", clockText = "";
        Font font, bold, glyphs;
        WinTimer timer;
        int tick;
        bool light = true, fullscreen, appBar;
        bool hasBattery, charging;
        int batteryPct, net;   // net: 0 offline, 1 Wi-Fi, 2 cable

        public MenuBarWindow(Config cfg) : this(cfg, Screen.PrimaryScreen) { }

        /// One bar per display, as on a Mac with several screens.
        public MenuBarWindow(Config cfg, Screen display)
        {
            Cfg = cfg;
            Device = display.DeviceName;
            Text = display.Primary ? "DeskDock.MenuBar" : "DeskDock.MenuBar " + display.DeviceName.TrimStart('\\', '.');
            ReadTheme();
            Metrics();
            ReadStatus();
            clockText = ClockText();
            appName = L.T("Fájlkezelő", "File Explorer");
            timer = new WinTimer();
            timer.Interval = 1000;
            timer.Tick += delegate { Tick(); };
        }

        int U(double v) { return (int)Math.Round(v * dpiScale); }

        void ReadTheme()
        {
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1);
                light = !(v is int) || (int)v != 0;
            }
            catch { light = true; }
        }

        void Metrics()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            Screen mine = Screen.PrimaryScreen;
            foreach (Screen s in Screen.AllScreens) { if (s.DeviceName == Device) mine = s; }
            screen = mine.Bounds;
            barH = U(26);
            if (font != null) { font.Dispose(); bold.Dispose(); glyphs.Dispose(); }
            font = DockWindow.MakeFont(U(13), FontStyle.Regular);
            bold = DockWindow.MakeFont(U(13), FontStyle.Bold);
            glyphs = new Font("Segoe Fluent Icons", U(14), FontStyle.Regular, GraphicsUnit.Pixel);
            if (!glyphs.Name.StartsWith("Segoe Fluent", StringComparison.OrdinalIgnoreCase))
            {
                glyphs.Dispose();
                glyphs = new Font("Segoe MDL2 Assets", U(14), FontStyle.Regular, GraphicsUnit.Pixel);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RegisterAppBar();
            Render();
            timer.Start();
        }

        public void RegisterAppBar()
        {
            if (appBar) AppBars.Unregister(Handle);
            AppBars.Register(Handle);
            appBar = true;
            AppBars.Reserve(Handle, Native.ABE_TOP, new RECT(screen.Left, screen.Top, screen.Right, screen.Top + barH), barH);
        }

        public void Shutdown()
        {
            timer.Stop();
            if (appBar && IsHandleCreated) { AppBars.Unregister(Handle); appBar = false; }
        }

        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg == AppBars.CallbackMsg)
            {
                if (m.WParam.ToInt32() == Native.ABN_FULLSCREENAPP)
                {
                    fullscreen = m.LParam != IntPtr.Zero && !App.LauncherOpen;
                    Render();
                }
                return;
            }
            // Display changes are handled once for all bars (App.OnDisplayChange), from the dock.
            base.WndProc(ref m);
        }

        public void Relayout()
        {
            Metrics();
            if (appBar) RegisterAppBar();
            Render();
        }

        public void ThemeChanged() { ReadTheme(); Render(); }

        /// README pictures: the bar drawn into a picture.
        public Bitmap SnapshotBar(string name)
        {
            appName = name;
            Render();
            return new Bitmap(Surface);
        }

        /// Keeps a button looking pressed while its panel is open.
        public void SetOpen(string id, bool on)
        {
            openId = on ? id : null;
            Render();
        }

        public void SetAppName(string name)
        {
            if (name == appName) return;
            appName = name;
            Render();
        }

        // ------------------------------------------------------------ status

        string ClockText()
        {
            DateTime n = DateTime.Now;
            if (L.Hungarian)
            {
                CultureInfo hu = CultureInfo.GetCultureInfo("hu-HU");
                return n.ToString("MMM d.", hu) + " " + n.ToString("ddd", hu).TrimEnd('.') + "  " + n.ToString("H:mm");
            }
            return n.ToString("ddd MMM d", CultureInfo.InvariantCulture) + "  " + n.ToString("H:mm");
        }

        public void ReadStatus()
        {
            PowerStatus ps = SystemInformation.PowerStatus;
            hasBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && ps.BatteryLifePercent <= 1f;
            batteryPct = (int)Math.Round(ps.BatteryLifePercent * 100);
            charging = ps.PowerLineStatus == PowerLineStatus.Online;
            int n = 0;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;   // virtual adapters without a route
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) { n = 1; break; }
                    n = 2;
                }
            }
            catch { }
            net = n;
        }

        void Tick()
        {
            tick++;
            bool dirty = false;
            string c = ClockText();
            if (c != clockText) { clockText = c; dirty = true; }
            if (tick % 10 == 0)
            {
                int p = batteryPct, n = net; bool ch = charging;
                ReadStatus();
                if (p != batteryPct || n != net || ch != charging) dirty = true;
            }
            if (dirty) Render();
        }

        // ------------------------------------------------------------ drawing

        public void Render()
        {
            EnsureSurface(screen.Width, barH);
            using (Graphics g = Graphics.FromImage(Surface))
            {
                g.Clear(Color.Transparent);
                if (!fullscreen) PaintAll(g);
            }
            Present(screen.Left, screen.Top, 255);
        }

        void PaintAll(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            zones.Clear();

            Bitmap top = Backdrop.TopFor(screen);   // this display's own softened strip
            bool glassy = top != null && top.Height >= barH;
            if (glassy)
            {
                if (glass == null || glassVersion != Backdrop.Version)
                {
                    if (glass != null) glass.Dispose();
                    glass = new TextureBrush(top, WrapMode.Clamp);
                    glassVersion = Backdrop.Version;
                }
                g.FillRectangle(glass, 0, 0, SurfW, barH);
            }
            int a = glassy ? (light ? 138 : 150) : App.BarAlpha;
            using (SolidBrush b = new SolidBrush(light ? Color.FromArgb(a, 247, 247, 249) : Color.FromArgb(a, 30, 30, 33)))
                g.FillRectangle(b, 0, 0, SurfW, barH);
            using (Pen p = new Pen(Color.FromArgb(light ? 34 : 90, 0, 0, 0), 1f))
                g.DrawLine(p, 0, barH - 0.5f, SurfW, barH - 0.5f);

            Color fg = light ? Color.FromArgb(242, 20, 20, 24) : Color.FromArgb(246, 255, 255, 255);
            int hp = U(8);

            // left side
            float x = U(6);
            RectangleF lz = AddZone("logo", x, U(15) + 2 * hp, g);
            DrawLogo(g, lz, fg);
            x = lz.Right;
            float aw = TextWidth(g, appName, bold) + 2 * hp;
            RectangleF az = AddZone("app", x, aw, g);
            DrawText(g, appName, bold, az, fg);

            // right side, from the edge inwards
            float rx = SurfW - U(6);
            float cw = TextWidth(g, clockText, font) + 2 * hp;
            RectangleF cz = AddZone("clock", rx - cw, cw, g);
            DrawText(g, clockText, font, cz, fg);
            rx = cz.Left;

            RectangleF ccz = AddZone("cc", rx - (U(15) + 2 * hp), U(15) + 2 * hp, g);
            DrawSliders(g, ccz, fg);
            rx = ccz.Left;

            RectangleF sz = AddZone("search", rx - (U(15) + 2 * hp), U(15) + 2 * hp, g);
            DrawGlyph(g, "", sz, fg);
            rx = sz.Left;

            if (hasBattery)
            {
                string pct = batteryPct + "%";
                float bw = TextWidth(g, pct, font) + U(5) + U(25) + 2 * hp;
                RectangleF bz = AddZone("bat", rx - bw, bw, g);
                DrawBattery(g, bz, pct, fg, hp);
                rx = bz.Left;
            }

            RectangleF nz = AddZone("net", rx - (U(16) + 2 * hp), U(16) + 2 * hp, g);
            DrawGlyph(g, net == 2 ? "" : "", nz, net == 0 ? Color.FromArgb(90, fg) : fg);
            rx = nz.Left;

            RectangleF vz = AddZone("vol", rx - (U(16) + 2 * hp), U(16) + 2 * hp, g);
            DrawGlyph(g, "", vz, fg);
            rx = vz.Left;

            RectangleF tz = AddZone("tray", rx - (U(13) + 2 * hp), U(13) + 2 * hp, g);
            DrawGlyph(g, "", tz, fg);
        }

        RectangleF AddZone(string id, float x, float w, Graphics g)
        {
            Zone z = new Zone();
            z.Id = id;
            z.R = new RectangleF(x, 0, w, barH);
            zones.Add(z);
            if (id == hoverId || id == openId)
            {
                RectangleF h = new RectangleF(x + 1, U(3), w - 2, barH - 2 * U(3));
                using (GraphicsPath p = Gfx.Rounded(h, U(5)))
                using (SolidBrush b = new SolidBrush(light ? Color.FromArgb(id == openId ? 44 : 28, 0, 0, 0) : Color.FromArgb(id == openId ? 70 : 44, 255, 255, 255)))
                    g.FillPath(b, p);
            }
            return z.R;
        }

        float TextWidth(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return g.MeasureString(s, f, 4000, StringFormat.GenericTypographic).Width + U(3);
        }

        void DrawText(Graphics g, string s, Font f, RectangleF r, Color c)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, new RectangleF(r.X - 20, r.Y - 1, r.Width + 40, r.Height), sf);
            }
        }

        void DrawGlyph(Graphics g, string s, RectangleF r, Color c)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, glyphs, b, new RectangleF(r.X - 20, r.Y + 1, r.Width + 40, r.Height), sf);
            }
        }

        /// Four tiles: the system menu.
        void DrawLogo(Graphics g, RectangleF r, Color c)
        {
            float t = U(6), sp = U(2);
            float x0 = r.X + (r.Width - (2 * t + sp)) / 2, y0 = (barH - (2 * t + sp)) / 2f;
            using (SolidBrush b = new SolidBrush(c))
            {
                for (int i = 0; i < 4; i++)
                {
                    RectangleF q = new RectangleF(x0 + (i % 2) * (t + sp), y0 + (i / 2) * (t + sp), t, t);
                    using (GraphicsPath p = Gfx.Rounded(q, U(1.4))) g.FillPath(b, p);
                }
            }
        }

        /// Two sliders: quick settings.
        void DrawSliders(Graphics g, RectangleF r, Color c)
        {
            float w = U(15), x0 = r.X + (r.Width - w) / 2, cy = barH / 2f;
            float dy = U(3.5), knob = U(5);
            using (Pen p = new Pen(c, Math.Max(1.2f, U(1.4))))
            using (SolidBrush b = new SolidBrush(c))
            using (SolidBrush hole = new SolidBrush(Color.FromArgb(255, light ? 247 : 30, light ? 247 : 30, light ? 249 : 33)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, x0, cy - dy, x0 + w, cy - dy);
                g.DrawLine(p, x0, cy + dy, x0 + w, cy + dy);
                float k1 = x0 + w * 0.68f, k2 = x0 + w * 0.3f;
                g.FillEllipse(hole, k1 - knob / 2 - 1, cy - dy - knob / 2 - 1, knob + 2, knob + 2);
                g.FillEllipse(b, k1 - knob / 2, cy - dy - knob / 2, knob, knob);
                g.FillEllipse(hole, k2 - knob / 2 - 1, cy + dy - knob / 2 - 1, knob + 2, knob + 2);
                g.FillEllipse(b, k2 - knob / 2, cy + dy - knob / 2, knob, knob);
            }
        }

        void DrawBattery(Graphics g, RectangleF r, string pct, Color c, int hp)
        {
            float tw = TextWidth(g, pct, font);
            DrawText(g, pct, font, new RectangleF(r.X + hp, 0, tw, barH), c);
            float bw = U(22), bh = U(11);
            float bx = r.X + hp + tw + U(5), by = (barH - bh) / 2f;
            RectangleF body = new RectangleF(bx, by, bw, bh);
            using (GraphicsPath p = Gfx.Rounded(body, U(3)))
            using (Pen pen = new Pen(Color.FromArgb(150, c), 1f)) g.DrawPath(pen, p);
            using (SolidBrush nub = new SolidBrush(Color.FromArgb(150, c)))
                g.FillRectangle(nub, body.Right + 1, by + bh * 0.3f, U(1.6), bh * 0.4f);
            float inner = (bw - U(4)) * Math.Max(0.06f, Math.Min(1f, batteryPct / 100f));
            Color fill = charging ? Color.FromArgb(255, 48, 190, 86) : (batteryPct <= 20 ? Color.FromArgb(255, 240, 70, 60) : c);
            using (GraphicsPath p = Gfx.Rounded(new RectangleF(bx + U(2), by + U(2), inner, bh - U(4)), U(1.5)))
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
        }

        // ------------------------------------------------------------ mouse

        string Hit(Point p)
        {
            foreach (Zone z in zones) { if (z.R.Contains(p)) return z.Id; }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string id = Hit(e.Location);
            if (id != hoverId) { hoverId = id; Render(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverId != null) { hoverId = null; Render(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (hoverId == "vol") Native.TapKey(e.Delta > 0 ? (byte)0xAF : (byte)0xAE);   // volume up / down
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            string id = Hit(e.Location);
            if (id == null) return;
            if (e.Button == MouseButtons.Right)
            {
                if (id == "logo") ShowSystemMenu();   // the compact system menu
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (id == "logo") App.ToggleStartFrom(this);
            else if (id == "app") ShowAppMenu();
            else if (id == "clock") Native.WinCombo((byte)'N');
            else if (id == "search") App.ToggleSearch();
            else if (id == "tray") { if (App.Dock != null) App.Dock.PeekTaskbar(); }
            else Native.WinCombo((byte)'A');   // quick settings: network, sound, battery
        }

        void ShowMenu(ContextMenuStrip m, string zoneId)
        {
            RectangleF r = new RectangleF(0, 0, 0, barH);
            foreach (Zone z in zones) { if (z.Id == zoneId) r = z.R; }
            openId = zoneId;
            IntPtr prev = Native.GetForegroundWindow();
            m.Closed += delegate
            {
                openId = null;
                Render();
                if (Native.GetForegroundWindow() == Handle && Native.IsWindow(prev)) Native.SetForegroundWindow(prev);
            };
            Render();
            Native.SetForegroundWindow(Handle);
            m.Show(new Point(screen.Left + (int)r.X, screen.Top + barH + 1), ToolStripDropDownDirection.BelowRight);
        }

        void ShowSystemMenu()
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("A számítógép névjegye", "About This PC"), delegate { Start("ms-settings:about"); });
            Menus.Add(m.Items, L.T("Gépház…", "System Settings…"), delegate { Start("ms-settings:"); });
            Menus.Add(m.Items, L.T("Feladatkezelő", "Task Manager"), delegate { Start("taskmgr.exe"); });
            m.Items.Add(new ToolStripSeparator());
            if (App.Dock != null)
            {
                ToolStripMenuItem dock = Menus.Add(m.Items, L.T("Dokk", "Dock"), null);
                App.Dock.AddOptions(dock.DropDownItems);
                Menus.Style(dock);
                m.Items.Add(new ToolStripSeparator());
            }
            Menus.Add(m.Items, L.T("Alvó állapot", "Sleep"), delegate { Application.SetSuspendState(PowerState.Suspend, false, false); });
            Menus.Add(m.Items, L.T("Újraindítás…", "Restart…"), delegate { Power(L.T("Újraindítod a számítógépet?", "Restart the computer?"), "/r /t 0"); });
            Menus.Add(m.Items, L.T("Leállítás…", "Shut Down…"), delegate { Power(L.T("Leállítod a számítógépet?", "Shut down the computer?"), "/s /t 0"); });
            m.Items.Add(new ToolStripSeparator());
            Menus.Add(m.Items, L.T("Képernyő zárolása", "Lock Screen"), delegate { Native.LockWorkStation(); });
            Menus.Add(m.Items, L.T("Kijelentkezés…", "Log Out…"), delegate { Power(L.T("Kijelentkezel?", "Log out?"), "/l"); });
            m.Items.Add(new ToolStripSeparator());
            Menus.Add(m.Items, L.T("DeskDock bezárása", "Quit DeskDock"), delegate { App.Quit(); });
            ShowMenu(m, "logo");
        }

        void ShowAppMenu()
        {
            ContextMenuStrip m = Menus.Create();
            IntPtr target = Native.GetForegroundWindow();
            Menus.Add(m.Items, L.T("Ablak kis méretre", "Minimize Window"), delegate
            {
                if (Native.IsWindow(target)) Native.PostMessage(target, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_MINIMIZE, IntPtr.Zero);
            });
            Menus.Add(m.Items, L.T("Ablak bezárása", "Close Window"), delegate
            {
                if (Native.IsWindow(target)) Native.PostMessage(target, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_CLOSE, IntPtr.Zero);
            });
            ShowMenu(m, "app");
        }

        static void Start(string what)
        {
            try { Process.Start(what); }
            catch (Exception ex) { App.Log("start " + what + ": " + ex.Message); }
        }

        public static void Power(string question, string args)
        {
            if (MessageBox.Show(question, "DeskDock", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", args);
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch (Exception ex) { App.Log("power: " + ex.Message); }
        }
    }
}
