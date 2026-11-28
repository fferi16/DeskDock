using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace DeskDock
{
    /// A borderless, never-activated window with per-pixel transparency.
    /// Subclasses draw into Surface and call Present; fully transparent pixels let clicks through.
    class LayeredForm : Form
    {
        IntPtr memDc = IntPtr.Zero, dib = IntPtr.Zero, oldObj = IntPtr.Zero, bits = IntPtr.Zero;
        protected int SurfW, SurfH;
        protected Bitmap Surface;

        public LayeredForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        protected void EnsureSurface(int w, int h)
        {
            if (Surface != null && w == SurfW && h == SurfH) return;
            FreeSurface();
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            memDc = Native.CreateCompatibleDC(screenDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            dib = Native.CreateDIBSection(memDc, ref bi, 0, out bits, IntPtr.Zero, 0);
            oldObj = Native.SelectObject(memDc, dib);
            // GDI+ draws straight into the DIB's memory: no copy per frame.
            Surface = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
            SurfW = w; SurfH = h;
        }

        protected void Present(int x, int y, byte alpha)
        {
            if (!IsHandleCreated || Surface == null) return;
            POINT dst = new POINT(x, y);
            SIZE size = new SIZE(SurfW, SurfH);
            POINT src = new POINT(0, 0);
            BLENDFUNCTION bf = new BLENDFUNCTION();
            bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = alpha; bf.AlphaFormat = 1;
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, memDc, ref src, 0, ref bf, 2);
        }

        void FreeSurface()
        {
            if (Surface != null) { Surface.Dispose(); Surface = null; }
            if (memDc != IntPtr.Zero)
            {
                Native.SelectObject(memDc, oldObj);
                Native.DeleteObject(dib);
                Native.DeleteDC(memDc);
                memDc = IntPtr.Zero; dib = IntPtr.Zero;
            }
            SurfW = 0; SurfH = 0;
        }

        protected override void Dispose(bool disposing)
        {
            FreeSurface();
            base.Dispose(disposing);
        }
    }
}
