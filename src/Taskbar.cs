using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskDock
{
    /// Hides the Windows taskbar while DeskDock runs and puts it back exactly as it was.
    /// The original state is written to taskbar.state first, so a crash never loses it.
    static class Taskbar
    {
        public static bool Hidden;
        public static bool Peeking;

        static string StateFile { get { return Path.Combine(App.Dir, "taskbar.state"); } }

        public static IntPtr Tray() { return Native.FindWindow("Shell_TrayWnd", null); }

        static List<IntPtr> All()
        {
            List<IntPtr> list = new List<IntPtr>();
            IntPtr tray = Tray();
            if (tray != IntPtr.Zero) list.Add(tray);
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        static APPBARDATA Data(IntPtr tray)
        {
            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            abd.hWnd = tray;
            return abd;
        }

        public static void Hide()
        {
            IntPtr tray = Tray();
            if (tray == IntPtr.Zero) return;
            APPBARDATA abd = Data(tray);
            int state = (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref abd).ToUInt64();
            if (!File.Exists(StateFile)) File.WriteAllText(StateFile, state.ToString());
            if ((state & Native.ABS_AUTOHIDE) == 0)
            {
                // Auto-hide gives the screen space back; the window itself is hidden below.
                abd.lParam = (IntPtr)(state | Native.ABS_AUTOHIDE);
                Native.SHAppBarMessage(Native.ABM_SETSTATE, ref abd);
            }
            foreach (IntPtr h in All()) Native.ShowWindow(h, Native.SW_HIDE);
            Hidden = true;
            Peeking = false;
        }

        /// Explorer shows the taskbar again now and then: called from the poll timer.
        public static void KeepHidden()
        {
            if (!Hidden || Peeking) return;
            foreach (IntPtr h in All()) { if (Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_HIDE); }
        }

        public static void Restore()
        {
            IntPtr tray = Tray();
            if (File.Exists(StateFile))
            {
                int state;
                if (tray != IntPtr.Zero && int.TryParse(File.ReadAllText(StateFile).Trim(), out state))
                {
                    APPBARDATA abd = Data(tray);
                    abd.lParam = (IntPtr)state;
                    Native.SHAppBarMessage(Native.ABM_SETSTATE, ref abd);
                }
                try { File.Delete(StateFile); } catch { }
            }
            foreach (IntPtr h in All()) Native.ShowWindow(h, Native.SW_SHOWNA);
            Hidden = false;
            Peeking = false;
        }

        /// Lets the real taskbar slide in for a moment (tray icons, calendar...).
        public static void BeginPeek()
        {
            if (!Hidden) return;
            Peeking = true;
            foreach (IntPtr h in All()) Native.ShowWindow(h, Native.SW_SHOWNA);
            IntPtr tray = Tray();
            if (tray != IntPtr.Zero) Native.SetForegroundWindow(tray);
        }

        public static void EndPeek()
        {
            if (!Peeking) return;
            Peeking = false;
            KeepHidden();
        }

        /// True while the auto-hidden taskbar is slid in (its window is on screen).
        public static bool IsRevealed(int screenBottom)
        {
            IntPtr tray = Tray();
            if (tray == IntPtr.Zero || !Native.IsWindowVisible(tray)) return false;
            RECT r;
            if (!Native.GetWindowRect(tray, out r)) return false;
            return r.Top < screenBottom - 12;
        }
    }

    /// Registers a window as an application desktop toolbar so maximised windows stop at it.
    static class AppBars
    {
        public static readonly uint CallbackMsg = Native.RegisterWindowMessage("DeskDock.AppBarCallback");
        public static readonly uint TaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

        static APPBARDATA Data(IntPtr hwnd)
        {
            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            abd.hWnd = hwnd;
            return abd;
        }

        public static void Register(IntPtr hwnd)
        {
            APPBARDATA abd = Data(hwnd);
            abd.uCallbackMessage = CallbackMsg;
            Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
        }

        public static void Reserve(IntPtr hwnd, uint edge, RECT rc, int thickness)
        {
            APPBARDATA abd = Data(hwnd);
            abd.uEdge = edge;
            abd.rc = rc;
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
            if (edge == Native.ABE_BOTTOM) abd.rc.Top = abd.rc.Bottom - thickness;
            else if (edge == Native.ABE_TOP) abd.rc.Bottom = abd.rc.Top + thickness;
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
        }

        public static void Unregister(IntPtr hwnd)
        {
            APPBARDATA abd = Data(hwnd);
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
        }
    }
}
