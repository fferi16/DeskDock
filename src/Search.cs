using System;
using System.Collections.Generic;
using System.Data;
using System.Data.OleDb;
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
    class SearchHit
    {
        public string Kind = "", Title = "", Subtitle = "", Target = "", Glyph = "";
        public Bitmap Icon;
        public AppEntry App;
    }

    /// One search for everything: apps, Settings pages, files (from the Windows index), sums, the web.
    static class SearchEngine
    {
        // Hungarian name, English name, address, extra words to match
        static readonly string[][] SettingsPages = new string[][] {
            new string[] { "Kijelző", "Display", "ms-settings:display", "képernyő monitor felbontás nagyítás fényerő screen resolution scale brightness" },
            new string[] { "Hang", "Sound", "ms-settings:sound", "hangerő hangszóró mikrofon fülhallgató volume speaker microphone audio" },
            new string[] { "Bluetooth és eszközök", "Bluetooth & devices", "ms-settings:bluetooth", "eszköz párosítás device pair" },
            new string[] { "Wi-Fi", "Wi-Fi", "ms-settings:network-wifi", "wifi vezeték nélküli hálózat wireless" },
            new string[] { "Hálózat és internet", "Network & internet", "ms-settings:network", "ethernet ip proxy" },
            new string[] { "VPN", "VPN", "ms-settings:network-vpn", "" },
            new string[] { "Mobil hotspot", "Mobile hotspot", "ms-settings:network-mobilehotspot", "megosztás" },
            new string[] { "Windows Update", "Windows Update", "ms-settings:windowsupdate", "frissítés frissítések update" },
            new string[] { "Telepített alkalmazások", "Installed apps", "ms-settings:appsfeatures", "programok eltávolítás uninstall remove" },
            new string[] { "Alapértelmezett alkalmazások", "Default apps", "ms-settings:defaultapps", "böngésző társítás browser" },
            new string[] { "Indítási alkalmazások", "Startup apps", "ms-settings:startupapps", "automatikus indítás autostart" },
            new string[] { "Energiagazdálkodás és akkumulátor", "Power & battery", "ms-settings:powersleep", "akku alvás energia sleep" },
            new string[] { "Tárhely", "Storage", "ms-settings:storagesense", "lemez hely meghajtó disk space" },
            new string[] { "Értesítések", "Notifications", "ms-settings:notifications", "ne zavarjanak" },
            new string[] { "Háttér", "Background", "ms-settings:personalization-background", "háttérkép tapéta wallpaper" },
            new string[] { "Színek", "Colors", "ms-settings:colors", "sötét mód világos dark light mode kiemelőszín" },
            new string[] { "Témák", "Themes", "ms-settings:themes", "" },
            new string[] { "Zárolási képernyő", "Lock screen", "ms-settings:lockscreen", "" },
            new string[] { "Tálca", "Taskbar", "ms-settings:taskbar", "" },
            new string[] { "Egér", "Mouse", "ms-settings:mousetouchpad", "mutató kurzor pointer" },
            new string[] { "Érintőpad", "Touchpad", "ms-settings:devices-touchpad", "tapipad" },
            new string[] { "Gépelés és billentyűzet", "Typing", "ms-settings:typing", "billentyű keyboard" },
            new string[] { "Nyomtatók és szkennerek", "Printers & scanners", "ms-settings:printers", "nyomtató printer" },
            new string[] { "Dátum és idő", "Date & time", "ms-settings:dateandtime", "óra időzóna clock" },
            new string[] { "Nyelv és régió", "Language & region", "ms-settings:regionlanguage", "magyar english" },
            new string[] { "Fiókok", "Accounts", "ms-settings:yourinfo", "felhasználó user profil" },
            new string[] { "Bejelentkezési lehetőségek", "Sign-in options", "ms-settings:signinoptions", "jelszó pin ujjlenyomat password hello" },
            new string[] { "Adatvédelem és biztonság", "Privacy & security", "ms-settings:privacy", "engedélyek permissions" },
            new string[] { "Windows biztonság", "Windows Security", "windowsdefender:", "vírus víruskereső defender tűzfal firewall" },
            new string[] { "Éjszakai fény", "Night light", "ms-settings:nightlight", "kék fény" },
            new string[] { "A számítógép névjegye", "About this PC", "ms-settings:about", "rendszer gép adatai system info" },
            new string[] { "Hibaelhárítás", "Troubleshoot", "ms-settings:troubleshoot", "hiba" },
            new string[] { "Kisegítő lehetőségek", "Accessibility", "ms-settings:easeofaccess", "szövegméret nagyító" },
            new string[] { "Játék mód", "Game Mode", "ms-settings:gaming-gamemode", "játék gaming" },
            new string[] { "Vágólap", "Clipboard", "ms-settings:clipboard", "előzmények" },
            new string[] { "Választható szolgáltatások", "Optional features", "ms-settings:optionalfeatures", "" },
            new string[] { "Fejlesztőknek", "For developers", "ms-settings:developers", "developer" },
        };

        static readonly CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

        /// 0 = starts with it, 1 = a word starts with it, 2 = contains it, -1 = no match.
        static int Match(string name, string q)
        {
            int at = CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, q, Loose);
            if (at < 0) return -1;
            if (at == 0) return 0;
            return char.IsLetterOrDigit(name[at - 1]) ? 2 : 1;
        }

        /// What can be answered at once, without waiting for the disk: sums, apps, Settings pages.
        public static List<SearchHit> Instant(string query, int maxApps, int maxSettings)
        {
            List<SearchHit> hits = new List<SearchHit>();
            string q = query.Trim();
            if (q == "") return hits;

            string sum = Calc(q);
            if (sum != null)
            {
                SearchHit h = new SearchHit();
                h.Kind = "calc"; h.Title = "= " + sum; h.Subtitle = L.T("Enter: másolás a vágólapra", "Enter: copy to the clipboard");
                h.Glyph = ""; h.Target = sum;
                hits.Add(h);
            }

            List<SearchHit>[] ranked = new List<SearchHit>[] { new List<SearchHit>(), new List<SearchHit>(), new List<SearchHit>() };
            foreach (AppEntry a in AppCatalog.Apps)
            {
                int m = Match(a.Name, q);
                if (m < 0) continue;
                SearchHit h = new SearchHit();
                h.Kind = "app"; h.Title = a.Name; h.App = a; h.Icon = a.Icon;
                ranked[m].Add(h);
            }
            int n = 0;
            foreach (List<SearchHit> group in ranked) { foreach (SearchHit h in group) { if (n++ < maxApps) hits.Add(h); } }

            ranked = new List<SearchHit>[] { new List<SearchHit>(), new List<SearchHit>(), new List<SearchHit>() };
            foreach (string[] s in SettingsPages)
            {
                string name = L.T(s[0], s[1]);
                int m = Match(name, q);
                if (m < 0) m = Match(s[0] + " " + s[1] + " " + s[3], q) >= 0 ? 2 : -1;
                if (m < 0) continue;
                SearchHit h = new SearchHit();
                h.Kind = "setting"; h.Title = name; h.Target = s[2]; h.Glyph = "";
                ranked[m].Add(h);
            }
            n = 0;
            foreach (List<SearchHit> group in ranked) { foreach (SearchHit h in group) { if (n++ < maxSettings) hits.Add(h); } }
            return hits;
        }

        /// The rows that are always offered last.
        public static void AddFallbacks(List<SearchHit> hits, string query)
        {
            SearchHit web = new SearchHit();
            web.Kind = "web"; web.Glyph = "";
            web.Title = L.T("Keresés a weben: ", "Search the web for: ") + query.Trim();
            web.Target = "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim());
            hits.Add(web);
            SearchHit win = new SearchHit();
            win.Kind = "windows"; win.Glyph = "";
            win.Title = L.T("Windows-keresés megnyitása", "Open Windows Search");
            hits.Add(win);
        }

        public static string KindName(SearchHit h)
        {
            if (h.Kind == "app") return L.T("Alkalmazás", "App");
            if (h.Kind == "setting") return L.T("Beállítás", "Setting");
            if (h.Kind == "file") return L.T("Fájl", "File");
            if (h.Kind == "folder") return L.T("Mappa", "Folder");
            return "";
        }

        static string Calc(string s)
        {
            if (s.Length < 3) return null;
            bool digit = false, op = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (char.IsDigit(ch)) digit = true;
                else if ("+-*/".IndexOf(ch) >= 0) { if (i > 0) op = true; }
                else if ("()., %".IndexOf(ch) < 0) return null;
            }
            if (!digit || !op) return null;
            try
            {
                object r = new DataTable().Compute(s.Replace(',', '.').Replace("%", "/100.0"), "");
                double d = Convert.ToDouble(r, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) return null;
                return d.ToString("#,0.##########", CultureInfo.CurrentCulture);
            }
            catch { return null; }
        }

        // ---- files: asked from the Windows Search index on a background thread; only the newest question counts

        static string latest;
        static int latestMax;
        static Action<string, List<SearchHit>> latestDone;
        static bool working;
        static readonly object gate = new object();

        public static void RequestFiles(string query, int max, Action<string, List<SearchHit>> done)
        {
            lock (gate)
            {
                latest = query; latestMax = max; latestDone = done;
                if (working) return;
                working = true;
            }
            Thread t = new Thread(FilesLoop);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        static void FilesLoop()
        {
            while (true)
            {
                Thread.Sleep(130);   // wait for a pause in the typing
                string q; int max; Action<string, List<SearchHit>> done;
                lock (gate)
                {
                    q = latest; max = latestMax; done = latestDone;
                    latest = null;
                    if (q == null) { working = false; return; }
                }
                List<SearchHit> hits = QueryFiles(q, max);
                lock (gate) { if (latest != null) continue; }   // typed on meanwhile: this answer is stale
                try { done(q, hits); } catch { }
            }
        }

        public static List<SearchHit> QueryFiles(string query, int max)
        {
            if (App.Demo) return DemoData.FileHits(query, max);
            List<SearchHit> hits = new List<SearchHit>();
            string[] words = query.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || query.Trim().Length < 2) return hits;
            try
            {
                string where = "";
                foreach (string w in words)
                {
                    string like = w.Replace("'", "''").Replace("%", "").Replace("[", "");
                    if (like == "") continue;
                    where += " AND System.FileName LIKE '%" + like + "%'";
                }
                if (where == "") return hits;
                // ItemUrl is the real location; ItemPathDisplay is the translated one ("Felhasználók", "Dokumentumok"), good for showing only.
                string sql = "SELECT TOP 60 System.ItemUrl, System.FileName, System.ItemType, System.ItemPathDisplay FROM SystemIndex WHERE scope='file:'" + where
                           + " AND System.FileExtension <> '.lnk' AND System.FileExtension <> '.url' ORDER BY System.DateModified DESC";
                List<SearchHit>[] ranked = new List<SearchHit>[] { new List<SearchHit>(), new List<SearchHit>(), new List<SearchHit>() };
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                using (OleDbConnection c = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';"))
                {
                    c.Open();
                    using (OleDbCommand cmd = new OleDbCommand(sql, c))
                    {
                        cmd.CommandTimeout = 4;
                        using (OleDbDataReader r = cmd.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                string url = r[0] as string, name = r[1] as string, type = r[2] as string, shown = r[3] as string;
                                if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(name) || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
                                string path = url.Substring(5).Replace('/', '\\');
                                if (path.StartsWith("\\\\")) continue;   // a network share: never wait on those
                                if (path.IndexOf("\\AppData\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                if (path.IndexOf("\\$Recycle.Bin\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                bool folder = type == "Directory";
                                if (folder ? !Directory.Exists(path) : !File.Exists(path)) continue;   // the index can be behind
                                SearchHit h = new SearchHit();
                                h.Kind = folder ? "folder" : "file";
                                h.Title = name; h.Target = path;
                                string dir = Path.GetDirectoryName(string.IsNullOrEmpty(shown) ? path : shown) ?? "";
                                if (dir.StartsWith(home, StringComparison.OrdinalIgnoreCase)) dir = "~" + dir.Substring(home.Length);
                                h.Subtitle = dir;
                                int m = Match(name, words[0]);
                                ranked[m < 0 ? 2 : m].Add(h);
                            }
                        }
                    }
                }
                foreach (List<SearchHit> group in ranked) { foreach (SearchHit h in group) { if (hits.Count < max) hits.Add(h); } }
                foreach (SearchHit h in hits) h.Icon = ShellUtil.GetIcon(h.Target, 48);
            }
            catch (Exception ex) { App.Log("file search: " + ex.Message); }
            return hits;
        }

        public static void Run(SearchHit h, bool reveal)
        {
            try
            {
                if (h.Kind == "app") AppCatalog.Launch(h.App.Path);
                else if (h.Kind == "setting" || h.Kind == "web") Process.Start(h.Target);
                else if (h.Kind == "file" || h.Kind == "folder")
                {
                    if (reveal) Process.Start("explorer.exe", "/select,\"" + h.Target + "\"");
                    else Process.Start(h.Target);
                }
                else if (h.Kind == "calc") Clipboard.SetText(h.Target);
                else if (h.Kind == "windows") Native.WinCombo((byte)'S');
            }
            catch (Exception ex) { App.Log("open " + h.Kind + " " + h.Target + ": " + ex.Message); }
        }

        /// One result row: icon, title, a dim note after it, the kind at the right.
        public static void PaintRow(Graphics g, SearchHit h, RectangleF r, bool selected, bool hovered,
            Font title, Font small, Font glyph, Color text, Color dim, Color hoverColor, Color accent, float scale)
        {
            if (selected) using (GraphicsPath p = Gfx.Rounded(r, 8 * scale)) using (SolidBrush b = new SolidBrush(accent)) g.FillPath(b, p);
            else if (hovered) using (GraphicsPath p = Gfx.Rounded(r, 8 * scale)) using (SolidBrush b = new SolidBrush(hoverColor)) g.FillPath(b, p);
            Color c = selected ? Color.White : text;
            Color d = selected ? Color.FromArgb(215, 255, 255, 255) : dim;
            float icon = Math.Min(28 * scale, r.Height - 8 * scale), x = r.X + 9 * scale;
            using (StringFormat sf = new StringFormat())
            using (SolidBrush cb = new SolidBrush(c))
            using (SolidBrush db = new SolidBrush(d))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                if (h.Icon != null) g.DrawImage(h.Icon, x, r.Y + (r.Height - icon) / 2, icon, icon);
                else
                {
                    sf.Alignment = StringAlignment.Center;
                    g.DrawString(h.Glyph, glyph, selected ? cb : db, new RectangleF(x - 4 * scale, r.Y + 1, icon + 8 * scale, r.Height), sf);
                    sf.Alignment = StringAlignment.Near;
                }
                float tx = x + icon + 10 * scale;
                string kind = KindName(h);
                float kw = kind == "" ? 0 : g.MeasureString(kind, small, 1000, StringFormat.GenericTypographic).Width + 14 * scale;
                float avail = r.Right - tx - kw - 6 * scale;
                // A row with a note shares the line (the title may take up to two thirds); otherwise the title has it all.
                float need = g.MeasureString(h.Title, title).Width + 6 * scale;
                float tw = h.Subtitle == "" ? avail : Math.Min(need, avail * 0.66f);
                g.DrawString(h.Title, title, cb, new RectangleF(tx, r.Y - 1, tw, r.Height), sf);
                if (h.Subtitle != "" && avail - tw > 40 * scale)
                    g.DrawString(h.Subtitle, small, db, new RectangleF(tx + tw + 4 * scale, r.Y, avail - tw - 4 * scale, r.Height), sf);
                if (kind != "")
                {
                    sf.Alignment = StringAlignment.Far;
                    g.DrawString(kind, small, db, new RectangleF(r.Right - kw - 4 * scale, r.Y, kw, r.Height), sf);
                }
            }
        }
    }

    /// The search bar in the middle of the screen: opens ready for typing.
    class SearchWindow : Form
    {
        public bool IsOpen;

        float dpiScale = 1f;
        Rectangle screen;
        int W, fieldH, rowH, pad;
        string query = "";
        List<SearchHit> hits = new List<SearchHit>(), fileHits = new List<SearchHit>();
        int selected, hover = -1, ticks, seenApps = -1;
        bool light = true, menuOpen, caretOn = true;
        Font big, font, small, glyphBig, glyphFont;
        WinTimer timer;
        Color bg, text, dim, hoverColor, sep;
        static readonly Color Accent = Color.FromArgb(255, 36, 118, 238);

        public SearchWindow()
        {
            Text = "DeskDock.Search";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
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

        void Metrics()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            screen = Screen.PrimaryScreen.Bounds;
            W = U(680); fieldH = U(58); rowH = U(40); pad = U(8);
            if (big == null)
            {
                big = DockWindow.MakeFont(21f * dpiScale, FontStyle.Regular);
                font = DockWindow.MakeFont(14f * dpiScale, FontStyle.Regular);
                small = DockWindow.MakeFont(12f * dpiScale, FontStyle.Regular);
                glyphBig = new Font("Segoe Fluent Icons", 20f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
                glyphFont = new Font("Segoe Fluent Icons", 15f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            object v = null;
            try { v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1); }
            catch { }
            light = !(v is int) || (int)v != 0;
            bg = light ? Color.FromArgb(247, 247, 249) : Color.FromArgb(40, 40, 44);
            text = light ? Color.FromArgb(28, 28, 32) : Color.FromArgb(242, 242, 246);
            dim = light ? Color.FromArgb(120, 120, 128) : Color.FromArgb(160, 160, 168);
            hoverColor = light ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255);
            sep = light ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(34, 255, 255, 255);
            BackColor = bg;
        }

        int WantedHeight()
        {
            return fieldH + (hits.Count > 0 ? pad + hits.Count * rowH + pad : 0);
        }

        void Place()
        {
            int h = WantedHeight();
            Rectangle b = new Rectangle(screen.Left + (screen.Width - W) / 2, screen.Top + (int)(screen.Height * 0.17), W, h);
            if (Bounds != b) Bounds = b;
        }

        public void Open()
        {
            Metrics();
            screen = Screen.FromPoint(Cursor.Position).Bounds;   // on the display the pointer is on
            query = ""; hits.Clear(); fileHits.Clear(); selected = 0; hover = -1;
            AppCatalog.Refresh();
            Place();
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

        public void CloseSearch()
        {
            if (!IsOpen) return;
            IsOpen = false;
            timer.Stop();
            Hide();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!menuOpen) CloseSearch();
        }

        void Tick()
        {
            ticks++;
            if (AppCatalog.Version != seenApps) { seenApps = AppCatalog.Version; if (query != "") Compose(true); }
            if (ticks % 5 == 0) { caretOn = !caretOn; Invalidate(new Rectangle(0, 0, W, fieldH)); }
        }

        void QueryChanged()
        {
            fileHits.Clear();
            Compose(false);
            if (query.Trim().Length >= 2)
            {
                SearchEngine.RequestFiles(query, 5, delegate(string q, List<SearchHit> list)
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
        }

        void Compose(bool keepSelection)
        {
            hits = SearchEngine.Instant(query, 5, 3);
            hits.AddRange(fileHits);
            if (query.Trim() != "") SearchEngine.AddFallbacks(hits, query);
            if (!keepSelection || selected >= hits.Count) selected = 0;
            hover = -1;
            Place();
            Invalidate();
        }

        // ------------------------------------------------------------ drawing

        RectangleF RowRect(int i)
        {
            return new RectangleF(pad, fieldH + pad + i * rowH, W - 2 * pad, rowH);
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
            using (StringFormat sf = new StringFormat())
            using (SolidBrush tb = new SolidBrush(text))
            using (SolidBrush db = new SolidBrush(dim))
            {
                sf.LineAlignment = StringAlignment.Center; sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.Alignment = StringAlignment.Center;
                g.DrawString("", glyphBig, db, new RectangleF(U(8), 2, U(44), fieldH), sf);
                sf.Alignment = StringAlignment.Near;
                RectangleF tr = new RectangleF(U(54), -1, W - U(70), fieldH);
                if (query == "") g.DrawString(L.T("Keresés: appok, fájlok, beállítások", "Search apps, files, settings"), big, db, new RectangleF(tr.X + U(5), tr.Y, tr.Width, tr.Height), sf);
                else g.DrawString(query, big, tb, tr, sf);
                if (caretOn)
                {
                    float cx = tr.X + 3 + (query == "" ? 0 : g.MeasureString(query, big, 4000, StringFormat.GenericTypographic).Width + U(4));
                    using (Pen cp = new Pen(text, Math.Max(1f, U(1.4)))) g.DrawLine(cp, cx, fieldH * 0.28f, cx, fieldH * 0.72f);
                }
            }
            if (hits.Count == 0) return;
            using (Pen p = new Pen(sep, 1f)) g.DrawLine(p, 0, fieldH - 0.5f, W, fieldH - 0.5f);
            for (int i = 0; i < hits.Count; i++)
                SearchEngine.PaintRow(g, hits[i], RowRect(i), i == selected, i == hover, font, small, glyphFont, text, dim, hoverColor, Accent, dpiScale);
        }

        /// Diagnostics: the search window drawn into a picture, nothing shown on screen.
        public Bitmap Preview(string q)
        {
            Metrics();
            AppCatalog.Refresh();
            DateTime until = DateTime.Now.AddSeconds(40);
            while (DateTime.Now < until)
            {
                Thread.Sleep(300);
                List<AppEntry> a = AppCatalog.Apps;
                if (a.Count > 0 && a.TrueForAll(delegate(AppEntry x) { return x.Icon != null; })) break;
            }
            query = q ?? "";
            fileHits = SearchEngine.QueryFiles(query, 5);
            hits = SearchEngine.Instant(query, 5, 3);
            hits.AddRange(fileHits);
            if (query.Trim() != "") SearchEngine.AddFallbacks(hits, query);
            selected = 0;
            int h = WantedHeight();
            Bitmap b = new Bitmap(W, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b)) OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, W, h)));
            return b;
        }

        // ------------------------------------------------------------ mouse and keys

        int Hit(Point p)
        {
            for (int i = 0; i < hits.Count; i++) { if (RowRect(i).Contains(p)) return i; }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = Hit(e.Location);
            if (i < 0) return;
            if (e.Button == MouseButtons.Left) RunHit(hits[i], false);
            else if (e.Button == MouseButtons.Right) ShowHitMenu(hits[i], e.Location);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0, shift = (keyData & Keys.Shift) != 0;
            if (k == Keys.Escape)
            {
                if (query != "") { query = ""; QueryChanged(); } else CloseSearch();
                return true;
            }
            if (k == Keys.Enter)
            {
                if (selected >= 0 && selected < hits.Count) RunHit(hits[selected], shift || ctrl);
                return true;
            }
            if (k == Keys.Back)
            {
                if (ctrl) query = "";
                else if (query.Length > 0) query = query.Substring(0, query.Length - 1);
                QueryChanged();
                return true;
            }
            if (k == Keys.Up || k == Keys.Down)
            {
                if (hits.Count > 0)
                {
                    selected = (selected + (k == Keys.Down ? 1 : hits.Count - 1)) % hits.Count;
                    Invalidate();
                }
                return true;
            }
            if (ctrl && k == Keys.V)
            {
                try
                {
                    string clip = Clipboard.GetText();
                    if (!string.IsNullOrEmpty(clip))
                    {
                        clip = clip.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (clip.Length > 200) clip = clip.Substring(0, 200);
                        query += clip;
                        QueryChanged();
                    }
                }
                catch { }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar)) return;
            query += e.KeyChar;
            QueryChanged();
            e.Handled = true;
        }

        void RunHit(SearchHit h, bool reveal)
        {
            CloseSearch();
            SearchEngine.Run(h, reveal);
        }

        void ShowHitMenu(SearchHit h, Point at)
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("Megnyitás", "Open"), delegate { RunHit(h, false); });
            if (h.Kind == "file" || h.Kind == "folder")
                Menus.Add(m.Items, L.T("Megjelenítés a mappában", "Show in Folder"), delegate { RunHit(h, true); });
            if (h.Kind == "app")
                Menus.Add(m.Items, L.T("Megtartás a Dokkban", "Keep in Dock"), delegate
                {
                    string target = AppCatalog.TargetOf(h.App.Path);
                    if (App.Dock != null) App.Dock.PinLaunch(target != "" && File.Exists(target) ? target : ShellUtil.AppsFolder + h.App.Path, h.App.Name);
                });
            menuOpen = true;
            m.Closed += delegate
            {
                menuOpen = false;
                if (IsOpen && Native.GetForegroundWindow() != Handle) CloseSearch();
            };
            m.Show(PointToScreen(at));
        }
    }
}
