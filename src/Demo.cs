using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace DeskDock
{
    /// Draws the pictures for the README with nothing personal on them: a made-up wallpaper,
    /// only apps that ship with Windows (under their English names), sample files, no user name.
    ///   DeskDock.exe --readme-shots docs
    static class DemoData
    {
        // the app's name inside shell:AppsFolder, its English name
        static readonly string[][] Apps = new string[][] {
            new string[] { "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Calculator" },
            new string[] { "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad" },
            new string[] { "Microsoft.Paint_8wekyb3d8bbwe!App", "Paint" },
            new string[] { "Microsoft.Windows.Photos_8wekyb3d8bbwe!App", "Photos" },
            new string[] { "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "Terminal" },
            new string[] { "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "Settings" },
            new string[] { "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "Snipping Tool" },
            new string[] { "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App", "Clock" },
            new string[] { "Microsoft.WindowsCamera_8wekyb3d8bbwe!App", "Camera" },
            new string[] { "Microsoft.BingWeather_8wekyb3d8bbwe!App", "Weather" },
            new string[] { "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App", "Sticky Notes" },
            new string[] { "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player" },
            new string[] { "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App", "Sound Recorder" },
            new string[] { "Microsoft.WindowsStore_8wekyb3d8bbwe!App", "Microsoft Store" },
            new string[] { "MSEdge", "Microsoft Edge" },
            new string[] { "Microsoft.Windows.Explorer", "File Explorer" },
            new string[] { "Microsoft.Todos_8wekyb3d8bbwe!App", "Microsoft To Do" },
            new string[] { "Microsoft.Windows.ControlPanel", "Control Panel" },
            new string[] { "Microsoft.YourPhone_8wekyb3d8bbwe!App", "Phone Link" },
            new string[] { "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App", "Game Bar" },
            new string[] { "MicrosoftCorporationII.QuickAssist_8wekyb3d8bbwe!App", "Quick Assist" },
            new string[] { "Clipchamp.Clipchamp_yxz26nhyzhsrt!App", "Clipchamp" },
            new string[] { "Microsoft.SecHealthUI_8wekyb3d8bbwe!SecHealthUI", "Windows Security" },
            new string[] { "Microsoft.Windows.RemoteDesktop", "Remote Desktop Connection" },
            new string[] { "Microsoft.Windows.Shell.RunDialog", "Run" },
            new string[] { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\cmd.exe", "Command Prompt" },
            new string[] { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\charmap.exe", "Character Map" },
            new string[] { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\magnify.exe", "Magnifier" },
        };

        // name, the folder shown beside it, is it a folder
        static readonly string[][] Files = new string[][] {
            new string[] { "Paris trip notes.txt", "Documents", "" },
            new string[] { "Party invitation.png", "Pictures", "" },
            new string[] { "Packing list.txt", "Documents", "" },
            new string[] { "Paintings", "Pictures", "folder" },
            new string[] { "Meeting minutes.txt", "Documents", "" },
        };

        static string fileDir = "";

        public static string EnglishName(string appPath)
        {
            foreach (string[] a in Apps) { if (string.Equals(a[0], appPath, StringComparison.OrdinalIgnoreCase)) return a[1]; }
            return null;
        }

        /// The first few apps of the list, as dock pins.
        public static List<string> Pins()
        {
            List<string> pins = new List<string>();
            for (int i = 0; i < 6; i++) pins.Add(ShellUtil.AppsFolder + Apps[i][0]);
            return pins;
        }

        public static List<AppEntry> Filter(List<AppEntry> all)
        {
            List<AppEntry> kept = new List<AppEntry>();
            foreach (AppEntry a in all)
            {
                string name = EnglishName(a.Path);
                if (name == null) continue;
                a.Name = name;
                kept.Add(a);
            }
            return kept;
        }

        public static List<AppEntry> Frequent(List<AppEntry> apps)
        {
            List<AppEntry> list = new List<AppEntry>();
            foreach (string[] want in Apps)
            {
                foreach (AppEntry a in apps) { if (string.Equals(a.Path, want[0], StringComparison.OrdinalIgnoreCase)) { list.Add(a); break; } }
                if (list.Count == 10) break;
            }
            return list;
        }

        static void PrepareFiles()
        {
            fileDir = Path.Combine(Path.GetTempPath(), "deskdock-demo");
            Directory.CreateDirectory(fileDir);
            foreach (string[] f in Files)
            {
                string p = Path.Combine(fileDir, f[0]);
                if (f[2] == "folder") Directory.CreateDirectory(p);
                else if (!File.Exists(p)) File.WriteAllText(p, "");
            }
        }

        public static List<RecentFile> Recent()
        {
            List<RecentFile> list = new List<RecentFile>();
            foreach (string[] f in Files)
            {
                if (f[2] == "folder") continue;
                RecentFile r = new RecentFile();
                r.Name = f[0]; r.Folder = f[1]; r.Path = Path.Combine(fileDir, f[0]);
                r.Icon = ShellUtil.GetIcon(r.Path, 64);
                list.Add(r);
            }
            return list;
        }

        public static List<SearchHit> FileHits(string query, int max)
        {
            List<SearchHit> hits = new List<SearchHit>();
            foreach (string[] f in Files)
            {
                if (hits.Count >= max || f[0].IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                SearchHit h = new SearchHit();
                h.Kind = f[2] == "folder" ? "folder" : "file";
                h.Title = f[0]; h.Subtitle = "~\\" + f[1];
                h.Target = Path.Combine(fileDir, f[0]);
                h.Icon = ShellUtil.GetIcon(h.Target, 48);
                hits.Add(h);
            }
            return hits;
        }

        // ------------------------------------------------------------ the pictures

        static void Paste(Graphics g, Bitmap bmp, int x, int y, float radius)
        {
            // a soft shadow, then the window with rounded corners
            for (int k = 14; k >= 1; k--)
            {
                using (GraphicsPath sp = Gfx.Rounded(new RectangleF(x - k, y - k + 6, bmp.Width + 2 * k, bmp.Height + 2 * k), radius + k))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(5, 0, 0, 0))) g.FillPath(sb, sp);
            }
            using (GraphicsPath clip = Gfx.Rounded(new RectangleF(x, y, bmp.Width, bmp.Height), radius))
            using (TextureBrush tb = new TextureBrush(bmp, WrapMode.Clamp))
            {
                tb.TranslateTransform(x, y);
                g.FillPath(tb, clip);
            }
        }

        static void Save(Bitmap full, string file, int width)
        {
            int h = full.Height * width / full.Width;
            using (Bitmap small = new Bitmap(width, h, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(full, new Rectangle(0, 0, width, h), 0, 0, full.Width, full.Height, GraphicsUnit.Pixel);
                }
                small.Save(file, ImageFormat.Png);
            }
        }

        public static void MakeAll(string dir)
        {
            Directory.CreateDirectory(dir);
            App.Demo = true;
            App.ReadOnly = true;
            L.Hungarian = false;
            Rectangle scr = Screen.PrimaryScreen.Bounds;
            float scale;
            using (Graphics g0 = Graphics.FromHwnd(IntPtr.Zero)) scale = g0.DpiX / 96f;
            PrepareFiles();
            App.DemoWallpaper = Path.Combine(fileDir, "wallpaper.png");
            using (Bitmap w = Gfx.DemoWallpaper(scr.Width, scr.Height)) w.Save(App.DemoWallpaper, ImageFormat.Png);

            Config cfg = new Config();
            cfg.PinsImported = true;
            cfg.Pins = Pins();
            App.Cfg = cfg;

            using (Bitmap wall = new Bitmap(App.DemoWallpaper))
            {
                DockWindow dock = new DockWindow(cfg);
                dock.DemoRunning();
                MenuBarWindow bar = new MenuBarWindow(cfg);
                int radius = (int)(10 * scale);

                // 1. the whole desktop: menu bar, dock with the pointer on an icon, the search bar with results
                using (Bitmap dockHover = dock.Snapshot(4, null))
                using (Bitmap barPic = bar.SnapshotBar("File Explorer"))
                using (Bitmap search = new SearchWindow().Preview("pa"))
                using (Bitmap full = new Bitmap(scr.Width, scr.Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(full))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawImage(wall, 0, 0, scr.Width, scr.Height);
                        g.DrawImage(dockHover, 0, scr.Height - dockHover.Height, dockHover.Width, dockHover.Height);
                        g.DrawImage(barPic, 0, 0, barPic.Width, barPic.Height);
                        Paste(g, search, (scr.Width - search.Width) / 2, (int)(scr.Height * 0.17), radius);
                    }
                    Save(full, Path.Combine(dir, "overview.png"), 1600);
                }

                // 2. the Start panel under the menu bar's corner
                using (Bitmap barPic = bar.SnapshotBar("File Explorer"))
                using (Bitmap start = new StartPanel().Preview(""))
                {
                    int w = start.Width + (int)(90 * scale), h = barPic.Height + start.Height + (int)(60 * scale);
                    using (Bitmap pic = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                    {
                        using (Graphics g = Graphics.FromImage(pic))
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.DrawImage(wall, 0, 0, scr.Width, scr.Height);
                            g.DrawImage(barPic, 0, 0, barPic.Width, barPic.Height);
                            Paste(g, start, (int)(8 * scale), barPic.Height + (int)(6 * scale), radius);
                        }
                        Save(pic, Path.Combine(dir, "start.png"), w * 4 / 5);
                    }
                }

                // 3. the app grid, with the bar and the dock on top of it as on screen
                using (Bitmap dockRest = dock.Snapshot(-1, null))
                using (Bitmap barPic = bar.SnapshotBar("File Explorer"))
                using (Bitmap grid = new LauncherWindow().Preview(""))
                {
                    using (Graphics g = Graphics.FromImage(grid))
                    {
                        g.DrawImage(dockRest, 0, scr.Height - dockRest.Height, dockRest.Width, dockRest.Height);
                        g.DrawImage(barPic, 0, 0, barPic.Width, barPic.Height);
                    }
                    Save(grid, Path.Combine(dir, "apps.png"), 1600);
                }
            }
        }
    }
}
