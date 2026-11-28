using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskDock
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint mask, out uint attribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int order);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
        [PreserveSig] int GetIDList(out IntPtr ppidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLinkObject { }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPVARIANT
    {
        public ushort vt, r1, r2, r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    /// Icons, names and shortcut targets, all through the Windows shell.
    static class ShellUtil
    {
        public const string AppsFolder = "shell:AppsFolder\\";
        public static bool NoTrim;   // diagnostics only

        public static Bitmap GetIcon(string parsingName, int size)
        {
            object o = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                int hr = Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out o);
                if (hr != 0 || o == null) return null;
                IShellItemImageFactory f = (IShellItemImageFactory)o;
                hr = f.GetImage(new SIZE(size, size), 0x104, out hbm);   // SIIGBF_ICONONLY | SIIGBF_SCALEUP: no framed small icons
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                Bitmap raw = FromHBitmap(hbm);
                return NoTrim ? raw : TrimPadding(raw);
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
                if (o != null) Marshal.ReleaseComObject(o);
            }
        }

        static Bitmap FromHBitmap(IntPtr hbm)
        {
            BITMAP bm = new BITMAP();
            Native.GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref bm);
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            byte[] px = new byte[w * h * 4];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            Native.GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0);
            Native.ReleaseDC(IntPtr.Zero, dc);

            bool anyAlpha = false;
            for (int i = 3; i < px.Length; i += 4) { if (px[i] != 0) { anyAlpha = true; break; } }
            if (!anyAlpha) { for (int i = 3; i < px.Length; i += 4) px[i] = 255; }

            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }

        /// Small icons come back centred (or cornered) on a large empty canvas: crop to the drawn part.
        static Bitmap TrimPadding(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            byte[] px = new byte[w * h * 4];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            b.UnlockBits(d);
            // Windows draws icons that have no large version small, inside a faint frame at the very edge: skip that ring.
            int ring = Math.Max(2, w / 32);
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = ring; y < h - ring; y++)
            {
                int row = y * w * 4;
                for (int x = ring; x < w - ring; x++)
                {
                    if (px[row + x * 4 + 3] > 10)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < 0) return b;
            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            int side = Math.Max(bw, bh);
            if (side >= w * 0.62) return b;
            Bitmap c = new Bitmap(side, side, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(c))
            {
                g.DrawImage(b, new Rectangle((side - bw) / 2, (side - bh) / 2, bw, bh), new Rectangle(minX, minY, bw, bh), GraphicsUnit.Pixel);
            }
            b.Dispose();
            return c;
        }

        public static Bitmap Resize(Bitmap src, int size)
        {
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                }
            }
            return b;
        }

        public static string GetDisplayName(string parsingName)
        {
            object o = null;
            try
            {
                Guid iid = typeof(IShellItem).GUID;
                if (Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out o) != 0 || o == null) return null;
                IntPtr p;
                if (((IShellItem)o).GetDisplayName(0, out p) != 0 || p == IntPtr.Zero) return null;
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            catch { return null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        public static string ResolveLink(string lnk)
        {
            object o = null;
            try
            {
                o = new ShellLinkObject();
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(lnk, 0);
                StringBuilder sb = new StringBuilder(1024);
                ((IShellLinkW)o).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.ToString();
            }
            catch { return ""; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        public static string ExeName(string exe)
        {
            try
            {
                string d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrEmpty(d) && d.Trim().Length > 0) return d.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }

        /// Full image path and, for packaged apps, the AppUserModelID of a process.
        public static void ProcessInfo(uint pid, out string exe, out string aumid)
        {
            exe = null; aumid = null;
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (hp == IntPtr.Zero) return;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (Native.QueryFullProcessImageName(hp, 0, sb, ref len)) exe = sb.ToString();
                StringBuilder ab = new StringBuilder(512);
                uint alen = (uint)ab.Capacity;
                if (Native.GetApplicationUserModelId(hp, ref alen, ab) == 0 && ab.Length > 0) aumid = ab.ToString();
            }
            finally { Native.CloseHandle(hp); }
        }

        /// The AppUserModelID a window carries explicitly (UWP frames always do).
        public static string WindowAumid(IntPtr hwnd)
        {
            object o = null;
            try
            {
                Guid iid = typeof(IPropertyStore).GUID;
                if (Native.SHGetPropertyStoreForWindow(hwnd, ref iid, out o) != 0 || o == null) return null;
                PROPERTYKEY key = new PROPERTYKEY();
                key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                key.pid = 5;
                PROPVARIANT pv;
                if (((IPropertyStore)o).GetValue(ref key, out pv) != 0) return null;
                string s = pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null;   // VT_LPWSTR
                Native.PropVariantClear(ref pv);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        public static bool RecycleBinHasItems()
        {
            SHQUERYRBINFO info = new SHQUERYRBINFO();
            info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
            if (Native.SHQueryRecycleBin(null, ref info) != 0) return false;
            return info.i64NumItems > 0;
        }
    }

    /// Drawing helpers and the few images DeskDock draws itself.
    static class Gfx
    {
        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// The "Apps" tile: a soft grey tile with a 3x3 grid of coloured dots.
        public static Bitmap AppsTile(int s)
        {
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float m = s * 0.07f;
                RectangleF r = new RectangleF(m, m, s - 2 * m, s - 2 * m);
                using (GraphicsPath p = Rounded(r, s * 0.21f))
                using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(255, 244, 246, 250), Color.FromArgb(255, 188, 194, 206), 90f))
                {
                    g.FillPath(br, p);
                    using (Pen pen = new Pen(Color.FromArgb(60, 0, 0, 0), s * 0.006f)) g.DrawPath(pen, p);
                }
                Color[] cols = new Color[] {
                    Color.FromArgb(255, 255, 95, 86), Color.FromArgb(255, 255, 159, 10), Color.FromArgb(255, 255, 204, 0),
                    Color.FromArgb(255, 52, 199, 89), Color.FromArgb(255, 48, 176, 199), Color.FromArgb(255, 10, 132, 255),
                    Color.FromArgb(255, 94, 92, 230), Color.FromArgb(255, 191, 90, 242), Color.FromArgb(255, 255, 55, 95) };
                float cell = s * 0.17f, space = s * 0.065f;
                float start = (s - 3 * cell - 2 * space) / 2f;
                for (int i = 0; i < 9; i++)
                {
                    RectangleF c = new RectangleF(start + (i % 3) * (cell + space), start + (i / 3) * (cell + space), cell, cell);
                    using (GraphicsPath p = Rounded(c, cell * 0.3f))
                    using (SolidBrush br = new SolidBrush(cols[i])) g.FillPath(br, p);
                }
            }
            return b;
        }

        /// The "Search" tile: a blue tile with a white magnifying glass.
        public static Bitmap SearchTile(int s)
        {
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float m = s * 0.07f;
                RectangleF r = new RectangleF(m, m, s - 2 * m, s - 2 * m);
                using (GraphicsPath p = Rounded(r, s * 0.21f))
                using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(255, 84, 170, 255), Color.FromArgb(255, 18, 100, 226), 90f))
                {
                    g.FillPath(br, p);
                    using (Pen pen = new Pen(Color.FromArgb(50, 0, 0, 0), s * 0.006f)) g.DrawPath(pen, p);
                }
                using (Pen pen = new Pen(Color.White, s * 0.075f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    float d = s * 0.34f, cx = s * 0.45f, cy = s * 0.45f;
                    g.DrawEllipse(pen, cx - d / 2, cy - d / 2, d, d);
                    float k = d / 2 * 0.7071f;
                    g.DrawLine(pen, cx + k + s * 0.03f, cy + k + s * 0.03f, s * 0.72f, s * 0.72f);
                }
            }
            return b;
        }

        /// A made-up wallpaper for the README pictures: a colour sweep with a few soft glows.
        public static Bitmap DemoWallpaper(int w, int h)
        {
            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.Black, Color.White, 52f))
                {
                    ColorBlend cb = new ColorBlend();
                    cb.Colors = new Color[] { Color.FromArgb(20, 30, 78), Color.FromArgb(52, 84, 170), Color.FromArgb(140, 108, 196), Color.FromArgb(238, 138, 118), Color.FromArgb(250, 198, 136) };
                    cb.Positions = new float[] { 0f, 0.30f, 0.56f, 0.82f, 1f };
                    br.InterpolationColors = cb;
                    g.FillRectangle(br, 0, 0, w, h);
                }
                Glow(g, w * 0.18, h * 0.30, w * 0.50, Color.FromArgb(120, 70, 150, 255));
                Glow(g, w * 0.82, h * 0.22, w * 0.42, Color.FromArgb(110, 255, 176, 140));
                Glow(g, w * 0.62, h * 0.95, w * 0.55, Color.FromArgb(120, 255, 110, 160));
                Glow(g, w * 0.08, h * 0.98, w * 0.40, Color.FromArgb(100, 50, 200, 214));
            }
            return b;
        }

        static void Glow(Graphics g, double cx, double cy, double r, Color c)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse((float)(cx - r), (float)(cy - r), (float)(2 * r), (float)(2 * r));
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = c;
                    b.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    g.FillPath(b, p);
                }
            }
        }

        public static Bitmap Placeholder(int s)
        {
            Bitmap b = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float m = s * 0.08f;
                using (GraphicsPath p = Rounded(new RectangleF(m, m, s - 2 * m, s - 2 * m), s * 0.2f))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(255, 150, 156, 168))) g.FillPath(br, p);
            }
            return b;
        }
    }
}
