using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    class AppEntry
    {
        public string Name, Path;       // Path: the item's name inside shell:AppsFolder
        public volatile Bitmap Icon;
    }

    /// Every installed app, as Windows itself lists them (shell:AppsFolder), loaded in the background.
    static class AppCatalog
    {
        public static volatile List<AppEntry> Apps = new List<AppEntry>();
        public static volatile int Version;   // grows whenever there is something new to draw
        public static int IconPx = 80;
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
                List<AppEntry> found = Enumerate();
                Dictionary<string, AppEntry> old = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (AppEntry a in Apps) old[a.Path] = a;
                foreach (AppEntry a in found)
                {
                    AppEntry o;
                    if (old.TryGetValue(a.Path, out o)) a.Icon = o.Icon;
                }
                Apps = found;
                Version++;
                string cacheDir = Path.Combine(App.Dir, "cache");
                try { Directory.CreateDirectory(cacheDir); } catch { }
                foreach (AppEntry a in found)
                {
                    if (a.Icon != null) continue;
                    // Asking Windows for an icon takes up to 0.1 s each; keep them on disk for a week.
                    string file = Path.Combine(cacheDir, Hash(a.Path) + "-" + IconPx + ".png");
                    Bitmap icon = null;
                    try
                    {
                        if (File.Exists(file) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalDays < 7) icon = LoadPng(file);
                    }
                    catch { icon = null; }
                    if (icon == null)
                    {
                        Bitmap src = ShellUtil.GetIcon(ShellUtil.AppsFolder + a.Path, 128) ?? Gfx.Placeholder(128);
                        icon = ShellUtil.Resize(src, IconPx);
                        src.Dispose();
                        try { icon.Save(file, ImageFormat.Png); } catch { }
                    }
                    a.Icon = icon;
                    Version++;
                }
            }
            catch (Exception ex) { App.Log("apps: " + ex.Message); }
            finally { lock (gate) loading = false; }
        }

        static string Hash(string s)
        {
            using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s.ToLowerInvariant()))).Replace("-", "");
        }

        static Bitmap LoadPng(string file)
        {
            using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(file)))
            using (Bitmap raw = new Bitmap(ms))
            {
                Bitmap b = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(b)) g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                return b;
            }
        }

        static object Call(object o, string method, params object[] args)
        {
            return o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args);
        }

        static object Get(object o, string property)
        {
            return o.GetType().InvokeMember(property, BindingFlags.GetProperty, null, o, null);
        }

        static List<AppEntry> Enumerate()
        {
            List<AppEntry> list = new List<AppEntry>();
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            try
            {
                object folder = Call(shell, "NameSpace", "shell:AppsFolder");
                object items = Call(folder, "Items");
                int count = Convert.ToInt32(Get(items, "Count"));
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < count; i++)
                {
                    object item = Call(items, "Item", i);
                    if (item == null) continue;
                    string name = Get(item, "Name") as string;
                    string path = Get(item, "Path") as string;
                    Marshal.ReleaseComObject(item);
                    if (!Keep(name, path) || !seen.Add(name + "|" + path)) continue;
                    AppEntry a = new AppEntry();
                    a.Name = name; a.Path = path;
                    list.Add(a);
                }
            }
            finally { Marshal.ReleaseComObject(shell); }
            if (App.Demo) list = DemoData.Filter(list);
            list.Sort(delegate(AppEntry a, AppEntry b) { return string.Compare(a.Name, b.Name, true, CultureInfo.CurrentCulture); });
            return list;
        }

        /// The folder also lists uninstallers, manuals and web links: leave those out.
        static bool Keep(string name, string path)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path)) return false;
            string p = path.ToLowerInvariant(), n = name.ToLowerInvariant();
            if (p.StartsWith("http:") || p.StartsWith("https:")) return false;
            string[] docs = new string[] { ".url", ".txt", ".htm", ".html", ".chm", ".pdf", ".rtf", ".ini", ".md", ".website", ".hlp", ".log", ".xml", ".doc", ".docx" };
            foreach (string e in docs) { if (p.EndsWith(e)) return false; }
            string[] words = new string[] { "uninstall", "eltávolít", "readme", "release notes", "license", "licenc", "changelog", "documentation" };
            foreach (string w in words) { if (n.Contains(w)) return false; }
            return true;
        }

        /// Starts an app the way a double-click in the Apps folder would.
        public static void Launch(string path)
        {
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object folder = Call(shell, "NameSpace", "shell:AppsFolder");
                object item = Call(folder, "ParseName", path);
                if (item == null) throw new Exception("not found");
                Call(item, "InvokeVerb");
            }
            catch (Exception ex)
            {
                App.Log("launch " + path + ": " + ex.Message);
                try { Process.Start("explorer.exe", "\"" + ShellUtil.AppsFolder + path + "\""); } catch { }
            }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
        }

        /// The program file behind a classic shortcut ("" for store apps).
        public static string TargetOf(string path)
        {
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object folder = Call(shell, "NameSpace", "shell:AppsFolder");
                object item = Call(folder, "ParseName", path);
                if (item == null) return "";
                string t = Call(item, "ExtendedProperty", "System.Link.TargetParsingPath") as string;
                return t ?? "";
            }
            catch { return ""; }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
        }
    }

    /// The app grid: every app over the blurred wallpaper, with type-to-search. Replaces the Start menu.
    class LauncherWindow : Form
    {
        public bool IsOpen;

        float dpiScale = 1f;
        Rectangle screen;
        Bitmap backdrop;
        string backdropKey = "";
        string query = "";
        List<AppEntry> shown = new List<AppEntry>();
        int selected = -1, hover = -1, seenVersion = -1;
        double scroll, scrollTarget, fade, lastMs, caretMs;
        int cols, cellW, cellH, iconPx, gridLeft, gridTop, gridBottom;
        Rectangle searchRect;
        WinTimer timer;
        Stopwatch watch = Stopwatch.StartNew();
        Font labelFont, searchFont, glyphFont, emptyFont;
        bool menuOpen, caretOn = true;

        public LauncherWindow()
        {
            Text = "DeskDock.Launcher";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.FromArgb(30, 32, 40);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            timer = new WinTimer();
            timer.Interval = 15;
            timer.Tick += delegate { Tick(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        int U(double v) { return (int)Math.Round(v * dpiScale); }

        void Metrics()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            screen = target.IsEmpty ? Screen.PrimaryScreen.Bounds : target;
            iconPx = U(68);
            AppCatalog.IconPx = iconPx;
            cellW = U(134); cellH = U(126);
            cols = Math.Max(3, (int)(screen.Width * 0.86) / cellW);
            gridLeft = (screen.Width - cols * cellW) / 2;
            int sw = U(320), sh = U(38);
            searchRect = new Rectangle((screen.Width - sw) / 2, U(66), sw, sh);
            gridTop = searchRect.Bottom + U(30);
            gridBottom = screen.Height - U(118);
            if (labelFont == null)
            {
                labelFont = DockWindow.MakeFont(U(13), FontStyle.Regular);
                searchFont = DockWindow.MakeFont(U(15), FontStyle.Regular);
                emptyFont = DockWindow.MakeFont(U(18), FontStyle.Regular);
                glyphFont = new Font("Segoe Fluent Icons", U(15), FontStyle.Regular, GraphicsUnit.Pixel);
            }
        }

        /// A soft, darkened copy of the wallpaper: shrink it a lot, then stretch it back.
        void BuildBackdrop()
        {
            string wp = Backdrop.WallpaperPath();
            string key = wp + "|" + screen.Width + "x" + screen.Height + "|" + (File.Exists(wp) ? File.GetLastWriteTimeUtc(wp).Ticks : 0);
            if (key == backdropKey && backdrop != null) return;
            Bitmap full = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(full))
            {
                g.Clear(Color.FromArgb(46, 52, 64));
                try
                {
                    if (File.Exists(wp))
                    {
                        using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(wp)))
                        using (Image img = Image.FromStream(ms))
                        {
                            int sw = Math.Max(24, screen.Width / 30), sh = Math.Max(14, screen.Height / 30);
                            using (Bitmap small = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb))
                            {
                                using (Graphics sg = Graphics.FromImage(small))
                                {
                                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                    // two pixels of overscan, or the edges fade towards black
                                    float sc = Math.Max((sw + 4) / (float)img.Width, (sh + 4) / (float)img.Height);
                                    float w = img.Width * sc, h = img.Height * sc;
                                    sg.DrawImage(img, (sw - w) / 2, (sh - h) / 2, w, h);
                                }
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                using (ImageAttributes ia = new ImageAttributes())
                                {
                                    ia.SetWrapMode(WrapMode.TileFlipXY);
                                    g.DrawImage(small, new Rectangle(0, 0, screen.Width, screen.Height), 0, 0, sw, sh, GraphicsUnit.Pixel, ia);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { App.Log("backdrop: " + ex.Message); }
                using (SolidBrush tint = new SolidBrush(Color.FromArgb(104, 10, 12, 20))) g.FillRectangle(tint, 0, 0, screen.Width, screen.Height);
            }
            if (backdrop != null) backdrop.Dispose();
            backdrop = full;
            backdropKey = key;
        }

        Rectangle target;   // the display to fill (empty: the primary one)

        public void Open()
        {
            target = Screen.FromPoint(Cursor.Position).Bounds;   // on the display the pointer is on
            Metrics();
            BuildBackdrop();
            query = ""; scroll = 0; scrollTarget = 0; selected = -1; hover = -1;
            AppCatalog.Refresh();
            Refilter();
            Bounds = screen;
            fade = 0;
            Opacity = 0.0;
            IsOpen = true;
            Show();
            Activate();
            if (Native.GetForegroundWindow() != Handle && !Native.SetForegroundWindow(Handle))
            {
                Native.TapKey(0x12);   // an Alt tap lifts the foreground lock
                Native.SetForegroundWindow(Handle);
            }
            App.RaiseBars();   // the dock and the menu bar stay on top of the grid
            lastMs = watch.Elapsed.TotalMilliseconds;
            timer.Start();
        }

        /// Diagnostics: the grid drawn into a picture, nothing shown on screen.
        public Bitmap Preview(string q)
        {
            Metrics();
            BuildBackdrop();
            AppCatalog.Refresh();
            DateTime until = DateTime.Now.AddSeconds(30);
            while (DateTime.Now < until)
            {
                Thread.Sleep(200);
                List<AppEntry> a = AppCatalog.Apps;
                if (a.Count > 0 && a.TrueForAll(delegate(AppEntry x) { return x.Icon != null; })) break;
            }
            query = q ?? "";
            Refilter();
            Bitmap b = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b)) OnPaint(new PaintEventArgs(g, new Rectangle(Point.Empty, screen.Size)));
            return b;
        }

        public void CloseLauncher()
        {
            if (!IsOpen) return;
            IsOpen = false;
            timer.Stop();
            Hide();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!menuOpen) CloseLauncher();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            App.RaiseBars();   // becoming active put this window in front of them again
        }

        void Refilter()
        {
            List<AppEntry> all = AppCatalog.Apps;
            seenVersion = AppCatalog.Version;
            if (query == "") shown = new List<AppEntry>(all);
            else
            {
                CompareInfo ci = CultureInfo.CurrentCulture.CompareInfo;
                CompareOptions opt = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
                List<AppEntry> starts = new List<AppEntry>(), word = new List<AppEntry>(), inside = new List<AppEntry>();
                foreach (AppEntry a in all)
                {
                    int at = ci.IndexOf(a.Name, query, opt);
                    if (at == 0) starts.Add(a);
                    else if (at > 0 && !char.IsLetterOrDigit(a.Name[at - 1])) word.Add(a);
                    else if (at > 0) inside.Add(a);
                }
                starts.AddRange(word);
                starts.AddRange(inside);
                shown = starts;
            }
            if (query != "") selected = shown.Count > 0 ? 0 : -1;
            else if (selected >= shown.Count) selected = shown.Count - 1;
            ClampScroll();
            Invalidate();
        }

        void ClampScroll()
        {
            int rows = (shown.Count + cols - 1) / Math.Max(1, cols);
            double max = Math.Max(0, rows * cellH - (gridBottom - gridTop));
            if (scrollTarget > max) scrollTarget = max;
            if (scrollTarget < 0) scrollTarget = 0;
        }

        void Tick()
        {
            double now = watch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(50, now - lastMs);
            lastMs = now;
            bool dirty = false;
            if (fade < 1)
            {
                fade = Math.Min(1, fade + dt / 130.0);
                Opacity = Math.Min(0.995, fade);
                if (fade >= 1) App.RaiseBars();
            }
            if (scroll != scrollTarget)
            {
                scroll += (scrollTarget - scroll) * (1 - Math.Exp(-dt / 60.0));
                if (Math.Abs(scrollTarget - scroll) < 0.5) scroll = scrollTarget;
                dirty = true;
            }
            if (AppCatalog.Version != seenVersion)
            {
                if (AppCatalog.Apps.Count != shown.Count || query != "") { int keep = selected; Refilter(); if (query == "") selected = keep; }
                seenVersion = AppCatalog.Version;
                dirty = true;
            }
            if (now - caretMs > 530)
            {
                caretMs = now;
                caretOn = !caretOn;
                Invalidate(Rectangle.Inflate(searchRect, 4, 4));
            }
            if (dirty) Invalidate();
        }

        // ------------------------------------------------------------ drawing

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (backdrop != null)
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(backdrop, 0, 0, backdrop.Width, backdrop.Height);
                g.CompositingMode = CompositingMode.SourceOver;
            }
            else g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            PaintSearch(g);

            g.TextRenderingHint = TextRenderingHint.AntiAlias;   // even word spacing at this size
            g.SetClip(new Rectangle(0, gridTop - U(4), screen.Width, gridBottom - gridTop + U(8)));
            using (StringFormat sf = new StringFormat())
            using (SolidBrush white = new SolidBrush(Color.FromArgb(250, 255, 255, 255)))
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(130, 0, 0, 0)))
            using (SolidBrush hi = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
            using (SolidBrush sel = new SolidBrush(Color.FromArgb(66, 255, 255, 255)))
            using (SolidBrush blank = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Near;
                sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
                int first = Math.Max(0, (int)(scroll / cellH)) * cols;
                for (int i = first; i < shown.Count; i++)
                {
                    float x = gridLeft + (i % cols) * cellW;
                    float y = gridTop + (i / cols) * cellH - (float)scroll;
                    if (y > gridBottom) break;
                    AppEntry a = shown[i];
                    if (i == selected || i == hover)
                    {
                        using (GraphicsPath p = Gfx.Rounded(new RectangleF(x + U(7), y + U(3), cellW - U(14), cellH - U(8)), U(14)))
                            g.FillPath(i == selected ? sel : hi, p);
                    }
                    int ix = (int)(x + (cellW - iconPx) / 2f), iy = (int)(y + U(12));
                    Bitmap ic = a.Icon;
                    if (ic != null) g.DrawImage(ic, ix, iy, iconPx, iconPx);
                    else using (GraphicsPath p = Gfx.Rounded(new RectangleF(ix + U(4), iy + U(4), iconPx - U(8), iconPx - U(8)), U(14))) g.FillPath(blank, p);
                    RectangleF lr = new RectangleF(x + U(8), iy + iconPx + U(7), cellW - U(16), U(20));
                    g.DrawString(a.Name, labelFont, shade, new RectangleF(lr.X + 1, lr.Y + 1, lr.Width, lr.Height), sf);
                    g.DrawString(a.Name, labelFont, white, lr, sf);
                }
            }
            g.ResetClip();

            if (shown.Count == 0)
            {
                string msg = AppCatalog.Apps.Count == 0 ? L.T("Alkalmazások betöltése…", "Loading apps…") : L.T("Nincs találat", "No results");
                using (StringFormat sf = new StringFormat())
                using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
                {
                    sf.Alignment = StringAlignment.Center;
                    g.DrawString(msg, emptyFont, b, new RectangleF(0, gridTop + U(60), screen.Width, U(40)), sf);
                }
            }
        }

        void PaintSearch(Graphics g)
        {
            RectangleF r = searchRect;
            using (GraphicsPath p = Gfx.Rounded(r, r.Height / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(56, 255, 255, 255)))
            using (Pen pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            using (StringFormat sf = new StringFormat())
            using (SolidBrush white = new SolidBrush(Color.FromArgb(245, 255, 255, 255)))
            using (SolidBrush dim = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
            {
                sf.LineAlignment = StringAlignment.Center; sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString("", glyphFont, dim, new RectangleF(r.X + U(12), r.Y + 1, U(24), r.Height), sf);
                RectangleF tr = new RectangleF(r.X + U(38), r.Y - 1, r.Width - U(52), r.Height);
                if (query == "") g.DrawString(L.T("Keresés", "Search"), searchFont, dim, tr, sf);
                else g.DrawString(query, searchFont, white, tr, sf);
                if (caretOn)
                {
                    float cx = tr.X + 2;
                    if (query != "") cx += g.MeasureString(query, searchFont, 4000, StringFormat.GenericTypographic).Width + U(3);
                    using (Pen cp = new Pen(Color.FromArgb(230, 255, 255, 255), Math.Max(1f, U(1.2))))
                        g.DrawLine(cp, cx, r.Y + r.Height * 0.26f, cx, r.Y + r.Height * 0.74f);
                }
            }
        }

        // ------------------------------------------------------------ mouse and keys

        int Hit(Point p)
        {
            if (p.Y < gridTop || p.Y > gridBottom || p.X < gridLeft) return -1;
            int col = (p.X - gridLeft) / cellW;
            if (col >= cols) return -1;
            int row = (int)((p.Y - gridTop + scroll) / cellH);
            int i = row * cols + col;
            return i >= 0 && i < shown.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = Hit(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                if (i >= 0) Launch(shown[i]);
                else if (!searchRect.Contains(e.Location)) CloseLauncher();
            }
            else if (e.Button == MouseButtons.Right && i >= 0) ShowItemMenu(shown[i], e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scrollTarget -= e.Delta / 120.0 * cellH;
            ClampScroll();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Escape)
            {
                if (query != "") { query = ""; selected = -1; Refilter(); } else CloseLauncher();
                return true;
            }
            if (k == Keys.Enter)
            {
                int i = selected >= 0 ? selected : -1;
                if (i >= 0 && i < shown.Count) Launch(shown[i]);
                return true;
            }
            if (k == Keys.Back)
            {
                if (query.Length > 0) { query = query.Substring(0, query.Length - 1); if (query == "") selected = -1; Refilter(); }
                return true;
            }
            if (k == Keys.Left) { MoveSelection(-1); return true; }
            if (k == Keys.Right) { MoveSelection(1); return true; }
            if (k == Keys.Up) { MoveSelection(-cols); return true; }
            if (k == Keys.Down) { MoveSelection(cols); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar)) return;
            query += e.KeyChar;
            scrollTarget = 0;
            Refilter();
            e.Handled = true;
        }

        void MoveSelection(int delta)
        {
            if (shown.Count == 0) return;
            int s = selected < 0 ? 0 : selected + delta;
            if (s < 0) s = 0;
            if (s >= shown.Count) s = shown.Count - 1;
            selected = s;
            double top = (s / cols) * cellH, view = gridBottom - gridTop;
            if (top < scrollTarget) scrollTarget = top;
            else if (top + cellH > scrollTarget + view) scrollTarget = top + cellH - view;
            ClampScroll();
            Invalidate();
        }

        void Launch(AppEntry a)
        {
            CloseLauncher();
            AppCatalog.Launch(a.Path);
        }

        void ShowItemMenu(AppEntry a, Point at)
        {
            ContextMenuStrip m = Menus.Create();
            Menus.Add(m.Items, L.T("Megnyitás", "Open"), delegate { Launch(a); });
            Menus.Add(m.Items, L.T("Megtartás a Dokkban", "Keep in Dock"), delegate
            {
                string target = AppCatalog.TargetOf(a.Path);
                if (App.Dock != null) App.Dock.PinLaunch(target != "" && File.Exists(target) ? target : ShellUtil.AppsFolder + a.Path, a.Name);
            });
            menuOpen = true;
            m.Closed += delegate
            {
                menuOpen = false;
                if (IsOpen && Native.GetForegroundWindow() != Handle) CloseLauncher();
            };
            m.Show(PointToScreen(at));
        }
    }

    /// A lone tap of the Windows key opens the app grid instead of the Start menu.
    /// Only the Windows key is looked at; every other key passes straight through.
    static class WinKey
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        static IntPtr hook = IntPtr.Zero;
        static HookProc proc;
        static Thread thread;
        static bool winDown, otherKey;
        static uint lastWinDown;
        public static volatile bool Enabled;
        public static volatile bool Suspended;   // a full-screen app is in front: leave the key alone
        static Action onTap, onSearch;
        static bool searchHeld;

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        /// The hook lives on its own thread so a busy window can never make typing lag.
        public static void Start(Action tap, Action search)
        {
            onTap = tap;
            onSearch = search;
            if (thread != null) return;
            thread = new Thread(delegate()
            {
                proc = Callback;
                hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
                Application.Run();
            });
            thread.IsBackground = true;
            thread.Start();
        }

        public static void Stop()
        {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }

        static IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && Enabled && !Suspended)
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                bool injected = (k.flags & 0x10) != 0;
                if (!injected)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == 0x100 || msg == 0x104;
                    bool isWin = k.vkCode == 0x5B || k.vkCode == 0x5C;
                    if (isWin && down)
                    {
                        // A held key repeats every few milliseconds; a long gap means the release was never seen
                        // (the lock screen swallows it), so this is a fresh press.
                        if (!winDown || k.time - lastWinDown > 2000) { winDown = true; otherKey = false; }
                        lastWinDown = k.time;
                    }
                    else if (isWin)
                    {
                        if (winDown && !otherKey)
                        {
                            // A key with no meaning, pressed while Win is still down, tells Windows this was a
                            // shortcut and not a tap, so the Start menu stays closed.
                            Native.TapKey(0xE8);
                            Action a = onTap;
                            if (a != null) a();
                        }
                        winDown = false;
                    }
                    else if (down && winDown)
                    {
                        otherKey = true;
                        // Win+S opens DeskDock's search (but not Win+Shift+S, the screen snip).
                        if (k.vkCode == 0x53 && onSearch != null && GetAsyncKeyState(0x10) >= 0 && GetAsyncKeyState(0x11) >= 0 && GetAsyncKeyState(0x12) >= 0)
                        {
                            if (!searchHeld)
                            {
                                searchHeld = true;
                                Native.TapKey(0xE8);   // so releasing Win does not open Start
                                onSearch();
                            }
                            return (IntPtr)1;   // Windows does not get to see this S
                        }
                    }
                    else if (!down && k.vkCode == 0x53) searchHeld = false;
                }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }
    }
}
