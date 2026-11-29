using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DeskDock
{
    /// Two-language interface: Hungarian when Windows is Hungarian, English otherwise.
    static class L
    {
        public static bool Hungarian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "hu";
        public static string T(string hu, string en) { return Hungarian ? hu : en; }
    }

    /// Settings live in config.json beside the program (portable, nothing in AppData).
    public class Config
    {
        public int IconSize = 40;           // at 100 % scaling
        public bool Magnify = true;
        public double MaxScale = 1.6;
        public bool MenuBar = true;
        public bool HideTaskbar = true;
        public bool WinKeyOpensApps = true;   // a lone Windows-key tap opens the Start panel instead of Start
        public bool StartWithWindows = true;  // a shell replacement is meant to be there after every sign-in
        public bool DockOnAllDisplays = true; // a dock on every display, like the Windows taskbar
        public bool PinsImported = false;
        public string Language = "";        // "", "hu" or "en"
        public List<string> Pins = new List<string>();

        static string FilePath { get { return Path.Combine(App.Dir, "config.json"); } }

        public static Config Load()
        {
            Config c = null;
            try
            {
                if (File.Exists(FilePath))
                    c = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(FilePath, Encoding.UTF8));
            }
            catch (Exception ex) { App.Log("config load: " + ex.Message); }
            if (c == null) c = new Config();
            if (c.Pins == null) c.Pins = new List<string>();
            if (c.IconSize < DockSettingsWindow.MinSize) c.IconSize = DockSettingsWindow.MinSize;
            if (c.IconSize > DockSettingsWindow.MaxSize) c.IconSize = DockSettingsWindow.MaxSize;
            if (c.MaxScale < 1.0) c.MaxScale = 1.0;
            if (c.MaxScale > DockSettingsWindow.MaxMagnify) c.MaxScale = DockSettingsWindow.MaxMagnify;
            if (c.Language == "hu") L.Hungarian = true;
            else if (c.Language == "en") L.Hungarian = false;
            return c;
        }

        public void Save()
        {
            if (App.ReadOnly) return;
            try
            {
                string json = new JavaScriptSerializer().Serialize(this);
                File.WriteAllText(FilePath, Pretty(json), new UTF8Encoding(false));
            }
            catch (Exception ex) { App.Log("config save: " + ex.Message); }
        }

        /// One setting per line, so the file is easy to read and edit by hand.
        static string Pretty(string json)
        {
            StringBuilder sb = new StringBuilder();
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"' && (i == 0 || json[i - 1] != '\\')) inString = !inString;
                if (inString) { sb.Append(ch); continue; }
                if (ch == '{' || ch == '[') { sb.Append(ch); depth++; sb.Append("\r\n").Append(' ', depth * 2); }
                else if (ch == '}' || ch == ']') { depth--; sb.Append("\r\n").Append(' ', depth * 2).Append(ch); }
                else if (ch == ',') { sb.Append(ch).Append("\r\n").Append(' ', depth * 2); }
                else if (ch == ':') sb.Append(": ");
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        /// True when Windows will start DeskDock at sign-in.
        public static bool AutoStart
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue("DeskDock") != null;
                }
                catch { return false; }
            }
        }

        /// Makes the sign-in entry match StartWithWindows. Called at every start, so the entry
        /// follows the program if its folder is moved, and comes back if something removed it.
        public void ApplyAutoStart()
        {
            if (App.ReadOnly) return;
            try
            {
                string want = "\"" + System.Windows.Forms.Application.ExecutablePath + "\"";
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    string now = k.GetValue("DeskDock") as string;
                    if (StartWithWindows)
                    {
                        if (!string.Equals(now, want, StringComparison.OrdinalIgnoreCase)) k.SetValue("DeskDock", want);
                    }
                    else if (now != null) k.DeleteValue("DeskDock", false);
                }
            }
            catch (Exception ex) { App.Log("autostart: " + ex.Message); }
        }
    }
}
