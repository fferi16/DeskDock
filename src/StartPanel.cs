using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    class RecentFile
    {
        public string Name, Path, Folder;
        public volatile Bitmap Icon;
    }

    /// What the Start panel shows besides the app list: the apps used most and the files opened last.
    static class StartData
    {
        public static volatile List<AppEntry> Frequent = new List<AppEntry>();
        public static volatile List<RecentFile> Recent = new List<RecentFile>();
        public static volatile int Version;
        static bool loading;
        static readonly object gate = new object();

        public static void Refresh()
        {
            lock (gate) { if (loading) return; loading = true; }
            Thread t = new Thread(Load);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        static void Load()
        {
            try
            {
                for (int i = 0; i < 150 && AppCatalog.Apps.Count == 0; i++) Thread.Sleep(200);
                if (App.Demo)
                {
                    Frequent = DemoData.Frequent(AppCatalog.Apps);
                    Recent = DemoData.Recent();
                    Version += 2;
                    return;
                }
                Frequent = ReadFrequent(AppCatalog.Apps, 10);
                Version++;
                Recent = ReadRecent(5);
                Version++;
            }
            catch (Exception ex) { App.Log("start data: " + ex.Message); }
            finally { lock (gate) loading = false; }
        }

        static string Rot13(string s)
        {
            char[] c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
            {
                char ch = c[i];
                if (ch >= 'a' && ch <= 'z') c[i] = (char)('a' + (ch - 'a' + 13) % 26);
                else if (ch >= 'A' && ch <= 'Z') c[i] = (char)('A' + (ch - 'A' + 13) % 26);
            }
            return new string(c);
        }

        /// Windows counts how often each program is started (the same numbers its own Start menu uses).
        static List<AppEntry> ReadFrequent(List<AppEntry> apps, int max)
        {
            Dictionary<string, AppEntry> byPath = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (AppEntry a in apps) byPath[a.Path] = a;
            Dictionary<AppEntry, long> score = new Dictionary<AppEntry, long>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"))
                {
                    if (k != null)
                    {
                        foreach (string vn in k.GetValueNames())
                        {
                            byte[] data = k.GetValue(vn) as byte[];
                            if (data == null || data.Length < 8) continue;
                            int count = BitConverter.ToInt32(data, 4);
                            if (count <= 0) continue;
                            AppEntry a;
                            if (!byPath.TryGetValue(Rot13(vn), out a)) continue;
                            long old;
                            score.TryGetValue(a, out old);
                            score[a] = old + count;
                        }
                    }
                }
            }
            catch (Exception ex) { App.Log("frequent: " + ex.Message); }
            List<AppEntry> list = new List<AppEntry>(score.Keys);
            list.Sort(delegate(AppEntry a, AppEntry b) { return score[b].CompareTo(score[a]); });
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }

        static List<RecentFile> ReadRecent(int max)
        {
            List<RecentFile> list = new List<RecentFile>();
            try
            {
                DirectoryInfo dir = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.Recent));
                if (!dir.Exists) return list;
                FileInfo[] links = dir.GetFiles("*.lnk");
                Array.Sort(links, delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < links.Length && i < 60 && list.Count < max; i++)
                {
                    string target = ShellUtil.ResolveLink(links[i].FullName);
                    if (string.IsNullOrEmpty(target) || target.StartsWith(@"\\")) continue;   // no waiting on network shares
                    if (!seen.Add(target) || !File.Exists(target)) continue;
                    RecentFile r = new RecentFile();
                    r.Path = target;
                    r.Name = Path.GetFileName(target);
                    r.Folder = Path.GetFileName(Path.GetDirectoryName(target) ?? "") ?? "";
                    r.Icon = ShellUtil.GetIcon(target, 64);
                    list.Add(r);
                }
            }
            catch (Exception ex) { App.Log("recent: " + ex.Message); }
            return list;
        }
    }

    /// The Start menu, Mac-style: a panel that drops from the top-left corner of the menu bar.
    class StartPanel : Form
    {
        class Zone
        {
            public string Id;
            public RectangleF R;
            public object Data;
        }

        public bool IsOpen;

        float dpiScale = 1f;
        Rectangle screen;
        int W, H, P;
        List<Zone> zones = new List<Zone>();
        string hoverId;
        string query = "";
        List<SearchHit> hits = new List<SearchHit>(), fileHits = new List<SearchHit>();
        int selected, ticks, seenVersion = -1;
        bool light = true, menuOpen, caretOn = true;
        Font font, small, bold, searchFont, glyphFont;
        WinTimer timer;
        Bitmap avatar;
        string userName;
        Color bg, text, dim, field, hover, sep;
        static readonly Color Accent = Color.FromArgb(255, 36, 118, 238);
        string[] placeNames, placeTargets;

        public StartPanel()
        {
            Text = "DeskDock.Start";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            userName = App.Demo ? "You" : Environment.UserName;
            placeNames = new string[] { L.T("Dokumentumok", "Documents"), L.T("Letöltések", "Downloads"), L.T("Képek", "Pictures"), L.T("Asztal", "Desktop") };
            placeTargets = new string[] { "shell:Personal", "shell:Downloads", "shell:My Pictures", "shell:Desktop" };
            if (!App.Demo) LoadAvatar();
            timer = new WinTimer();
            timer.Interval = 100;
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

        void LoadAvatar()
        {
            try
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\" + sid))
                {
                    if (k == null) return;
                    string file = (k.GetValue("Image96") ?? k.GetValue("Image192") ?? k.GetValue("Image48")) as string;
                    if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
                    using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(file)))
                    using (Image img = Image.FromStream(ms))
                    {
                        avatar = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
                        using (Graphics g = Graphics.FromImage(avatar))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(img, 0, 0, 96, 96);
                        }
                    }
                }
            }
            catch { avatar = null; }
        }

        void Metrics()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            screen = Screen.PrimaryScreen.Bounds;
            P = U(16);
            W = U(440);
            H = P + U(36) + U(14) + U(26) + 2 * U(90) + U(8) + U(26) + 5 * U(32) + U(10) + U(28) + U(14) + U(54);
            if (font == null)
            {
                font = DockWindow.MakeFont(13.5f * dpiScale, FontStyle.Regular);
                small = DockWindow.MakeFont(12f * dpiScale, FontStyle.Regular);
                bold = DockWindow.MakeFont(12f * dpiScale, FontStyle.Bold);
                searchFont = DockWindow.MakeFont(14f * dpiScale, FontStyle.Regular);
                glyphFont = new Font("Segoe Fluent Icons", 15f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch { }
            light = !(v is int) || (int)v != 0;
            bg = light ? Color.FromArgb(247, 247, 249) : Color.FromArgb(40, 40, 44);
            text = light ? Color.FromArgb(28, 28, 32) : Color.FromArgb(242, 242, 246);
            dim = light ? Color.FromArgb(116, 116, 124) : Color.FromArgb(162, 162, 170);
            field = light ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255);
            hover = light ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255);
            sep = light ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255);
            BackColor = bg;
        }

        /// The menu bar the panel hangs from (its display, its pressed-looking button).
        public MenuBarWindow OwnerBar;

        public void Open(MenuBarWindow from)
        {
            Metrics();
            query = ""; hits.Clear(); fileHits.Clear(); selected = 0; hoverId = null;
            AppCatalog.Refresh();
            StartData.Refresh();
            OwnerBar = from;
            Rectangle scr = from != null ? from.ScreenBounds : Screen.FromPoint(Cursor.Position).Bounds;
            int top = scr.Top + (from != null ? from.BarHeight : 0) + U(6);
            Bounds = new Rectangle(scr.Left + U(8), top, W, H);
            IsOpen = true;
            Show();
            Activate();
            if (Native.GetForegroundWindow() != Handle && !Native.SetForegroundWindow(Handle))
            {
                Native.TapKey(0x12);   // an Alt tap lifts the foreground lock
                Native.SetForegroundWindow(Handle);
            }
            if (OwnerBar != null) OwnerBar.SetOpen("logo", true);
            timer.Start();
            Invalidate();
        }

        public void ClosePanel()
        {
            if (!IsOpen) return;
            IsOpen = false;
            timer.Stop();
            Hide();
            if (OwnerBar != null && !OwnerBar.IsDisposed) OwnerBar.SetOpen("logo", false);
            OwnerBar = null;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!menuOpen) ClosePanel();
        }

        void Tick()
        {
            ticks++;
            int v = AppCatalog.Version * 1000 + StartData.Version;
            if (v != seenVersion)
            {
                seenVersion = v;
                if (query != "") Compose(true);
                Invalidate();
            }
            if (ticks % 5 == 0) { caretOn = !caretOn; Invalidate(new Rectangle(P, P, W - 2 * P, U(36))); }
        }

        /// The same search as the search window: apps and settings at once, files a moment later.
        void Refilter()
        {
            fileHits.Clear();
            Compose(false);
            if (query.Trim().Length < 2) return;
            SearchEngine.RequestFiles(query, 3, delegate(string q, List<SearchHit> list)
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (!IsOpen || q != query) return;
                        fileHits = list;
                        Compose(true);
                    }));
                }
                catch { }
            });
        }

        void Compose(bool keepSelection)
        {
            hits = SearchEngine.Instant(query, 5, 2);
            hits.AddRange(fileHits);
            if (hits.Count > 9) hits.RemoveRange(9, hits.Count - 9);   // what fits above the bottom row
            if (query.Trim() != "") SearchEngine.AddFallbacks(hits, query);
            if (!keepSelection || selected >= hits.Count) selected = 0;
            Invalidate();
        }

        // ------------------------------------------------------------ drawing

        RectangleF AddZone(string id, float x, float y, float w, float h, object data)
        {
            Zone z = new Zone();
            z.Id = id; z.R = new RectangleF(x, y, w, h); z.Data = data;
            zones.Add(z);
            return z.R;
        }

        float TextW(Graphics g, string s, Font f)
        {
            return string.IsNullOrEmpty(s) ? 0 : g.MeasureString(s, f, 4000, StringFormat.GenericTypographic).Width + U(3);
        }

        void FillRound(Graphics g, RectangleF r, float radius, Color c)
        {
            using (GraphicsPath p = Gfx.Rounded(r, radius))
            using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        void Draw(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment align)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = align; sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, r, sf);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            zones.Clear();

            // search field
            RectangleF sr = new RectangleF(P, P, W - 2 * P, U(36));
            FillRound(g, sr, U(9), field);
            Draw(g, "", glyphFont, dim, new RectangleF(sr.X + U(4), sr.Y + 1, U(34), sr.Height), StringAlignment.Center);
            RectangleF tr = new RectangleF(sr.X + U(38), sr.Y - 1, sr.Width - U(48), sr.Height);
            if (query == "") Draw(g, L.T("Keresés", "Search"), searchFont, dim, new RectangleF(tr.X + U(5), tr.Y, tr.Width, tr.Height), StringAlignment.Near);
            else Draw(g, query, searchFont, text, tr, StringAlignment.Near);
            if (caretOn)
            {
                float cx = tr.X + 3 + (query == "" ? 0 : TextW(g, query, searchFont));
                using (Pen cp = new Pen(text, Math.Max(1f, U(1.2)))) g.DrawLine(cp, cx, sr.Y + sr.Height * 0.27f, cx, sr.Y + sr.Height * 0.73f);
            }

            float y = sr.Bottom + U(14);
            if (query == "") PaintHome(g, y);
            else PaintResults(g, y);
            PaintFooter(g);
        }

        void PaintHome(Graphics g, float y)
        {
            Draw(g, L.T("Gyakran használt", "Most Used"), bold, dim, new RectangleF(P, y, W / 2, U(22)), StringAlignment.Near);
            string all = L.T("Minden alkalmazás", "All Apps") + "  ›";
            float aw = TextW(g, all, small) + U(18);
            RectangleF ar = AddZone("all", W - P - aw + U(6), y - U(1), aw, U(24), null);
            if (hoverId == "all") FillRound(g, ar, U(7), hover);
            Draw(g, all, small, light ? Accent : Color.FromArgb(120, 176, 255), ar, StringAlignment.Center);
            y += U(26);

            List<AppEntry> freq = StartData.Frequent;
            float cw = (W - 2f * P) / 5, ch = U(90);
            int icon = U(40);
            for (int i = 0; i < freq.Count && i < 10; i++)
            {
                RectangleF c = AddZone("app" + i, P + (i % 5) * cw, y + (i / 5) * ch, cw, ch, freq[i]);
                if (hoverId == "app" + i) FillRound(g, new RectangleF(c.X + U(2), c.Y + U(1), c.Width - U(4), c.Height - U(2)), U(9), hover);
                Bitmap ic = freq[i].Icon;
                if (ic != null) g.DrawImage(ic, c.X + (cw - icon) / 2, c.Y + U(7), icon, icon);
                using (StringFormat sf = new StringFormat())
                using (SolidBrush b = new SolidBrush(text))
                {
                    // up to two lines, so longer names stay readable
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Near;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    g.DrawString(freq[i].Name, small, b, new RectangleF(c.X + U(2), c.Y + U(7) + icon + U(3), cw - U(4), small.GetHeight(g) * 2 + 2), sf);
                }
            }
            if (freq.Count == 0)
                Draw(g, AppCatalog.Apps.Count == 0 ? L.T("Betöltés…", "Loading…") : L.T("Még nincs adat", "Nothing yet"), small, dim, new RectangleF(P, y, W - 2 * P, ch), StringAlignment.Center);
            y += 2 * ch + U(8);

            Draw(g, L.T("Legutóbbi fájlok", "Recent Files"), bold, dim, new RectangleF(P, y, W - 2 * P, U(22)), StringAlignment.Near);
            y += U(26);
            List<RecentFile> rec = StartData.Recent;
            float rh = U(32);
            for (int i = 0; i < rec.Count && i < 5; i++)
            {
                RectangleF r = AddZone("recent" + i, P - U(6), y + i * rh, W - 2 * P + U(12), rh, rec[i]);
                if (hoverId == "recent" + i) FillRound(g, r, U(7), hover);
                Bitmap ic = rec[i].Icon;
                int isz = U(20);
                if (ic != null) g.DrawImage(ic, P, r.Y + (rh - isz) / 2, isz, isz);
                float nameW = (W - 2 * P - U(30)) * 0.66f;
                Draw(g, rec[i].Name, font, text, new RectangleF(P + U(29), r.Y - 1, nameW, rh), StringAlignment.Near);
                Draw(g, rec[i].Folder, small, dim, new RectangleF(P + U(29) + nameW, r.Y, W - 2 * P - U(29) - nameW, rh), StringAlignment.Far);
            }
            if (rec.Count == 0)
                Draw(g, L.T("Nincs legutóbbi fájl", "No recent files"), small, dim, new RectangleF(P, y, W - 2 * P, rh), StringAlignment.Near);
            y += 5 * rh + U(10);

            float x = P;
            for (int i = 0; i < placeNames.Length; i++)
            {
                float w = TextW(g, placeNames[i], small) + U(22);
                RectangleF c = AddZone("place" + i, x, y, w, U(28), placeTargets[i]);
                FillRound(g, c, U(14), hoverId == "place" + i ? Color.FromArgb(light ? 34 : 46, light ? 0 : 255, light ? 0 : 255, light ? 0 : 255) : field);
                Draw(g, placeNames[i], small, text, new RectangleF(c.X, c.Y - 1, c.Width, c.Height), StringAlignment.Center);
                x += w + U(7);
            }
        }

        void PaintResults(Graphics g, float y)
        {
            float rh = U(38);
            for (int i = 0; i < hits.Count; i++)
            {
                RectangleF r = AddZone("result" + i, P - U(6), y + i * rh, W - 2 * P + U(12), rh, hits[i]);
                SearchEngine.PaintRow(g, hits[i], r, i == selected, hoverId == "result" + i, font, small, glyphFont, text, dim, hover, Accent, dpiScale);
            }
        }

        void PaintFooter(Graphics g)
        {
            float y0 = H - U(54);
            using (Pen p = new Pen(sep, 1f)) g.DrawLine(p, 0, y0 + 0.5f, W, y0 + 0.5f);
            float av = U(30), ay = y0 + (U(54) - av) / 2;
            float nameW = TextW(g, userName, font);
            RectangleF ur = AddZone("user", P - U(6), y0 + U(8), av + U(12) + nameW + U(14), U(38), null);
            if (hoverId == "user") FillRound(g, ur, U(9), hover);
            RectangleF ar = new RectangleF(P, ay, av, av);
            if (avatar != null)
            {
                using (GraphicsPath clip = new GraphicsPath())
                {
                    clip.AddEllipse(ar);
                    GraphicsState st = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    g.DrawImage(avatar, ar);
                    g.Restore(st);
                }
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Accent)) g.FillEllipse(b, ar);
                Draw(g, userName.Length > 0 ? userName.Substring(0, 1).ToUpper() : "?", bold, Color.White, new RectangleF(ar.X, ar.Y - 1, ar.Width, ar.Height), StringAlignment.Center);
            }
            Draw(g, userName, font, text, new RectangleF(P + av + U(9), y0, nameW + U(10), U(54)), StringAlignment.Near);

            string[] ids = new string[] { "power", "settings", "more" };
            string[] glyphs = new string[] { "", "", "" };
            float bs = U(34), bx = W - P - bs + U(4);
            for (int i = 0; i < ids.Length; i++)
            {
                RectangleF b = AddZone(ids[i], bx, y0 + (U(54) - bs) / 2, bs, bs, null);
                if (hoverId == ids[i]) FillRound(g, b, bs / 2, hover);
                Draw(g, glyphs[i], glyphFont, text, new RectangleF(b.X, b.Y + 1, b.Width, b.Height), StringAlignment.Center);
                bx -= bs + U(4);
            }
        }

        /// Diagnostics: the panel drawn into a picture, nothing shown on screen.
        public Bitmap Preview(string q)
        {
            Metrics();
            AppCatalog.Refresh();
            StartData.Refresh();
            DateTime until = DateTime.Now.AddSeconds(40);
            while (DateTime.Now < until)
            {
                Thread.Sleep(300);
                List<AppEntry> a = AppCatalog.Apps;
                if (a.Count > 0 && StartData.Version >= 2 && a.TrueForAll(delegate(AppEntry x) { return x.Icon != null; })) break;
            }
            query = q ?? "";
            if (query != "") { fileHits = SearchEngine.QueryFiles(query, 3); Compose(false); }
            Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b)) OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, W, H)));
            return b;
        }

        // ------------------------------------------------------------ mouse and keys

        Zone Hit(Point p)
        {
            foreach (Zone z in zones) { if (z.R.Contains(p)) return z; }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Zone z = Hit(e.Location);
            string id = z == null ? null : z.Id;
            if (id != hoverId) { hoverId = id; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverId != null) { hoverId = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Zone z = Hit(e.Location);
            if (z == null) return;
            SearchHit sh = z.Data as SearchHit;
            if (sh != null)
            {
                if (e.Button == MouseButtons.Left) { ClosePanel(); SearchEngine.Run(sh, false); }
                else if (e.Button == MouseButtons.Right && sh.App != null) ShowAppMenu(sh.App, e.Location);
                return;
            }
            AppEntry app = z.Data as AppEntry;
            if (e.Button == MouseButtons.Right)
            {
                if (app != null) ShowAppMenu(app, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (app != null) { LaunchApp(app); return; }
            RecentFile rf = z.Data as RecentFile;
            if (rf != null) { ClosePanel(); Run(rf.Path, null); return; }
            if (z.Id.StartsWith("place")) { ClosePanel(); Run("explorer.exe", z.Data as string); }
            else if (z.Id == "all") { ClosePanel(); App.ToggleLauncher(); }
            else if (z.Id == "user") { ClosePanel(); Run("ms-settings:yourinfo", null); }
            else if (z.Id == "settings") { ClosePanel(); Run("ms-settings:", null); }
            else if (z.Id == "power") ShowPowerMenu(z.R);
            else if (z.Id == "more") ShowMoreMenu(z.R);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Escape)
            {
                if (query != "") { query = ""; Refilter(); } else ClosePanel();
                return true;
            }
            if (k == Keys.Enter)
            {
                if (query != "" && selected >= 0 && selected < hits.Count)
                {
                    SearchHit h = hits[selected];
                    ClosePanel();
                    SearchEngine.Run(h, (keyData & (Keys.Shift | Keys.Control)) != 0);
                }
                return true;
            }
            if (k == Keys.Back)
            {
                if (query.Length > 0) { query = query.Substring(0, query.Length - 1); Refilter(); }
                return true;
            }
            if (k == Keys.Up || k == Keys.Down)
            {
                if (query != "" && hits.Count > 0)
                {
                    selected = (selected + (k == Keys.Down ? 1 : hits.Count - 1)) % hits.Count;
                    Invalidate();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar)) return;
            query += e.KeyChar;
            Refilter();
            e.Handled = true;
        }

        // ------------------------------------------------------------ actions

        static void Run(string file, string args)
        {
            try
            {
                if (args == null) Process.Start(file); else Process.Start(file, args);
            }
            catch (Exception ex) { App.Log("start " + file + ": " + ex.Message); }
        }

        void LaunchApp(AppEntry a)
        {
            ClosePanel();
            AppCatalog.Launch(a.Path);
        }

        void ShowMenu(ContextMenuStrip m, Point at, ToolStripDropDownDirection dir)
        {
            menuOpen = true;
            m.Closed += delegate
            {
                menuOpen = false;
                if (IsOpen && Native.GetForegroundWindow() != Handle) ClosePanel();
            };
            m.Show(PointToScreen(at), dir);
        }

        void ShowAppMenu(AppEntry a, Point at)
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("Megnyitás", "Open"), delegate { LaunchApp(a); });
            Menus.Add(m.Items, L.T("Megtartás a Dokkban", "Keep in Dock"), delegate
            {
                string target = AppCatalog.TargetOf(a.Path);
                if (App.Dock != null) App.Dock.PinLaunch(target != "" && File.Exists(target) ? target : ShellUtil.AppsFolder + a.Path, a.Name);
            });
            ShowMenu(m, at, ToolStripDropDownDirection.BelowRight);
        }

        void ShowPowerMenu(RectangleF r)
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("Képernyő zárolása", "Lock Screen"), delegate { ClosePanel(); Native.LockWorkStation(); });
            Menus.Add(m.Items, L.T("Alvó állapot", "Sleep"), delegate { ClosePanel(); Application.SetSuspendState(PowerState.Suspend, false, false); });
            m.Items.Add(new ToolStripSeparator());
            Menus.Add(m.Items, L.T("Újraindítás…", "Restart…"), delegate { ClosePanel(); MenuBarWindow.Power(L.T("Újraindítod a számítógépet?", "Restart the computer?"), "/r /t 0"); });
            Menus.Add(m.Items, L.T("Leállítás…", "Shut Down…"), delegate { ClosePanel(); MenuBarWindow.Power(L.T("Leállítod a számítógépet?", "Shut down the computer?"), "/s /t 0"); });
            Menus.Add(m.Items, L.T("Kijelentkezés…", "Log Out…"), delegate { ClosePanel(); MenuBarWindow.Power(L.T("Kijelentkezel?", "Log out?"), "/l"); });
            ShowMenu(m, new Point((int)r.Right, (int)r.Top - U(4)), ToolStripDropDownDirection.AboveLeft);
        }

        void ShowMoreMenu(RectangleF r)
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("A számítógép névjegye", "About This PC"), delegate { ClosePanel(); Run("ms-settings:about", null); });
            Menus.Add(m.Items, L.T("Feladatkezelő", "Task Manager"), delegate { ClosePanel(); Run("taskmgr.exe", null); });
            Menus.Add(m.Items, L.T("Windows-keresés", "Windows Search"), delegate { ClosePanel(); Native.WinCombo((byte)'S'); });
            Menus.Add(m.Items, L.T("Eredeti Start menü", "Original Start Menu"), delegate { ClosePanel(); Native.WinCombo(0); });
            m.Items.Add(new ToolStripSeparator());
            if (App.Dock != null)
            {
                ToolStripMenuItem dock = Menus.Add(m.Items, L.T("Dokk", "Dock"), null);
                App.Dock.AddOptions(dock.DropDownItems);
                Menus.Style(dock);
            }
            Menus.Add(m.Items, L.T("DeskDock bezárása", "Quit DeskDock"), delegate { ClosePanel(); App.Quit(); });
            ShowMenu(m, new Point((int)r.Right, (int)r.Top - U(4)), ToolStripDropDownDirection.AboveLeft);
        }
    }
}
