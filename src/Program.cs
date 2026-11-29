using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskDock
{
    /// A window that opens without taking the focus (diagnostics only).
    class QuietForm : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    /// DeskDock: a Mac-style dock and menu bar for Windows.
    ///
    ///   DeskDock.exe                    run (hides the Windows taskbar while it runs)
    ///   DeskDock.exe --quit             ask the running copy to exit and restore the taskbar
    ///   DeskDock.exe --restore          put the Windows taskbar back (after a crash or a kill)
    ///   DeskDock.exe --snapshot a.png [n]   draw the dock into a picture, item n hovered; changes nothing
    static class App
    {
        public static string Dir;
        public static Config Cfg;
        public static DockWindow Dock;
        public static bool ReadOnly;
        public static bool Demo;                  // drawing the README pictures: nothing personal may show
        public static volatile bool SessionEnding;   // Windows is shutting down or signing out: leave the taskbar alone
        public static string DemoWallpaper = "";  // the picture used instead of the real wallpaper then
        public static int PlateAlpha = 168;   // how solid the dock plate is (0-255)
        public static int BarAlpha = 200;

        public static readonly uint ToggleAppsMsg = Native.RegisterWindowMessage("DeskDock.ToggleApps");
        public static readonly uint ToggleStartMsg = Native.RegisterWindowMessage("DeskDock.ToggleStart");
        public static readonly uint ShowPickerMsg = Native.RegisterWindowMessage("DeskDock.ShowPicker");
        public static readonly uint ToggleSearchMsg = Native.RegisterWindowMessage("DeskDock.ToggleSearch");
        public static readonly uint ShowSettingsMsg = Native.RegisterWindowMessage("DeskDock.ShowSettings");

        static bool cleaned;
        static Mutex mutex;

        [STAThread]
        static int Main(string[] args)
        {
            Dir = Path.GetDirectoryName(Application.ExecutablePath);
            Native.SetProcessDPIAware();
            string a0 = args.Length > 0 ? args[0].ToLowerInvariant() : "";

            if (a0 == "--restore") { Taskbar.Restore(); return 0; }
            if (a0 == "--quit")
            {
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--icon" && args.Length > 2)
            {
                // diagnostics: the untouched shell image of one item
                ShellUtil.NoTrim = true;
                using (Bitmap b = ShellUtil.GetIcon(args[1], 256))
                {
                    if (b == null) return 1;
                    b.Save(args[2], ImageFormat.Png);
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    for (int y = 0; y < b.Height; y += 8)
                    {
                        for (int x = 0; x < b.Width; x += 8) sb.Append(b.GetPixel(x, y).A.ToString("X2")).Append(' ');
                        sb.AppendLine();
                    }
                    File.WriteAllText(args[2] + ".txt", sb.ToString());
                }
                return 0;
            }
            if (a0 == "--apps")
            {
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, (int)ToggleAppsMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--readme-shots" && args.Length > 1)
            {
                // the pictures for the README, drawn with sample data only
                try { DemoData.MakeAll(args[1]); return 0; }
                catch (Exception ex) { Log("readme-shots: " + ex); return 1; }
            }
            if (a0 == "--settings")
            {
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, (int)ShowSettingsMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--settings-snapshot" && args.Length > 1)
            {
                // diagnostics: the size and magnification window as a picture
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    using (Bitmap b = new DockSettingsWindow().Preview()) b.Save(args[1], ImageFormat.Png);
                    return 0;
                }
                catch (Exception ex) { Log("settings-snapshot: " + ex); return 1; }
            }
            if (a0 == "--search")
            {
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, (int)ToggleSearchMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--search-snapshot" && args.Length > 1)
            {
                // diagnostics: the search window as a picture for a given query
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    string sq = args.Length > 2 ? args[2] : "";
                    using (Bitmap b = new SearchWindow().Preview(sq)) b.Save(args[1], ImageFormat.Png);
                    // how long the two halves of a search take, once everything is warm
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 20; i++) SearchEngine.Instant(sq, 5, 3);
                    double instant = sw.Elapsed.TotalMilliseconds / 20;
                    sw.Restart();
                    int found = SearchEngine.QueryFiles(sq, 5).Count;
                    File.WriteAllText(args[1] + ".txt", "instant part: " + instant.ToString("0.00") + " ms\r\nfile query: " + sw.ElapsedMilliseconds + " ms (" + found + " shown)\r\n");
                    return 0;
                }
                catch (Exception ex) { Log("search-snapshot: " + ex); return 1; }
            }
            if (a0 == "--picker")
            {
                // diagnostics: show the window picker of the first app that has several windows, for a few seconds
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, (int)ShowPickerMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--test-windows")
            {
                // diagnostics: three small windows of one app for a few seconds (one minimised), to try the picker on
                Color[] cols = new Color[] { Color.FromArgb(52, 120, 246), Color.FromArgb(48, 176, 110), Color.FromArgb(240, 150, 40) };
                for (int i = 0; i < 3; i++)
                {
                    Form f = new QuietForm();
                    f.Text = "Próbaablak " + (i + 1);
                    f.StartPosition = FormStartPosition.Manual;
                    f.Bounds = new Rectangle(Screen.PrimaryScreen.WorkingArea.Right - 420 - i * 60, Screen.PrimaryScreen.WorkingArea.Top + 80 + i * 60, 360, 240);
                    f.BackColor = cols[i];
                    if (i == 2) f.WindowState = FormWindowState.Minimized;
                    f.Show();
                }
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = args.Length > 1 ? int.Parse(args[1]) : 9000;
                t.Tick += delegate { Application.Exit(); };
                t.Start();
                Application.Run();
                return 0;
            }
            if (a0 == "--start")
            {
                IntPtr h = Native.FindWindow(null, DockWindow.Title);
                if (h != IntPtr.Zero) Native.PostMessage(h, (int)ToggleStartMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            if (a0 == "--start-snapshot" && args.Length > 1)
            {
                // diagnostics: the Start panel as a picture, plus what it found
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    using (Bitmap b = new StartPanel().Preview(args.Length > 2 ? args[2] : "")) b.Save(args[1], ImageFormat.Png);
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.AppendLine("most used:");
                    foreach (AppEntry a in StartData.Frequent) sb.AppendLine("  " + a.Name + "  |  " + a.Path);
                    sb.AppendLine("recent files: " + StartData.Recent.Count);
                    File.WriteAllText(args[1] + ".txt", sb.ToString(), System.Text.Encoding.UTF8);
                    return 0;
                }
                catch (Exception ex) { Log("start-snapshot: " + ex); return 1; }
            }
            if (a0 == "--apps-snapshot" && args.Length > 1)
            {
                // diagnostics: the app grid as a picture, plus the list of apps it found
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    using (Bitmap b = new LauncherWindow().Preview(args.Length > 2 ? args[2] : "")) b.Save(args[1], ImageFormat.Png);
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.AppendLine("loaded in " + sw.ElapsedMilliseconds + " ms, " + AppCatalog.Apps.Count + " apps");
                    foreach (AppEntry a in AppCatalog.Apps) sb.AppendLine(a.Name + "  |  " + a.Path);
                    File.WriteAllText(args[1] + ".txt", sb.ToString(), System.Text.Encoding.UTF8);
                    return 0;
                }
                catch (Exception ex) { Log("apps-snapshot: " + ex); return 1; }
            }
            if (a0 == "--bench" && args.Length > 1)
            {
                // diagnostics: how long the recurring jobs take
                ReadOnly = true;
                Cfg = Config.Load();
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                DockWindow d = new DockWindow(Cfg);
                sb.AppendLine("startup (icons): " + sw.ElapsedMilliseconds + " ms");
                sw.Restart(); for (int i = 0; i < 50; i++) Tracker.Enumerate();
                sb.AppendLine("Tracker.Enumerate: " + (sw.Elapsed.TotalMilliseconds / 50).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < 50; i++) d.Sync();
                sb.AppendLine("Sync: " + (sw.Elapsed.TotalMilliseconds / 50).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < 5; i++) ShellUtil.RecycleBinHasItems();
                sb.AppendLine("RecycleBinHasItems: " + (sw.Elapsed.TotalMilliseconds / 5).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < 5; i++) Taskbar.KeepHidden();
                sb.AppendLine("KeepHidden: " + (sw.Elapsed.TotalMilliseconds / 5).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < 100; i++) d.Render();
                sb.AppendLine("Render (rest): " + (sw.Elapsed.TotalMilliseconds / 100).ToString("0.00") + " ms");
                using (Bitmap b = d.Snapshot(3, null)) { }
                sw.Restart(); for (int i = 0; i < 100; i++) d.Render();
                sb.AppendLine("Render (magnified): " + (sw.Elapsed.TotalMilliseconds / 100).ToString("0.00") + " ms");
                MenuBarWindow mb = new MenuBarWindow(Cfg);
                sw.Restart(); for (int i = 0; i < 100; i++) mb.Render();
                sb.AppendLine("MenuBar.Render: " + (sw.Elapsed.TotalMilliseconds / 100).ToString("0.00") + " ms");
                sw.Restart(); for (int i = 0; i < 3; i++) mb.ReadStatus();
                sb.AppendLine("MenuBar.ReadStatus: " + (sw.Elapsed.TotalMilliseconds / 3).ToString("0.00") + " ms");
                File.WriteAllText(args[1], sb.ToString());
                return 0;
            }
            if (a0 == "--dump" && args.Length > 1)
            {
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    DockWindow d = new DockWindow(Cfg);
                    d.Sync();
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    foreach (DockItem it in d.Items)
                        sb.AppendLine(it.Kind + " | pinned=" + it.Pinned + " | windows=" + it.Windows.Count + " | " + it.Name + " | " + it.Key + " | " + it.Launch
                            + " | icon=" + (it.IconSrc == null ? "none" : it.IconSrc.Width + "px"));
                    File.WriteAllText(args[1], sb.ToString(), System.Text.Encoding.UTF8);
                    return 0;
                }
                catch (Exception ex) { Log("dump: " + ex); return 1; }
            }
            if (a0 == "--snapshot" && args.Length > 1)
            {
                try
                {
                    ReadOnly = true;
                    Cfg = Config.Load();
                    int hover = args.Length > 2 ? int.Parse(args[2]) : -1;
                    DockWindow d = new DockWindow(Cfg);
                    Image wall = null;
                    try
                    {
                        string wp = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", "") as string;
                        if (!string.IsNullOrEmpty(wp) && File.Exists(wp)) wall = Image.FromFile(wp);
                    }
                    catch { }
                    using (Bitmap b = d.Snapshot(hover, wall)) b.Save(args[1], ImageFormat.Png);
                    return 0;
                }
                catch (Exception ex) { Log("snapshot: " + ex); return 1; }
            }

            bool created;
            mutex = new Mutex(true, "DeskDock.SingleInstance", out created);
            if (!created) return 0;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("ui: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Log("fatal: " + e.ExceptionObject);
                Cleanup();
            };
            Application.ApplicationExit += delegate { Cleanup(); };

            try
            {
                Cfg = Config.Load();
                Cfg.ApplyAutoStart();
                if (Cfg.HideTaskbar) Taskbar.Hide();
                Dock = new DockWindow(Cfg);
                Docks.Add(Dock);
                Dock.FormClosed += delegate { Cleanup(); };
                ApplyMenuBar();
                SyncDocks();   // the other displays' docks

                // The app grid: list the apps and their icons in the background so the first opening is instant.
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) AppCatalog.IconPx = (int)Math.Round(68 * g.DpiX / 96f);
                AppCatalog.Refresh();
                StartData.Refresh();
                WinKey.Enabled = Cfg.WinKeyOpensApps;
                WinKey.Start(delegate
                {
                    if (Dock != null && Dock.IsHandleCreated) Dock.BeginInvoke(new MethodInvoker(ToggleStart));
                }, delegate
                {
                    if (Dock != null && Dock.IsHandleCreated) Dock.BeginInvoke(new MethodInvoker(ToggleSearch));
                });

                Application.Run(Dock);
            }
            catch (Exception ex) { Log("fatal: " + ex); }
            finally { Cleanup(); }
            GC.KeepAlive(mutex);
            return 0;
        }

        /// One menu bar per display, the primary display's first.
        public static List<MenuBarWindow> Bars = new List<MenuBarWindow>();

        /// The bar of the primary display (null when the menu bar is turned off).
        public static MenuBarWindow Bar { get { return Bars.Count > 0 ? Bars[0] : null; } }

        /// The bar of the display that holds this point, else the primary one.
        public static MenuBarWindow BarAt(Point p)
        {
            foreach (MenuBarWindow b in Bars) { if (b.ScreenBounds.Contains(p)) return b; }
            return Bar;
        }

        public static void ApplyMenuBar() { SyncBars(); }

        /// Every display's dock, the primary display's (Dock) first.
        public static List<DockWindow> Docks = new List<DockWindow>();

        /// Makes the docks match the displays: one more on each other display (if wanted), none on a display that is gone.
        public static void SyncDocks()
        {
            if (Dock == null) return;
            List<Screen> want = new List<Screen>();
            if (Cfg.DockOnAllDisplays)
            {
                foreach (Screen s in Screen.AllScreens) { if (s.DeviceName != Dock.Device) want.Add(s); }
            }
            for (int i = Docks.Count - 1; i >= 0; i--)
            {
                DockWindow d = Docks[i];
                if (d == Dock) continue;
                if (want.Exists(delegate(Screen s) { return s.DeviceName == d.Device; })) { d.Relayout(); continue; }
                d.Shutdown();
                d.Close();
                Docks.RemoveAt(i);
            }
            foreach (Screen s in want)
            {
                string dev = s.DeviceName;
                if (Docks.Exists(delegate(DockWindow d) { return d.Device == dev; })) continue;
                DockWindow nd = new DockWindow(Cfg, s, false);
                Docks.Add(nd);
                nd.Show();
            }
        }

        /// One dock changed the pinned apps (and saved them): the others reload them.
        public static void PinsChanged(DockWindow from)
        {
            foreach (DockWindow d in Docks.ToArray()) { if (d != from && d.IsHandleCreated) d.ReloadItems(); }
        }

        public static DockSettingsWindow SettingsWin;

        /// The size and magnification sliders.
        public static void ShowDockSettings()
        {
            try
            {
                if (SettingsWin == null) SettingsWin = new DockSettingsWindow();
                if (!SettingsWin.IsOpen) SettingsWin.Open();
            }
            catch (Exception ex) { Log("settings: " + ex); }
        }

        /// While a slider moves: every dock redraws at the new size, nothing else moves.
        public static void PreviewDockSizes()
        {
            foreach (DockWindow d in Docks) { if (d.IsHandleCreated) d.PreviewSizes(); }
        }

        /// For good: saved, reserved screen space and glass follow.
        public static void CommitDockSizes()
        {
            Cfg.Save();
            foreach (DockWindow d in Docks) d.ApplySizes();
            if (Dock != null) Dock.BuildBackdrop();
            foreach (DockWindow d in Docks) { if (d.IsHandleCreated) d.Render(); }
        }

        public static void SetShowcase(bool on)
        {
            foreach (DockWindow d in Docks) d.Showcase = on;
        }

        public static bool AnyDockFullscreen()
        {
            return Docks.Exists(delegate(DockWindow d) { return d.IsFullscreen; });
        }

        /// Makes the bars match the displays: a bar for each one, none for a display that is gone.
        public static void SyncBars()
        {
            List<Screen> want = new List<Screen>();
            if (Cfg.MenuBar)
            {
                want.Add(Screen.PrimaryScreen);
                foreach (Screen s in Screen.AllScreens) { if (!s.Primary) want.Add(s); }
            }
            for (int i = Bars.Count - 1; i >= 0; i--)
            {
                MenuBarWindow b = Bars[i];
                if (want.Exists(delegate(Screen s) { return s.DeviceName == b.Device; })) { b.Relayout(); continue; }
                b.Shutdown();
                b.Close();
                Bars.RemoveAt(i);
            }
            foreach (Screen s in want)
            {
                string dev = s.DeviceName;
                if (Bars.Exists(delegate(MenuBarWindow b) { return b.Device == dev; })) continue;
                MenuBarWindow nb = new MenuBarWindow(Cfg, s);
                Bars.Add(nb);
                nb.Show();
            }
            Bars.Sort(delegate(MenuBarWindow a, MenuBarWindow b) { return (b.IsPrimary ? 1 : 0) - (a.IsPrimary ? 1 : 0); });
        }

        /// A display was added, removed or changed: bars first, then the dock and the glass behind them.
        public static void OnDisplayChange()
        {
            if (SessionEnding) return;
            SyncBars();
            SyncDocks();
            if (Dock != null) Dock.Relayout();   // the primary dock also rebuilds the glass for every bar and dock
        }

        public static void RenderBars()
        {
            foreach (MenuBarWindow b in Bars) b.Render();
        }

        public static LauncherWindow Launcher;
        public static bool LauncherOpen { get { return Launcher != null && Launcher.IsOpen; } }

        public static void ToggleLauncher()
        {
            try
            {
                if (StartMenu != null && StartMenu.IsOpen) StartMenu.ClosePanel();
                if (SearchWin != null && SearchWin.IsOpen) SearchWin.CloseSearch();
                if (Launcher == null) Launcher = new LauncherWindow();
                if (Launcher.IsOpen) Launcher.CloseLauncher(); else Launcher.Open();
            }
            catch (Exception ex) { Log("launcher: " + ex); }
        }

        public static SearchWindow SearchWin;

        /// The search bar: the dock's Search icon, the menu bar's magnifier, Win+S.
        public static void ToggleSearch()
        {
            try
            {
                if (StartMenu != null && StartMenu.IsOpen) StartMenu.ClosePanel();
                if (LauncherOpen) Launcher.CloseLauncher();
                if (SearchWin == null) SearchWin = new SearchWindow();
                if (SearchWin.IsOpen) SearchWin.CloseSearch(); else SearchWin.Open();
            }
            catch (Exception ex) { Log("search: " + ex); }
        }

        public static StartPanel StartMenu;

        /// The Windows key: the Start panel on the display the pointer is on.
        public static void ToggleStart() { ToggleStartFrom(null); }

        /// The Start panel under a menu bar's top-left button (from: that bar; null: the pointer's display).
        public static void ToggleStartFrom(MenuBarWindow from)
        {
            try
            {
                if (SearchWin != null && SearchWin.IsOpen) { SearchWin.CloseSearch(); return; }
                if (LauncherOpen) { Launcher.CloseLauncher(); return; }
                if (StartMenu == null) StartMenu = new StartPanel();
                if (from == null) from = BarAt(Cursor.Position);
                if (StartMenu.IsOpen)
                {
                    bool same = StartMenu.OwnerBar == from;
                    StartMenu.ClosePanel();
                    if (same) return;   // a click on the other display's button moves the panel there
                }
                StartMenu.Open(from);
            }
            catch (Exception ex) { Log("start: " + ex); }
        }

        /// Puts the dock and the menu bar above every other always-on-top window.
        public static void RaiseBars()
        {
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            // HWND_TOP (0): to the front of the always-on-top group they already belong to.
            foreach (DockWindow d in Docks) { if (d.IsHandleCreated) Native.SetWindowPos(d.Handle, IntPtr.Zero, 0, 0, 0, 0, flags); }
            foreach (MenuBarWindow b in Bars) { if (b.IsHandleCreated) Native.SetWindowPos(b.Handle, IntPtr.Zero, 0, 0, 0, 0, flags); }
        }

        /// Explorer was restarted: its new taskbar is visible again and our reserved space is gone.
        public static void OnExplorerRestart()
        {
            if (SessionEnding) return;
            if (Cfg.HideTaskbar) Taskbar.Hide();
            if (Dock != null) Dock.HookTaskbar();   // a restarted Explorer is a new process
            foreach (DockWindow d in Docks) d.RegisterAppBar();
            foreach (MenuBarWindow b in Bars) b.RegisterAppBar();
        }

        public static void Quit()
        {
            if (Dock != null) Dock.Close();
            else Application.Exit();
        }

        static void Cleanup()
        {
            if (cleaned) return;
            cleaned = true;
            try { WinKey.Stop(); } catch { }
            foreach (MenuBarWindow b in Bars) { try { b.Shutdown(); } catch { } }
            foreach (DockWindow d in Docks) { try { d.Shutdown(); } catch { } }
            try { if (Taskbar.Hidden) Taskbar.Restore(); } catch (Exception ex) { Log("restore: " + ex.Message); }
        }

        public static void Log(string text)
        {
            try { File.AppendAllText(Path.Combine(Dir, "error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\r\n"); }
            catch { }
        }
    }
}
