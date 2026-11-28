using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskDock
{
    /// Frosted glass, made by hand: Windows' own blur switches do not work for a rounded,
    /// never-active window, so DeskDock keeps softened copies of the two strips of desktop that lie
    /// behind the dock and the menu bar. Both strips are reserved screen space, so nearly always
    /// the wallpaper is what is really behind them.
    static class Backdrop
    {
        public static Bitmap Bottom, Top;   // softened strips, as wide as the screen
        public static int BottomH, TopH;
        public static int Version;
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

        public static void Build(Rectangle screen, int bottomH, int topH)
        {
            if (lastKey == null) lastKey = Key();
            Bitmap desk = null;
            try { desk = CaptureDesktop(screen) ?? FromWallpaperFile(screen); }
            catch (Exception ex) { App.Log("backdrop: " + ex.Message); }
            Bitmap b = null, t = null;
            if (desk != null)
            {
                try
                {
                    // Each strip is softened on its own, so the desktop icons just outside it never bleed in.
                    b = Soften(desk, new Rectangle(0, desk.Height - bottomH, desk.Width, bottomH));
                    t = Soften(desk, new Rectangle(0, 0, desk.Width, topH));
                }
                catch (Exception ex) { App.Log("backdrop: " + ex.Message); }
                desk.Dispose();
            }
            Bitmap ob = Bottom, ot = Top;
            Bottom = b; Top = t; BottomH = bottomH; TopH = topH;
            Version++;
            if (ob != null) ob.Dispose();
            if (ot != null) ot.Dispose();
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
        static Bitmap CaptureDesktop(Rectangle screen)
        {
            if (App.Demo) return null;   // README pictures use the made-up wallpaper, not the real desktop
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return null;
            RECT r;
            if (!Native.GetWindowRect(progman, out r)) return null;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 0 || h <= 0) return null;
            Rectangle crop = Rectangle.Intersect(new Rectangle(screen.Left - r.Left, screen.Top - r.Top, screen.Width, screen.Height), new Rectangle(0, 0, w, h));
            if (crop.Width < screen.Width / 2 || crop.Height < screen.Height / 2) return null;
            using (Bitmap all = new Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                bool ok;
                using (Graphics g = Graphics.FromImage(all))
                {
                    IntPtr hdc = g.GetHdc();
                    ok = PrintWindow(progman, hdc, 2);   // PW_RENDERFULLCONTENT
                    g.ReleaseHdc(hdc);
                }
                if (!ok) return null;
                Bitmap part = all.Clone(crop, PixelFormat.Format32bppRgb);
                if (LooksBlank(part)) { part.Dispose(); return null; }
                return part;
            }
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
