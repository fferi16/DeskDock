using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeskDock
{
    enum ItemKind { Finder, Apps, Search, App, Separator, Trash }

    class DockItem
    {
        public ItemKind Kind = ItemKind.App;
        public string Key = "", Launch = "", Name = "", ExePath = "";
        public bool Pinned;
        public Bitmap IconSrc, IconBig, IconRest;
        public List<IntPtr> Windows = new List<IntPtr>();
        public double Appear = 1, AppearTarget = 1;
        public double Scale = 1, X, W, RestCenter;
        public double BounceStart = -1;
        public int BounceCycle;
        public bool Running { get { return Windows.Count > 0; } }
        public bool IsIcon { get { return Kind != ItemKind.Separator; } }
        public bool IsApp { get { return Kind == ItemKind.App || Kind == ItemKind.Finder; } }
    }

    /// The dock: a glass plate of app icons at the bottom of the primary screen.
    class DockWindow : LayeredForm
    {
        public const string Title = "DeskDock.Dock";
        const double BouncePeriod = 560;

        public Config Cfg;
        public List<DockItem> Items = new List<DockItem>();
        public bool MenuOpen;
        public readonly string Device;   // the display this dock is on (\\.\DISPLAYn)
        public readonly bool IsMain;     // the primary display's dock also looks after the taskbar, the wallpaper and shutdown
        public bool IsFullscreen { get { return fullscreen; } }

        bool showcase;
        /// While the magnification slider is dragged: magnify as if the pointer rested on the middle of the dock.
        public bool Showcase
        {
            get { return showcase; }
            set { if (showcase == value) return; showcase = value; Kick(); }
        }

        float dpiScale = 1f;
        Rectangle screen;
        int baseBottom;
        int icon, bigIcon, gap, padX, padTop, padBottom, margin, sepW, plateH, winW, winH, winX, reserve;
        int statRenders, statTicks;
        TextureBrush glass;
        int glassVersion = -1;
        double backdropDue = -1, backdropDue2 = -1;
        double maxScale, range;
        bool light = true;

        double amount, mouseX;
        bool hovering;
        DockItem hoverItem, pressItem, dragItem;
        MouseButtons pressButton;
        Point pressPoint;
        double slide, slideTarget;
        bool fullscreen, appBar;
        RectangleF plateRect;
        WinTimer animTimer, pollTimer, soonTimer;
        Stopwatch watch = Stopwatch.StartNew();
        double lastMs, peekStart;
        int peekMisses, pollCount;
        Font labelFont;
        bool trashFull;
        Native.WinEventProc hookProc;
        IntPtr hook = IntPtr.Zero;
        string activeName = "";
        ImageAttributes dimAttr;
        static readonly List<IntPtr> NoWindows = new List<IntPtr>();

        public DockWindow(Config cfg) : this(cfg, Screen.PrimaryScreen, true) { }

        /// One dock per display; they share the pinned apps (Config.Pins).
        public DockWindow(Config cfg, Screen display, bool main)
        {
            Cfg = cfg;
            Device = display.DeviceName;
            IsMain = main;
            Text = main ? Title : Title + " " + display.DeviceName.TrimStart('\\', '.');
            AllowDrop = true;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            ColorMatrix cm = new ColorMatrix();
            cm.Matrix00 = 0.66f; cm.Matrix11 = 0.66f; cm.Matrix22 = 0.66f;
            dimAttr = new ImageAttributes();
            dimAttr.SetColorMatrix(cm);
            ReadTheme();
            Metrics();
            BuildItems();
            animTimer = new WinTimer(); animTimer.Interval = 15; animTimer.Tick += AnimTick;
            pollTimer = new WinTimer(); pollTimer.Interval = 400; pollTimer.Tick += delegate { Poll(); };
            soonTimer = new WinTimer(); soonTimer.Interval = 70; soonTimer.Tick += delegate { soonTimer.Stop(); Sync(); };
        }

        int U(double v) { return (int)Math.Round(v * dpiScale); }

        public static Font MakeFont(float px, FontStyle style)
        {
            Font f = new Font("Segoe UI Variable Text", px, style, GraphicsUnit.Pixel);
            if (f.Name.StartsWith("Segoe UI", StringComparison.OrdinalIgnoreCase)) return f;
            f.Dispose();
            return new Font("Segoe UI", px, style, GraphicsUnit.Pixel);
        }

        void ReadTheme()
        {
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1);
                light = !(v is int) || (int)v != 0;
            }
            catch { light = true; }
        }

        // ------------------------------------------------------------ sizes

        void Metrics()
        {
            Screen mine = Screen.PrimaryScreen;
            foreach (Screen s in Screen.AllScreens) { if (s.DeviceName == Device) mine = s; }
            screen = mine.Bounds;
            baseBottom = screen.Bottom;
            if (!Cfg.HideTaskbar)
            {
                RECT tr;
                IntPtr tray = Taskbar.Tray();
                if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out tr) && tr.Top > screen.Top + screen.Height / 2) baseBottom = tr.Top;
            }
            icon = U(Cfg.IconSize);
            maxScale = Cfg.Magnify ? Cfg.MaxScale : 1.0;
            bigIcon = (int)Math.Ceiling(icon * maxScale);
            gap = U(Cfg.IconSize * 0.11);
            padX = U(6); padTop = U(5); padBottom = U(8); margin = U(5); sepW = U(9);
            plateH = padTop + icon + padBottom;
            range = (icon + gap) * 2.5;
            int headroom = Math.Max((int)(icon * (maxScale - 1)), (int)(icon * 0.5)) + U(46);
            winH = margin + plateH + headroom;
            UpdateWindowSize();
            reserve = margin + plateH + U(3);
            if (labelFont != null) labelFont.Dispose();
            labelFont = MakeFont(U(13), FontStyle.Regular);
            foreach (DockItem it in Items) PrepareIcons(it);
        }

        /// The window is only as wide as the dock can get: less to redraw on every animation frame.
        void UpdateWindowSize()
        {
            double rest = 0;
            foreach (DockItem it in Items) { if (it.AppearTarget > 0 || it.Appear > 0) rest += (it.IsIcon ? icon : sepW) + gap; }
            double growth = (maxScale - 1) * icon * range / (icon + gap);
            int need = (int)(rest + growth + 2 * padX) + U(300);
            need = ((need + 127) / 128) * 128;
            if (need > screen.Width) need = screen.Width;
            int x = screen.Left + (screen.Width - need) / 2;
            if (winW != 0) mouseX += winX - x;
            winW = need;
            winX = x;
        }

        void PrepareIcons(DockItem it)
        {
            if (!it.IsIcon) return;
            if (it.IconSrc == null) it.IconSrc = Gfx.Placeholder(128);
            if (it.IconBig != null) it.IconBig.Dispose();
            if (it.IconRest != null) it.IconRest.Dispose();
            it.IconBig = ShellUtil.Resize(it.IconSrc, bigIcon);
            it.IconRest = ShellUtil.Resize(it.IconSrc, icon);
        }

        // ------------------------------------------------------------ items

        void BuildItems()
        {
            Items.Clear();

            DockItem finder = new DockItem();
            finder.Kind = ItemKind.Finder; finder.Pinned = true;
            finder.ExePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            finder.Key = finder.ExePath.ToLowerInvariant();
            finder.Launch = finder.ExePath;
            finder.Name = L.T("Fájlkezelő", "File Explorer");
            finder.IconSrc = ShellUtil.GetIcon(finder.ExePath, 256);
            Items.Add(finder);

            DockItem apps = new DockItem();
            apps.Kind = ItemKind.Apps; apps.Pinned = true; apps.Key = "#apps";
            apps.Name = L.T("Alkalmazások", "Apps");
            apps.IconSrc = Gfx.AppsTile(256);
            Items.Add(apps);

            DockItem search = new DockItem();
            search.Kind = ItemKind.Search; search.Pinned = true; search.Key = "#search";
            search.Name = L.T("Keresés", "Search");
            search.IconSrc = Gfx.SearchTile(256);
            Items.Add(search);

            if (!Cfg.PinsImported)
            {
                ImportTaskbarPins();
                Cfg.PinsImported = true;
                Cfg.Save();
            }
            foreach (string launch in Cfg.Pins)
            {
                DockItem it = ItemFromLaunch(launch);
                if (it == null || FindByKey(it.Key) != null) continue;
                it.Pinned = true;
                Items.Add(it);
            }

            DockItem sep = new DockItem();
            sep.Kind = ItemKind.Separator; sep.Key = "#sep";
            Items.Add(sep);

            DockItem trash = new DockItem();
            trash.Kind = ItemKind.Trash; trash.Pinned = true; trash.Key = "#trash";
            trash.Name = L.T("Lomtár", "Recycle Bin");
            trashFull = ShellUtil.RecycleBinHasItems();
            trash.IconSrc = ShellUtil.GetIcon("shell:RecycleBinFolder", 256);
            Items.Add(trash);

            foreach (DockItem it in Items) PrepareIcons(it);
        }

        /// First run only: start from what is pinned to the Windows taskbar.
        void ImportTaskbarPins()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                if (!Directory.Exists(dir)) return;
                foreach (string lnk in Directory.GetFiles(dir, "*.lnk"))
                {
                    string target = ShellUtil.ResolveLink(lnk);
                    if (string.IsNullOrEmpty(target) || !File.Exists(target)) continue;   // e.g. the File Explorer pin
                    if (!Cfg.Pins.Contains(lnk)) Cfg.Pins.Add(lnk);
                }
            }
            catch (Exception ex) { App.Log("import pins: " + ex.Message); }
        }

        DockItem FindByKey(string key)
        {
            foreach (DockItem it in Items) { if (it.Key == key) return it; }
            return null;
        }

        DockItem ItemFromLaunch(string launch)
        {
            DockItem it = new DockItem();
            it.Launch = launch;
            if (launch.StartsWith(ShellUtil.AppsFolder, StringComparison.OrdinalIgnoreCase))
            {
                string aumid = launch.Substring(ShellUtil.AppsFolder.Length);
                it.Key = "aumid:" + aumid.ToLowerInvariant();
                it.IconSrc = ShellUtil.GetIcon(launch, 256);
                if (it.IconSrc == null) return null;   // the app is gone
                it.Name = ShellUtil.GetDisplayName(launch) ?? aumid;
                if (App.Demo) it.Name = DemoData.EnglishName(aumid) ?? it.Name;
                return it;
            }
            if (!File.Exists(launch)) return null;
            string target = launch;
            if (launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                it.Name = Path.GetFileNameWithoutExtension(launch);
                target = ShellUtil.ResolveLink(launch);
                if (string.IsNullOrEmpty(target) || !File.Exists(target))
                {
                    it.Key = "lnk:" + launch.ToLowerInvariant();
                    it.IconSrc = ShellUtil.GetIcon(launch, 256);
                    return it;
                }
            }
            it.ExePath = target;
            it.Key = target.ToLowerInvariant();
            if (it.Name == "") it.Name = ShellUtil.ExeName(target);
            it.IconSrc = ShellUtil.GetIcon(target, 256) ?? ShellUtil.GetIcon(launch, 256);
            return it;
        }

        DockItem ItemFromWindow(WinInfo w)
        {
            DockItem it = new DockItem();
            it.Key = w.Key;
            it.ExePath = w.Exe ?? "";
            if (w.Aumid != null)
            {
                it.Launch = ShellUtil.AppsFolder + w.Aumid;
                it.IconSrc = ShellUtil.GetIcon(it.Launch, 256);
                it.Name = ShellUtil.GetDisplayName(it.Launch) ?? "";
            }
            if (it.IconSrc == null && w.Exe != null)
            {
                it.IconSrc = ShellUtil.GetIcon(w.Exe, 256);
                if (w.Aumid == null) it.Launch = w.Exe;
            }
            if (it.Name == "" && w.Exe != null) it.Name = ShellUtil.ExeName(w.Exe);
            if (it.Name == "") it.Name = Native.WindowText(w.H);
            return it;
        }

        /// Adds an app to the dock for good (from the app grid).
        public void PinLaunch(string launch, string name)
        {
            DockItem it = ItemFromLaunch(launch);
            if (it == null) return;
            DockItem existing = FindByKey(it.Key);
            if (existing != null) existing.Pinned = true;
            else
            {
                if (name != null && name != "") it.Name = name;
                it.Pinned = true;
                it.Appear = 0; it.AppearTarget = 1;
                PrepareIcons(it);
                int at = Items.FindIndex(delegate(DockItem d) { return d.Kind == ItemKind.Separator; });
                Items.Insert(at < 0 ? Items.Count : at, it);
            }
            SavePins();
            Kick();
            Render();
        }

        void SavePins()
        {
            Cfg.Pins.Clear();
            foreach (DockItem it in Items) { if (it.Kind == ItemKind.App && it.Pinned && it.Launch != "") Cfg.Pins.Add(it.Launch); }
            Cfg.Save();
            App.PinsChanged(this);
        }

        /// Another display's dock changed the pinned apps: start again from the saved list.
        public void ReloadItems()
        {
            ClosePicker();
            hoverItem = null; pressItem = null; dragItem = null;
            List<DockItem> old = new List<DockItem>(Items);
            BuildItems();
            Sync();
            foreach (DockItem it in Items) it.Appear = it.AppearTarget;   // no fade-in: nothing new really arrived
            Items.RemoveAll(delegate(DockItem d) { return d.Appear == 0; });
            foreach (DockItem it in old)
            {
                if (it.IconBig != null) it.IconBig.Dispose();
                if (it.IconRest != null) it.IconRest.Dispose();
                if (it.IconSrc != null) it.IconSrc.Dispose();
            }
            Kick();
            Render();
        }

        // ------------------------------------------------------------ lifetime

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            RegisterAppBar();
            Sync();
            if (IsMain)
            {
                HookTaskbar();
                BuildBackdrop();
                // The desktop icons take a moment to move out from under the new menu bar: look again when they have.
                backdropDue = watch.Elapsed.TotalMilliseconds + 1500;
                backdropDue2 = watch.Elapsed.TotalMilliseconds + 5000;
            }
            Render();
            pollTimer.Start();
            hookProc = OnWinEvent;
            hook = Native.SetWinEventHook(3, 3, IntPtr.Zero, hookProc, 0, 0, 2);   // EVENT_SYSTEM_FOREGROUND
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        }

        Native.WinEventProc showProc;
        IntPtr showHook = IntPtr.Zero;
        uint hookedPid;

        /// Explorer shows its taskbars again now and then (a new window, a notification, the pointer at the
        /// screen edge). Hide them the moment that happens, instead of at the next poll.
        public void HookTaskbar()
        {
            IntPtr tray = Taskbar.Tray();
            if (tray == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(tray, out pid);
            if (pid == hookedPid && showHook != IntPtr.Zero) return;
            if (showHook != IntPtr.Zero) Native.UnhookWinEvent(showHook);
            showProc = OnShellShow;
            showHook = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, showProc, pid, 0, 0);   // EVENT_OBJECT_SHOW, Explorer only
            hookedPid = pid;
        }

        void OnShellShow(IntPtr h, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || hwnd == IntPtr.Zero) return;   // whole windows only
            string cls = Native.ClassName(hwnd);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") Taskbar.KeepHidden();
        }

        /// Refreshes the softened desktop picture the glass of the dock and the menu bar is made of.
        public void BuildBackdrop()
        {
            Backdrop.Build(screen, reserve + U(26), App.Bar != null ? App.Bar.BarHeight : U(26));
            App.RenderBars();
            foreach (DockWindow d in App.Docks) { if (d != this && d.IsHandleCreated) d.Render(); }
        }

        public void RegisterAppBar()
        {
            if (!Cfg.HideTaskbar) return;
            if (appBar) AppBars.Unregister(Handle);
            AppBars.Register(Handle);
            appBar = true;
            AppBars.Reserve(Handle, Native.ABE_BOTTOM, new RECT(screen.Left, screen.Bottom - reserve, screen.Right, screen.Bottom), reserve);
        }

        public void Shutdown()
        {
            pollTimer.Stop(); animTimer.Stop(); soonTimer.Stop();
            ClosePicker();
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            if (hook != IntPtr.Zero) { Native.UnhookWinEvent(hook); hook = IntPtr.Zero; }
            if (showHook != IntPtr.Zero) { Native.UnhookWinEvent(showHook); showHook = IntPtr.Zero; }
            if (appBar && IsHandleCreated) { AppBars.Unregister(Handle); appBar = false; }
        }

        void OnPreferenceChanged(object s, UserPreferenceChangedEventArgs e)
        {
            bool was = light;
            ReadTheme();
            if (was != light) { Render(); if (IsMain) foreach (MenuBarWindow b in App.Bars) b.ThemeChanged(); }
        }

        void OnWinEvent(IntPtr h, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (!soonTimer.Enabled) soonTimer.Start();
        }

        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg == AppBars.CallbackMsg)
            {
                if (m.WParam.ToInt32() == Native.ABN_FULLSCREENAPP)
                {
                    // Our own app grid fills the screen too, but the dock belongs on top of it.
                    fullscreen = m.LParam != IntPtr.Zero && !App.LauncherOpen;
                    WinKey.Suspended = App.AnyDockFullscreen();
                    UpdateSlideTarget();
                }
                return;
            }
            if ((uint)m.Msg == App.ToggleAppsMsg) { App.ToggleLauncher(); return; }
            if ((uint)m.Msg == App.ToggleStartMsg) { App.ToggleStart(); return; }
            if ((uint)m.Msg == App.ShowPickerMsg) { ShowAnyPicker(); return; }
            if ((uint)m.Msg == App.ToggleSearchMsg) { App.ToggleSearch(); return; }
            if ((uint)m.Msg == App.ShowSettingsMsg) { App.ShowDockSettings(); return; }
            if (m.Msg == 0x11)   // WM_QUERYENDSESSION: shut down or sign-out is starting
            {
                // Give the taskbar back now, while Explorer still answers; a few moments later
                // the process may be ended without any further notice.
                App.SessionEnding = true;
                try { if (Taskbar.Hidden) Taskbar.Restore(); } catch (Exception ex) { App.Log("session end: " + ex.Message); }
            }
            else if (m.Msg == 0x16 && m.WParam == IntPtr.Zero && App.SessionEnding)   // WM_ENDSESSION, cancelled
            {
                App.SessionEnding = false;
                BeginInvoke(new MethodInvoker(App.OnExplorerRestart));   // carry on: hide the taskbar again
            }
            // Things that concern every display are handled once, by the primary display's dock.
            if (IsMain && (uint)m.Msg == AppBars.TaskbarCreated) BeginInvoke(new MethodInvoker(App.OnExplorerRestart));
            if (IsMain && m.Msg == Native.WM_DISPLAYCHANGE) BeginInvoke(new MethodInvoker(App.OnDisplayChange));
            base.WndProc(ref m);
        }

        public void Relayout()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpiScale = g.DpiX / 96f;
            Metrics();
            if (appBar) RegisterAppBar();
            if (IsMain) BuildBackdrop();
            Render();
        }

        void UpdateSlideTarget()
        {
            slideTarget = (fullscreen || Taskbar.Peeking) ? 1 : 0;
            if (slideTarget == 1) ClosePicker();
            Kick();
        }

        void Kick()
        {
            if (animTimer.Enabled) return;
            lastMs = watch.Elapsed.TotalMilliseconds;
            animTimer.Start();
        }

        // ------------------------------------------------------------ windows -> items

        void Poll()
        {
            pollCount++;
            if (IsMain && Taskbar.Peeking)
            {
                double t = watch.Elapsed.TotalMilliseconds - peekStart;
                bool nearBottom = Cursor.Position.Y > Screen.FromPoint(Cursor.Position).Bounds.Bottom - U(80);
                if (t > 1500 && !Taskbar.IsRevealed(screen.Bottom) && !nearBottom) peekMisses++; else peekMisses = 0;
                if (peekMisses >= 3 || t > 90000) { Taskbar.EndPeek(); UpdateSlideTarget(); }
            }
            // Every dock steps aside while the real taskbar peeks in, and comes back after.
            if (((fullscreen || Taskbar.Peeking) ? 1 : 0) != slideTarget) UpdateSlideTarget();
            if (App.SessionEnding) return;
            if (IsMain)
            {
                // At sign-in DeskDock may start before Explorer has made the taskbar; hide it once it is there.
                if (Cfg.HideTaskbar && !Taskbar.Hidden && Taskbar.Tray() != IntPtr.Zero) App.OnExplorerRestart();
                Taskbar.KeepHidden();
            }
            Sync();
            double nowMs = watch.Elapsed.TotalMilliseconds;
            if (pollCount % 8 == 0)
            {
                CheckTrash();
                if (IsMain)
                {
                    WriteStats();
                    // A new wallpaper fades in over a second or two: look again shortly after, and once more later.
                    if (Backdrop.Changed()) { backdropDue = nowMs + 2500; backdropDue2 = nowMs + 9000; }
                }
            }
            if (backdropDue > 0 && nowMs >= backdropDue) { backdropDue = -1; BuildBackdrop(); Render(); }
            if (backdropDue2 > 0 && nowMs >= backdropDue2) { backdropDue2 = -1; BuildBackdrop(); Render(); }
        }

        /// Diagnostics on request: create an empty "stats.req" beside the program and "stats.txt" appears.
        void WriteStats()
        {
            try
            {
                string req = Path.Combine(App.Dir, "stats.req");
                if (!File.Exists(req)) { statRenders = 0; statTicks = 0; return; }
                File.Delete(req);
                File.WriteAllText(Path.Combine(App.Dir, "stats.txt"),
                    "renders=" + statRenders + " ticks=" + statTicks + " (since the previous check, about 3 s)\r\n"
                    + "animTimer=" + animTimer.Enabled + " hovering=" + hovering + " amount=" + amount + " slide=" + slide + "/" + slideTarget
                    + " menuOpen=" + MenuOpen + " press=" + (pressItem != null) + " drag=" + (dragItem != null) + " fullscreen=" + fullscreen
                    + " peeking=" + Taskbar.Peeking + " items=" + Items.Count + " window=" + winW + "x" + winH + "\r\n");
                statRenders = 0; statTicks = 0;
            }
            catch { }
        }

        public void PeekTaskbar()
        {
            if (!Taskbar.Hidden) return;
            Taskbar.BeginPeek();
            peekStart = watch.Elapsed.TotalMilliseconds;
            peekMisses = 0;
            UpdateSlideTarget();
        }

        void CheckTrash()
        {
            bool full = ShellUtil.RecycleBinHasItems();
            if (full == trashFull) return;
            trashFull = full;
            DockItem trash = FindByKey("#trash");
            if (trash == null) return;
            Bitmap b = ShellUtil.GetIcon("shell:RecycleBinFolder", 256);
            if (b == null) return;
            if (trash.IconSrc != null) trash.IconSrc.Dispose();
            trash.IconSrc = b;
            PrepareIcons(trash);
            Render();
        }

        static bool Same(List<IntPtr> a, List<IntPtr> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) { if (a[i] != b[i]) return false; }
            return true;
        }

        public void Sync()
        {
            List<WinInfo> wins = Tracker.Enumerate();
            Dictionary<string, List<IntPtr>> groups = new Dictionary<string, List<IntPtr>>();
            Dictionary<string, WinInfo> first = new Dictionary<string, WinInfo>();
            List<string> order = new List<string>();
            foreach (WinInfo w in wins)
            {
                List<IntPtr> list;
                if (!groups.TryGetValue(w.Key, out list))
                {
                    list = new List<IntPtr>();
                    groups[w.Key] = list; first[w.Key] = w; order.Add(w.Key);
                }
                list.Add(w.H);
            }

            bool changed = false;
            HashSet<string> used = new HashSet<string>();
            foreach (DockItem it in Items)
            {
                if (!it.IsApp) continue;
                used.Add(it.Key);
                List<IntPtr> list;
                if (!groups.TryGetValue(it.Key, out list)) list = NoWindows;
                if (!Same(it.Windows, list)) { it.Windows = new List<IntPtr>(list); changed = true; }
                if (it.Kind == ItemKind.App && !it.Pinned)
                {
                    double target = (it.Running || it.BounceStart >= 0) ? 1 : 0;
                    if (it.AppearTarget != target) { it.AppearTarget = target; changed = true; }
                }
            }
            foreach (string key in order)
            {
                if (used.Contains(key)) continue;
                DockItem it = ItemFromWindow(first[key]);
                it.Windows = new List<IntPtr>(groups[key]);
                it.Appear = 0; it.AppearTarget = 1;
                PrepareIcons(it);
                int at = Items.FindIndex(delegate(DockItem d) { return d.Kind == ItemKind.Separator; });
                Items.Insert(at < 0 ? Items.Count : at, it);
                changed = true;
            }

            IntPtr fg = Native.GetForegroundWindow();
            string name = null;
            foreach (DockItem it in Items) { if (it.IsApp && it.Windows.Contains(fg)) { name = it.Name; break; } }
            if (name == null)
            {
                string cls = Native.ClassName(fg);
                if (cls == "Progman" || cls == "WorkerW") name = Items[0].Name;
            }
            if (IsMain && name != null && name != activeName)
            {
                activeName = name;
                foreach (MenuBarWindow b in App.Bars) b.SetAppName(name);
            }

            if (changed) { Kick(); Render(); }
        }

        // ------------------------------------------------------------ layout and drawing

        void DoLayout()
        {
            double restTotal = 0;
            foreach (DockItem it in Items) restTotal += ((it.IsIcon ? icon : sepW) + gap) * it.Appear;
            restTotal -= gap;
            double restLeft = (winW - restTotal) / 2.0;
            double x = restLeft;
            foreach (DockItem it in Items)
            {
                double w0 = it.IsIcon ? icon : sepW;
                it.RestCenter = x + w0 * it.Appear / 2;
                x += (w0 + gap) * it.Appear;
            }

            double magTotal = 0;
            foreach (DockItem it in Items)
            {
                double s = 1;
                if (it.IsIcon && amount > 0)
                {
                    double d = Math.Abs(mouseX - it.RestCenter);
                    if (d < range) s = 1 + amount * (maxScale - 1) * 0.5 * (1 + Math.Cos(Math.PI * d / range));
                }
                it.Scale = s;
                double w0 = it.IsIcon ? icon * s : sepW;
                it.W = w0 * it.Appear;
                magTotal += (w0 + gap) * it.Appear;
            }
            magTotal -= gap;

            // Keep the point under the pointer where it is while the row grows.
            double t = restTotal > 0 ? (mouseX - restLeft) / restTotal : 0.5;
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            double left = restLeft - (magTotal - restTotal) * t;
            if (amount == 0) left = Math.Round(left);
            x = left;
            foreach (DockItem it in Items)
            {
                it.X = x;
                x += it.W + gap * it.Appear;
            }
            plateRect = new RectangleF((float)(left - padX), winH - margin - plateH, (float)(magTotal + 2 * padX), plateH);
        }

        float BounceOffset(DockItem it, double now)
        {
            if (it.BounceStart < 0) return 0;
            double phase = ((now - it.BounceStart) % BouncePeriod) / BouncePeriod;
            return (float)(4 * phase * (1 - phase) * icon * 0.44);
        }

        public void Render()
        {
            statRenders++;
            UpdateWindowSize();
            EnsureSurface(winW, winH);
            using (Graphics g = Graphics.FromImage(Surface))
            {
                g.Clear(Color.Transparent);
                PaintAll(g);
            }
            Present(winX, baseBottom - winH, 255);
        }

        void PaintAll(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            DoLayout();
            if (slide > 0.995) return;

            float off = (float)(slide * (plateH + margin + U(14)));
            RectangleF pr = plateRect;
            pr.Y += off;
            float radius = plateH * 0.29f;

            // Nearly invisible, but it makes the plate and the strip below it catch the mouse.
            using (SolidBrush hot = new SolidBrush(Color.FromArgb(1, 0, 0, 0)))
                g.FillRectangle(hot, pr.X, pr.Y, pr.Width, winH - pr.Y);

            for (int k = 4; k >= 1; k--)
            {
                RectangleF sr = RectangleF.Inflate(pr, k * 1.3f, k * 1.3f);
                sr.Y += U(2);
                using (GraphicsPath sp = Gfx.Rounded(sr, radius + k * 1.3f))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(light ? 8 : 14, 0, 0, 0))) g.FillPath(sb, sp);
            }

            Bitmap strip = Backdrop.BottomFor(screen);   // this display's own softened strip
            bool glassy = strip != null;
            int a = glassy ? (light ? 112 : 128) : App.PlateAlpha;
            using (GraphicsPath p = Gfx.Rounded(pr, radius))
            {
                if (glassy)
                {
                    if (glass == null || glassVersion != Backdrop.Version)
                    {
                        if (glass != null) glass.Dispose();
                        glass = new TextureBrush(strip, WrapMode.Clamp);
                        glassVersion = Backdrop.Version;
                    }
                    // The strip is the bottom of the screen; line it up with where this window really is.
                    glass.ResetTransform();
                    glass.TranslateTransform(screen.Left - winX, (screen.Bottom - strip.Height) - (baseBottom - winH));
                    g.FillPath(glass, p);
                }
                Color c1 = light ? Color.FromArgb(a, 252, 252, 254) : Color.FromArgb(a, 58, 58, 62);
                Color c2 = light ? Color.FromArgb(a, 232, 233, 238) : Color.FromArgb(a, 34, 34, 38);
                using (LinearGradientBrush br = new LinearGradientBrush(new RectangleF(pr.X, pr.Y - 1, pr.Width, pr.Height + 2), c1, c2, 90f))
                    g.FillPath(br, p);
            }
            using (GraphicsPath p = Gfx.Rounded(RectangleF.Inflate(pr, 0.5f, 0.5f), radius + 0.5f))
            using (Pen pen = new Pen(Color.FromArgb(light ? 40 : 110, 0, 0, 0), 1f)) g.DrawPath(pen, p);
            using (GraphicsPath p = Gfx.Rounded(RectangleF.Inflate(pr, -0.5f, -0.5f), radius - 0.5f))
            using (Pen pen = new Pen(light ? Color.FromArgb(170, 255, 255, 255) : Color.FromArgb(55, 255, 255, 255), 1f)) g.DrawPath(pen, p);

            float baseY = pr.Bottom - padBottom;
            double now = watch.Elapsed.TotalMilliseconds;
            bool leftDown = (Control.MouseButtons & MouseButtons.Left) != 0;
            using (SolidBrush dot = new SolidBrush(light ? Color.FromArgb(205, 40, 40, 44) : Color.FromArgb(235, 255, 255, 255)))
            using (Pen sepPen = new Pen(light ? Color.FromArgb(64, 0, 0, 0) : Color.FromArgb(80, 255, 255, 255), 1f))
            {
                foreach (DockItem it in Items)
                {
                    if (it.W < 1) continue;
                    if (!it.IsIcon)
                    {
                        float sx = (float)Math.Round(it.X + it.W / 2) + 0.5f;
                        g.DrawLine(sepPen, sx, pr.Y + U(9), sx, pr.Bottom - U(9));
                        continue;
                    }
                    float size = (float)it.W;
                    float ix = (float)it.X;
                    float iy = baseY - size - BounceOffset(it, now);
                    if (it == dragItem) { ix = (float)(mouseX - size / 2); iy -= U(8); }
                    bool rest = it.Scale == 1 && it.Appear == 1 && it != dragItem && it.BounceStart < 0;
                    Bitmap src = rest ? it.IconRest : it.IconBig;
                    if (rest) { ix = (float)Math.Round(ix); iy = (float)Math.Round(iy); }
                    if (it == pressItem && dragItem == null && leftDown)
                        g.DrawImage(src, new Rectangle((int)ix, (int)iy, (int)size, (int)size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, dimAttr);
                    else
                        g.DrawImage(src, ix, iy, size, size);
                    if (it.Running)
                    {
                        // one dot per window, three at most
                        float d = U(4) + 0.5f, sp = d + U(2.5);
                        int n = Math.Min(3, it.Windows.Count);
                        float x0 = ix + size / 2 - (n - 1) * sp / 2 - d / 2;
                        for (int k = 0; k < n; k++) g.FillEllipse(dot, x0 + k * sp, pr.Bottom - padBottom / 2f - d / 2 + 0.5f, d, d);
                    }
                }
            }

            if (hoverItem != null && hoverItem.IsIcon && dragItem == null && !MenuOpen && hoverItem.Name != "" && slide < 0.05
                && !PickerOpenFor(hoverItem) && !Showcase)
                PaintLabel(g, hoverItem, baseY);
        }

        // ------------------------------------------------------------ the windows of one app

        WindowPicker picker;
        DockItem pickCandidate;
        double pickSince;

        bool PickerOpenFor(DockItem it)
        {
            return picker != null && picker.IsOpen && picker.Item == it;
        }

        void OpenPicker(DockItem it, double holdMs)
        {
            if (picker == null) picker = new WindowPicker(this);
            int top = baseBottom - winH + (int)plateRect.Top;   // the plate's top edge on screen
            int lift = (int)(icon * (maxScale - 1)) + U(12);    // clear of the tallest magnified icon
            Rectangle column = Rectangle.FromLTRB(winX + (int)(it.X - gap), top - lift, winX + (int)(it.X + it.W + gap), screen.Bottom);
            picker.ShowFor(it, column, top - lift, screen, holdMs);
            Render();
        }

        void ClosePicker()
        {
            if (picker != null && picker.IsOpen) picker.ClosePicker();
        }

        /// Diagnostics: shows the picker for the first app that has several windows.
        void ShowAnyPicker()
        {
            foreach (DockItem it in Items)
            {
                if (it.IsApp && it.Windows.Count >= 2) { OpenPicker(it, 3500); return; }
            }
        }

        void PaintLabel(Graphics g, DockItem h, float baseY)
        {
            SizeF ts = g.MeasureString(h.Name, labelFont, 2000, StringFormat.GenericTypographic);
            float bw = ts.Width + U(24), bh = U(26);
            float cx = (float)(h.X + h.W / 2);
            float bx = cx - bw / 2;
            if (bx < 4) bx = 4;
            if (bx + bw > winW - 4) bx = winW - 4 - bw;
            float by = baseY - (float)h.W - BounceOffset(h, watch.Elapsed.TotalMilliseconds) - U(13) - bh;
            if (by < 2) by = 2;
            RectangleF b = new RectangleF(bx, by, bw, bh);
            Color fill = light ? Color.FromArgb(238, 250, 250, 251) : Color.FromArgb(238, 52, 52, 56);
            using (SolidBrush fb = new SolidBrush(fill))
            {
                using (GraphicsPath p = Gfx.Rounded(b, U(7)))
                {
                    g.FillPath(fb, p);
                    using (Pen pen = new Pen(Color.FromArgb(light ? 46 : 120, 0, 0, 0), 1f)) g.DrawPath(pen, p);
                }
                float aw = U(6);
                g.FillPolygon(fb, new PointF[] {
                    new PointF(cx - aw, b.Bottom - 1.5f), new PointF(cx + aw, b.Bottom - 1.5f), new PointF(cx, b.Bottom + U(5)) });
            }
            using (StringFormat sf = new StringFormat())
            using (SolidBrush tb = new SolidBrush(light ? Color.FromArgb(255, 32, 32, 36) : Color.White))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(h.Name, labelFont, tb, new RectangleF(b.X, b.Y - 1, b.Width, b.Height), sf);
            }
        }

        // ------------------------------------------------------------ animation

        void AnimTick(object sender, EventArgs e)
        {
            double now = watch.Elapsed.TotalMilliseconds;
            double dt = Math.Min(50, now - lastMs);
            lastMs = now;
            bool dirty = false;
            statTicks++;

            Point c = Cursor.Position;
            double mx = c.X - winX, my = c.Y - (baseBottom - winH);
            bool canHover = slide < 0.05 && !fullscreen;
            bool inEnter = canHover && mx >= plateRect.Left && mx <= plateRect.Right && my >= plateRect.Top && my <= winH;
            bool inStay = canHover && mx >= plateRect.Left - U(14) && mx <= plateRect.Right + U(14)
                          && my >= plateRect.Top - icon * (maxScale - 1) - U(10) && my <= winH;
            bool hov = MenuOpen ? hovering : (dragItem != null || inEnter || (hovering && inStay));
            if (Showcase && canHover)
            {
                // The settings window shows the magnification as if the pointer rested in the middle of the dock.
                hov = true;
                mx = winW / 2.0;
            }
            if (hov != hovering) { hovering = hov; dirty = true; }
            if (hovering && !MenuOpen && mx != mouseX) { mouseX = mx; dirty = true; }

            double target = (hovering && Cfg.Magnify) ? 1 : 0;
            if (amount != target)
            {
                amount += (target - amount) * (1 - Math.Exp(-dt / 55.0));
                if (Math.Abs(target - amount) < 0.004) amount = target;
                dirty = true;
            }

            if (pressItem != null && dragItem == null && pressButton == MouseButtons.Left && pressItem.Kind == ItemKind.App
                && (Control.MouseButtons & MouseButtons.Left) != 0 && Math.Abs(mx - pressPoint.X) > U(10))
            {
                dragItem = pressItem;
                dirty = true;
            }
            if (dragItem != null && ReorderDrag(mx)) dirty = true;

            if (!MenuOpen)
            {
                DockItem hi = (hovering && dragItem == null) ? HitTest(mx) : null;
                if (hi != hoverItem) { hoverItem = hi; dirty = true; }
            }

            // Resting on an app with several windows brings up its windows, as the taskbar does.
            DockItem multi = (!Showcase && hoverItem != null && hoverItem.IsApp && hoverItem.Windows.Count >= 2 && dragItem == null && !MenuOpen && pressItem == null) ? hoverItem : null;
            if (multi != pickCandidate) { pickCandidate = multi; pickSince = now; }
            else if (multi != null && !PickerOpenFor(multi) && now - pickSince > (picker != null && picker.IsOpen ? 160 : 420)) OpenPicker(multi, 0);

            bool moving = false;
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                DockItem it = Items[i];
                if (it.Appear != it.AppearTarget)
                {
                    it.Appear += (it.AppearTarget - it.Appear) * (1 - Math.Exp(-dt / 70.0));
                    if (Math.Abs(it.AppearTarget - it.Appear) < 0.01) it.Appear = it.AppearTarget;
                    dirty = true; moving = true;
                    if (it.AppearTarget == 0 && it.Appear == 0)
                    {
                        Items.RemoveAt(i);
                        if (hoverItem == it) hoverItem = null;
                        if (pressItem == it) pressItem = null;
                        if (it.IconBig != null) it.IconBig.Dispose();
                        if (it.IconRest != null) it.IconRest.Dispose();
                        if (it.IconSrc != null) it.IconSrc.Dispose();
                        continue;
                    }
                }
                if (it.BounceStart >= 0)
                {
                    double t = now - it.BounceStart;
                    int cycle = (int)(t / BouncePeriod);
                    if (cycle != it.BounceCycle)
                    {
                        it.BounceCycle = cycle;
                        if (it.Running || t > 9000) it.BounceStart = -1;
                    }
                    dirty = true; moving = true;
                }
            }

            if (slide != slideTarget)
            {
                slide += (slideTarget - slide) * (1 - Math.Exp(-dt / 80.0));
                if (Math.Abs(slideTarget - slide) < 0.004) slide = slideTarget;
                dirty = true; moving = true;
            }

            if (dirty) Render();
            if (!hovering && amount == 0 && !moving && pressItem == null && dragItem == null) animTimer.Stop();
        }

        DockItem HitTest(double mx)
        {
            foreach (DockItem it in Items)
            {
                if (!it.IsIcon || it.W < 1) continue;
                if (mx >= it.X - gap / 2.0 && mx < it.X + it.W + gap / 2.0) return it;
            }
            return null;
        }

        bool ReorderDrag(double mx)
        {
            int from = Items.IndexOf(dragItem);
            if (from < 0) { dragItem = null; return true; }
            int lo = Items.FindIndex(delegate(DockItem d) { return d.Kind == ItemKind.App; });
            int hi = Items.FindLastIndex(delegate(DockItem d) { return d.Kind == ItemKind.App; });
            int to = from;
            while (to > lo && mx < Items[to - 1].X + Items[to - 1].W / 2) to--;
            while (to < hi && mx > Items[to + 1].X + Items[to + 1].W / 2) to++;
            if (to == from) return false;
            Items.RemoveAt(from);
            Items.Insert(to, dragItem);
            return true;
        }

        // ------------------------------------------------------------ mouse

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Kick();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Kick();
            pressItem = HitTest(e.X);
            pressButton = e.Button;
            pressPoint = e.Location;
            Render();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            DockItem p = pressItem;
            pressItem = null;
            if (dragItem != null)
            {
                dragItem.Pinned = true;   // dragging an app to a place of its own keeps it, as on a Mac
                dragItem = null;
                SavePins();
                Render();
                return;
            }
            Render();
            if (e.Button != pressButton) return;
            DockItem at = HitTest(e.X);
            if (p != null && at == p) ItemClicked(p, e.Button);
            else if (p == null && at == null && e.Button == MouseButtons.Right) ShowDockMenu();
        }

        void ItemClicked(DockItem it, MouseButtons button)
        {
            if (button == MouseButtons.Right) { ShowItemMenu(it); return; }
            if (button == MouseButtons.Middle || (button == MouseButtons.Left && (Control.ModifierKeys & Keys.Shift) != 0))
            {
                if (it.IsApp) LaunchItem(it);
                return;
            }
            if (button != MouseButtons.Left) return;
            if (it.Kind == ItemKind.Apps) App.ToggleLauncher();
            else if (it.Kind == ItemKind.Search) App.ToggleSearch();
            else if (it.Kind == ItemKind.Trash) Run("explorer.exe", "shell:RecycleBinFolder");
            else Activate(it);
        }

        void Activate(DockItem it)
        {
            if (!it.Running) { LaunchItem(it); return; }
            if (it.Windows.Count >= 2)
            {
                // Several windows: the first click shows them all; a second click goes to the one used last.
                if (!PickerOpenFor(it)) { OpenPicker(it, 0); return; }
                ClosePicker();
                ActivateWindow(it.Windows[0]);
                return;
            }
            IntPtr fg = Native.GetForegroundWindow();
            if (it.Windows.Contains(fg)) Native.PostMessage(fg, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_MINIMIZE, IntPtr.Zero);
            else ActivateWindow(it.Windows[0]);
        }

        public static void ActivateWindow(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
            if (!Native.SetForegroundWindow(h))
            {
                Native.TapKey(0x12);   // an Alt tap lifts the foreground lock
                Native.SetForegroundWindow(h);
            }
        }

        void LaunchItem(DockItem it)
        {
            try
            {
                if (it.Kind == ItemKind.Finder) Process.Start("explorer.exe");
                else if (it.Launch.StartsWith(ShellUtil.AppsFolder, StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", it.Launch);
                else
                {
                    ProcessStartInfo psi = new ProcessStartInfo(it.Launch);
                    psi.UseShellExecute = true;
                    if (it.Launch.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) psi.WorkingDirectory = Path.GetDirectoryName(it.Launch);
                    Process.Start(psi);
                }
                it.BounceStart = watch.Elapsed.TotalMilliseconds;
                it.BounceCycle = 0;
                Kick();
            }
            catch (Exception ex) { App.Log("launch " + it.Launch + ": " + ex.Message); }
        }

        static void Run(string file, string args)
        {
            try { Process.Start(file, args); }
            catch (Exception ex) { App.Log("run " + file + ": " + ex.Message); }
        }

        // ------------------------------------------------------------ menus

        void ShowMenu(ContextMenuStrip m, Point screenPoint)
        {
            ClosePicker();
            MenuOpen = true;
            IntPtr prev = Native.GetForegroundWindow();
            m.Closed += delegate
            {
                MenuOpen = false;
                Kick();
                if (Native.GetForegroundWindow() == Handle && Native.IsWindow(prev)) Native.SetForegroundWindow(prev);
            };
            Native.SetForegroundWindow(Handle);   // so a click anywhere else closes the menu
            m.Show(screenPoint, ToolStripDropDownDirection.AboveRight);
        }

        void ShowItemMenu(DockItem it)
        {
            ContextMenuStrip m = Menus.Create();
            if (it.IsApp)
            {
                IntPtr fg = Native.GetForegroundWindow();
                foreach (IntPtr h in it.Windows)
                {
                    IntPtr hh = h;
                    string t = Native.WindowText(h);
                    if (t.Length > 60) t = t.Substring(0, 58) + "…";
                    ToolStripMenuItem wi = Menus.Add(m.Items, t.Replace("&", "&&"), delegate { ActivateWindow(hh); });
                    wi.Checked = h == fg;
                }
                if (it.Windows.Count > 0) m.Items.Add(new ToolStripSeparator());
                Menus.Add(m.Items, L.T("Új ablak", "New Window"), delegate { LaunchItem(it); });
                if (it.Kind == ItemKind.App)
                {
                    ToolStripMenuItem keep = Menus.Add(m.Items, L.T("Megtartás a Dokkban", "Keep in Dock"), delegate
                    {
                        it.Pinned = !it.Pinned;
                        SavePins();
                        Sync();
                    });
                    keep.Checked = it.Pinned;
                }
                if (it.ExePath != "")
                    Menus.Add(m.Items, L.T("Megjelenítés a mappában", "Show in Folder"), delegate { Run("explorer.exe", "/select,\"" + it.ExePath + "\""); });
                if (it.Running)
                {
                    m.Items.Add(new ToolStripSeparator());
                    Menus.Add(m.Items, it.Windows.Count > 1 ? L.T("Összes ablak bezárása", "Close All Windows") : L.T("Bezárás", "Close"), delegate
                    {
                        foreach (IntPtr h in new List<IntPtr>(it.Windows))
                            Native.PostMessage(h, Native.WM_SYSCOMMAND, (IntPtr)Native.SC_CLOSE, IntPtr.Zero);
                    });
                }
            }
            else if (it.Kind == ItemKind.Trash)
            {
                Menus.Add(m.Items, L.T("Megnyitás", "Open"), delegate { Run("explorer.exe", "shell:RecycleBinFolder"); });
                ToolStripMenuItem empty = Menus.Add(m.Items, L.T("Lomtár ürítése…", "Empty Recycle Bin…"), delegate { Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0); });
                empty.Enabled = trashFull;
            }
            else if (it.Kind == ItemKind.Search)
            {
                Menus.Add(m.Items, L.T("Keresés", "Search"), delegate { App.ToggleSearch(); });
                Menus.Add(m.Items, L.T("Windows-keresés", "Windows Search"), delegate { Native.WinCombo((byte)'S'); });
            }
            else if (it.Kind == ItemKind.Apps)
            {
                Menus.Add(m.Items, L.T("Alkalmazások", "Apps"), delegate { App.ToggleLauncher(); });
                Menus.Add(m.Items, L.T("Windows-keresés", "Windows Search"), delegate { Native.WinCombo((byte)'S'); });
                Menus.Add(m.Items, L.T("Eredeti Start menü", "Original Start Menu"), delegate { Native.WinCombo(0); });
            }
            ShowMenu(m, new Point(winX + (int)it.X, baseBottom - winH + (int)plateRect.Top - U(10)));
        }

        void ShowDockMenu()
        {
            ContextMenuStrip m = Menus.Create();
            AddOptions(m.Items);
            m.Items.Add(new ToolStripSeparator());
            Menus.Add(m.Items, L.T("DeskDock bezárása", "Quit DeskDock"), delegate { App.Quit(); });
            Point c = Cursor.Position;
            ShowMenu(m, new Point(c.X, baseBottom - winH + (int)plateRect.Top - U(10)));
        }

        /// The dock's own settings; also shown under the menu bar's system menu.
        public void AddOptions(ToolStripItemCollection items)
        {
            Menus.Add(items, L.T("Méret és nagyítás…", "Size and Magnification…"), delegate { App.ShowDockSettings(); });
            ToolStripMenuItem mag = Menus.Add(items, L.T("Nagyítás", "Magnification"), delegate { Cfg.Magnify = !Cfg.Magnify; ApplyConfig(); });
            mag.Checked = Cfg.Magnify;
            items.Add(new ToolStripSeparator());
            ToolStripMenuItem bar = Menus.Add(items, L.T("Menüsor", "Menu Bar"), delegate { Cfg.MenuBar = !Cfg.MenuBar; Cfg.Save(); App.ApplyMenuBar(); });
            bar.Checked = Cfg.MenuBar;
            if (Screen.AllScreens.Length > 1)
            {
                ToolStripMenuItem all = Menus.Add(items, L.T("Dokk minden kijelzőn", "Dock on Every Display"), delegate
                {
                    Cfg.DockOnAllDisplays = !Cfg.DockOnAllDisplays;
                    Cfg.Save();
                    App.SyncDocks();
                });
                all.Checked = Cfg.DockOnAllDisplays;
            }
            ToolStripMenuItem win = Menus.Add(items, L.T("Win billentyű: saját Start menü", "Windows Key Opens This Start Menu"), delegate
            {
                Cfg.WinKeyOpensApps = !Cfg.WinKeyOpensApps;
                Cfg.Save();
                WinKey.Enabled = Cfg.WinKeyOpensApps;
            });
            win.Checked = Cfg.WinKeyOpensApps;
            ToolStripMenuItem auto = Menus.Add(items, L.T("Indítás a Windowszal", "Start with Windows"), delegate
            {
                Cfg.StartWithWindows = !Config.AutoStart;
                Cfg.Save();
                Cfg.ApplyAutoStart();
            });
            auto.Checked = Config.AutoStart;
            if (Taskbar.Hidden)
                Menus.Add(items, L.T("Windows-tálca megjelenítése", "Show Windows Taskbar"), delegate { PeekTaskbar(); });
        }

        /// Icon size or magnification changed: every display's dock follows.
        void ApplyConfig() { App.CommitDockSizes(); }

        /// New sizes for good: the reserved screen space follows too.
        public void ApplySizes()
        {
            Metrics();
            if (appBar) RegisterAppBar();
        }

        /// New sizes while a slider is being dragged: only the picture changes, the windows below stay put.
        public void PreviewSizes()
        {
            Metrics();
            Render();
        }

        // ------------------------------------------------------------ drag and drop

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            Kick();
            OnDragOver(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.None; return; }
            DockItem at = HitTest(e.X - winX);
            DragDropEffects want = DragDropEffects.Link;
            if (at != null && at.Kind == ItemKind.Trash) want = DragDropEffects.Move;
            else if (at != null && at.IsApp) want = DragDropEffects.Copy;
            if ((e.AllowedEffect & want) == 0)
            {
                want = (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : e.AllowedEffect;
            }
            e.Effect = want;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            DockItem at = HitTest(e.X - winX);
            try
            {
                if (at != null && at.Kind == ItemKind.Trash)
                {
                    foreach (string f in files)
                    {
                        if (Directory.Exists(f)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        else if (File.Exists(f)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    }
                    CheckTrash();
                }
                else if (at != null && at.Kind == ItemKind.App && at.ExePath != "")
                {
                    string args = "";
                    foreach (string f in files) args += "\"" + f + "\" ";
                    Run(at.ExePath, args.Trim());
                }
                else if (at != null && at.Kind == ItemKind.Finder)
                {
                    Run("explorer.exe", "/select,\"" + files[0] + "\"");
                }
                else
                {
                    int sepAt = Items.FindIndex(delegate(DockItem d) { return d.Kind == ItemKind.Separator; });
                    foreach (string f in files)
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext != ".lnk" && ext != ".exe") continue;
                        DockItem it = ItemFromLaunch(f);
                        if (it == null) continue;
                        DockItem existing = FindByKey(it.Key);
                        if (existing != null) { existing.Pinned = true; continue; }
                        it.Pinned = true;
                        it.Appear = 0; it.AppearTarget = 1;
                        PrepareIcons(it);
                        Items.Insert(sepAt < 0 ? Items.Count : sepAt, it);
                        sepAt++;
                    }
                    SavePins();
                    Kick();
                }
            }
            catch (Exception ex) { App.Log("drop: " + ex.Message); }
        }

        // ------------------------------------------------------------ preview picture (no window, nothing on screen changes)

        /// README pictures: pretend a few of the apps are running (by position in the dock).
        public void DemoRunning()
        {
            int[] counts = new int[] { 1, 0, 0, 0, 2, 0, 0, 1, 0 };
            for (int i = 0; i < Items.Count && i < counts.Length; i++)
            {
                if (!Items[i].IsApp) continue;
                Items[i].Windows = new List<IntPtr>();
                for (int k = 0; k < counts[i]; k++) Items[i].Windows.Add(new IntPtr(1000 + i * 10 + k));
            }
        }

        public Bitmap Snapshot(int hover, Image wallpaper)
        {
            if (!App.Demo) Sync();
            BuildBackdrop();
            foreach (DockItem it in Items) it.Appear = it.AppearTarget;
            Items.RemoveAll(delegate(DockItem d) { return d.Appear == 0; });
            amount = 0; hovering = false; hoverItem = null;
            DoLayout();
            if (hover >= 0 && hover < Items.Count && Items[hover].IsIcon)
            {
                mouseX = Items[hover].RestCenter;
                amount = 1; hovering = true; hoverItem = Items[hover];
            }
            Render();
            int dockW = winW, dockX = winX - screen.Left;
            winW = screen.Width;   // the picture shows the whole width of the screen
            Bitmap result = new Bitmap(winW, winH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                if (wallpaper != null)
                {
                    // the bottom strip of the wallpaper, scaled to fill the screen
                    float sc = Math.Max(screen.Width / (float)wallpaper.Width, screen.Height / (float)wallpaper.Height);
                    float w = wallpaper.Width * sc, h = wallpaper.Height * sc;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(wallpaper, (screen.Width - w) / 2, (screen.Height - h) / 2 - (screen.Height - winH), w, h);
                }
                else if (!App.Demo)   // for the README pictures the dock stays see-through, to be laid over a background
                {
                    using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, winW, winH), Color.FromArgb(40, 80, 140), Color.FromArgb(120, 60, 130), 0f))
                        g.FillRectangle(br, 0, 0, winW, winH);
                }
                g.DrawImage(Surface, dockX, 0, dockW, winH);
            }
            winW = dockW;
            return result;
        }
    }
}
