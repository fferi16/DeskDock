using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DeskDock
{
    class WinInfo
    {
        public IntPtr H;
        public string Key;      // identity an app's windows share: "aumid:<id>" or the lower-case exe path
        public string Exe;
        public string Aumid;
    }

    /// Lists the windows the Windows taskbar would show, top-most first, and says which app each belongs to.
    static class Tracker
    {
        static Dictionary<IntPtr, WinInfo> cache = new Dictionary<IntPtr, WinInfo>();
        static uint ownPid = (uint)Process.GetCurrentProcess().Id;
        static HashSet<string> skipClasses = new HashSet<string>(new string[] {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
            "ApplicationManager_DesktopShellWindow", "TopLevelWindowForOverflowXamlIsland" });

        public static List<WinInfo> Enumerate()
        {
            List<IntPtr> all = new List<IntPtr>();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l) { all.Add(h); return true; }, IntPtr.Zero);

            List<WinInfo> result = new List<WinInfo>();
            HashSet<IntPtr> alive = new HashSet<IntPtr>();
            foreach (IntPtr h in all)
            {
                if (!IsTaskWindow(h)) continue;
                WinInfo wi;
                if (!cache.TryGetValue(h, out wi))
                {
                    wi = Identify(h);
                    if (wi == null) continue;
                    cache[h] = wi;
                }
                alive.Add(h);
                result.Add(wi);
            }
            if (cache.Count > alive.Count)
            {
                List<IntPtr> dead = new List<IntPtr>();
                foreach (IntPtr h in cache.Keys) { if (!alive.Contains(h)) dead.Add(h); }
                foreach (IntPtr h in dead) cache.Remove(h);
            }
            return result;
        }

        static bool IsTaskWindow(IntPtr h)
        {
            if (!Native.IsWindowVisible(h)) return false;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
            bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
            if (!appWindow && Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
            if (!appWindow && (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            int cloaked;
            if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return false;
            if (Native.GetWindowTextLength(h) == 0) return false;
            if (skipClasses.Contains(Native.ClassName(h))) return false;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            return pid != ownPid;
        }

        static WinInfo Identify(IntPtr h)
        {
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            WinInfo wi = new WinInfo();
            wi.H = h;

            if (Native.ClassName(h) == "ApplicationFrameWindow")
            {
                // A UWP app lives in another process; its frame carries the app's id.
                wi.Aumid = ShellUtil.WindowAumid(h);
                if (wi.Aumid == null)
                {
                    uint framePid = pid, childPid = 0;
                    Native.EnumChildWindows(h, delegate(IntPtr c, IntPtr l)
                    {
                        uint p;
                        Native.GetWindowThreadProcessId(c, out p);
                        if (p != framePid) { childPid = p; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (childPid == 0) return null;   // not ready yet: try again at the next poll
                    string exe2, aumid2;
                    ShellUtil.ProcessInfo(childPid, out exe2, out aumid2);
                    wi.Exe = exe2; wi.Aumid = aumid2;
                }
            }
            else
            {
                string exe, aumid;
                ShellUtil.ProcessInfo(pid, out exe, out aumid);
                wi.Exe = exe; wi.Aumid = aumid;
            }

            if (wi.Aumid != null) wi.Key = "aumid:" + wi.Aumid.ToLowerInvariant();
            else if (wi.Exe != null) wi.Key = wi.Exe.ToLowerInvariant();
            else wi.Key = "pid:" + pid;
            return wi;
        }
    }
}
