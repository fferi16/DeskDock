using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskDock
{
    /// Frosted glass, made by hand: Windows' own blur switches do not work for a rounded,
    /// never-active window, so DeskDock keeps softened copies of the two strips of desktop that lie
    /// behind the dock and the menu bar. Both strips are reserved screen space, so nearly always
    /// the wallpaper is what is really behind them.
    static class Backdrop
    {
        public static int BottomH, TopH;
        public static int Version;
        static Dictionary<string, Bitmap> tops = new Dictionary<string, Bitmap>();      // per display, behind its menu bar
        static Dictionary<string, Bitmap> bottoms = new Dictionary<string, Bitmap>();   // per display, behind its dock

        /// The softened strip behind the dock of the display with these bounds (null if none yet).
        public static Bitmap BottomFor(Rectangle screen)
        {
            Bitmap b;
            return bottoms.TryGetValue(ScreenKey(screen), out b) ? b : null;
        }

        static string ScreenKey(Rectangle r) { return r.X + "," + r.Y + "," + r.Width + "," + r.Height; }

        /// The softened strip behind the menu bar of the display with these bounds (null if none yet).
        public static Bitmap TopFor(Rectangle screen)
        {
            Bitmap b;
            return tops.TryGetValue(ScreenKey(screen), out b) ? b : null;
        }
        static string lastKey = null;

        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        public static string WallpaperPath()
        {
            if (App.Demo) return App.DemoWallpaper;
            try { return Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", "") as string ?? ""; }
            catch { return ""; }
        }

        static string Key()
        {
            string wp = WallpaperPath();
            long ticks = 0;
            try { if (wp != "" && File.Exists(wp)) ticks = File.GetLastWriteTimeUtc(wp).Ticks; } catch { }
            object color = null;
            try { color = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Colors", "Background", ""); } catch { }
            return wp + "|" + ticks + "|" + color;
        }

        /// True once each time the wallpaper has changed since the last call.
        public static bool Changed()
        {
            string k = Key();
            if (k == lastKey) return false;
            bool first = lastKey == null;
            lastKey = k;
            return !first;
        }

        /// Every display gets a top strip for its menu bar and a bottom strip for its dock.
        public static void Build(Rectangle primary, int bottomH, int topH)
        {
            if (lastKey == null) lastKey = Key();
            Rectangle origin;
            Bitmap all = null;
            try { all = CaptureDesktop(out origin); }
            catch (Exception ex) { App.Log("backdrop: " + ex.Message); origin = Rectangle.Empty; }

            Dictionary<string, Bitmap> t = new Dictionary<string, Bitmap>(), b = new Dictionary<string, Bitmap>();
            foreach (Screen s in Screen.AllScreens)
            {
                Bitmap desk = null;
                try { desk = Crop(all, origin, s.Bounds) ?? FromWallpaperFile(s.Bounds); }
                catch (Exception ex) { App.Log("backdrop: " + ex.Message); }
                if (desk == null) continue;
                try
                {
                    // Each strip is softened on its own, so the desktop icons just outside it never bleed in.
                    t[ScreenKey(s.Bounds)] = Soften(desk, new Rectangle(0, 0, desk.Width, Math.Min(topH, desk.Height)));
                    b[ScreenKey(s.Bounds)] = Soften(desk, new Rectangle(0, desk.Height - bottomH, desk.Width, bottomH));
                }
                catch (Exception ex) { App.Log("backdrop: " + ex.Message); }
                desk.Dispose();
            }
            if (all != null) all.Dispose();

            Dictionary<string, Bitmap> ot = tops, ob = bottoms;
            tops = t; bottoms = b; BottomH = bottomH; TopH = topH;
            Version++;
            foreach (Bitmap x in ot.Values) x.Dispose();
            foreach (Bitmap x in ob.Values) x.Dispose();
        }

        /// Shrink the strip a lot, then stretch it back: a wide, smooth blur for almost no work.
        static Bitmap Soften(Bitmap desk, Rectangle src)
        {
            int sw = Math.Max(16, src.Width / 14), sh = Math.Max(2, src.Height / 14);
            Bitmap strip = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
            using (Bitmap small = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb))
            using (ImageAttributes wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                using (Graphics sg = Graphics.FromImage(small))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.DrawImage(desk, new Rectangle(0, 0, sw, sh), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
                }
                ColorMatrix cm = new ColorMatrix();
                cm.Matrix33 = 0.9f;   // a little see-through, so a window parked behind the glass still shows faintly
                wrap.SetColorMatrix(cm);
                using (Graphics g = Graphics.FromImage(strip))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new Rectangle(0, 0, src.Width, src.Height), 0, 0, sw, sh, GraphicsUnit.Pixel, wrap);
                }
            }
            return strip;
        }

        /// The desktop exactly as Windows draws it (any fit mode, slideshow, Spotlight), even when windows cover it.
        /// One picture of the whole desktop (all displays); origin says where it sits on the screen.
        static Bitmap CaptureDesktop(out Rectangle origin)
        {
            origin = Rectangle.Empty;
            if (App.Demo) return null;   // README pictures use the made-up wallpaper, not the real desktop
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return null;
            RECT r;
            if (!Native.GetWindowRect(progman, out r)) return null;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 0 || h <= 0) return null;
            Bitmap all = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            bool ok;
            using (Graphics g = Graphics.FromImage(all))
            {
                IntPtr hdc = g.GetHdc();
                ok = PrintWindow(progman, hdc, 2);   // PW_RENDERFULLCONTENT
                g.ReleaseHdc(hdc);
            }
            if (!ok) { all.Dispose(); return null; }
            origin = new Rectangle(r.Left, r.Top, w, h);
            return all;
        }

        /// The part of the desktop picture that one display shows (null if it is missing or blank).
        static Bitmap Crop(Bitmap all, Rectangle origin, Rectangle screen)
        {
            if (all == null) return null;
            Rectangle crop = Rectangle.Intersect(new Rectangle(screen.Left - origin.Left, screen.Top - origin.Top, screen.Width, screen.Height), new Rectangle(0, 0, all.Width, all.Height));
            if (crop.Width < screen.Width / 2 || crop.Height < screen.Height / 2) return null;
            Bitmap part = all.Clone(crop, PixelFormat.Format32bppRgb);
            if (LooksBlank(part)) { part.Dispose(); return null; }
            return part;
        }

        static bool LooksBlank(Bitmap b)
        {
            int lit = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    Color c = b.GetPixel((b.Width - 1) * x / 7, (b.Height - 1) * y / 7);
                    if (c.R + c.G + c.B > 24) lit++;
                }
            }
            return lit < 3;
        }

        static Bitmap FromWallpaperFile(Rectangle screen)
        {
            string wp = WallpaperPath();
            if (wp == "" || !File.Exists(wp)) return null;
            using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(wp)))
            using (Image img = Image.FromStream(ms))
            {
                Bitmap b = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppRgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    float sc = Math.Max(screen.Width / (float)img.Width, screen.Height / (float)img.Height);
                    float w = img.Width * sc, h = img.Height * sc;
                    g.DrawImage(img, (screen.Width - w) / 2, (screen.Height - h) / 2, w, h);
                }
                return b;
            }
        }
    }
}
