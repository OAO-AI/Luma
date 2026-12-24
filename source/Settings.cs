using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Luma
{
    public class DisplaySaved
    {
        public string Dev = "";
        public string Name = "";
        public int Brightness = 100;
        public int Contrast = 50;
        public bool HasContrast;
        public int Warmth = 0;
        /// <summary>该显示器上一次确认使用 DDC/CI 硬件亮度（用于重启后瞬时 DDC 失败时保持硬件模式，避免叠加 Gamma 二次压暗）。</summary>
        public bool DdcBright;

        public string Key { get { return Dev + "|" + Name; } }
    }

    /// <summary>
    /// Portable settings. Stored in Luma-data\settings.ini next to the exe;
    /// falls back to %APPDATA%\Luma when the exe folder is read-only.
    /// </summary>
    public class Settings
    {
        public int X = int.MinValue;
        public int Y = int.MinValue;
        public List<DisplaySaved> Displays = new List<DisplaySaved>();

        public static string DataDir { get; private set; }
        public static string FilePath { get; private set; }

        static Settings()
        {
            InitPaths();
        }

        private static void InitPaths()
        {
            string dir = null;
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                dir = Path.Combine(exeDir, "Luma-data");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch
            {
                try
                {
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Luma");
                    Directory.CreateDirectory(dir);
                }
                catch { }
            }
            if (dir == null) dir = Path.GetTempPath();
            DataDir = dir;
            FilePath = Path.Combine(dir, "settings.ini");
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                Dictionary<string, Dictionary<string, string>> sec = new Dictionary<string, Dictionary<string, string>>();
                string cur = "";
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        cur = line.Substring(1, line.Length - 2).Trim();
                        if (!sec.ContainsKey(cur)) sec[cur] = new Dictionary<string, string>();
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || cur.Length == 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    sec[cur][k] = v;
                }

                Dictionary<string, string> win;
                if (sec.TryGetValue("window", out win))
                {
                    int v;
                    if (win.ContainsKey("x") && int.TryParse(win["x"], out v)) s.X = v;
                    if (win.ContainsKey("y") && int.TryParse(win["y"], out v)) s.Y = v;
                }

                List<string> keys = new List<string>();
                foreach (string k in sec.Keys)
                {
                    if (k.StartsWith("display.")) keys.Add(k);
                }
                keys.Sort(delegate(string a, string b)
                {
                    int ia = 0, ib = 0;
                    int.TryParse(a.Substring(8), out ia);
                    int.TryParse(b.Substring(8), out ib);
                    return ia.CompareTo(ib);
                });

                foreach (string k in keys)
                {
                    Dictionary<string, string> d = sec[k];
                    DisplaySaved ds = new DisplaySaved();
                    string b64;
                    if (d.TryGetValue("dev", out b64)) ds.Dev = Decode(b64);
                    if (d.TryGetValue("name", out b64)) ds.Name = Decode(b64);
                    int v;
                    if (d.TryGetValue("brightness", out b64) && int.TryParse(b64, out v)) ds.Brightness = v;
                    if (d.TryGetValue("contrast", out b64) && int.TryParse(b64, out v)) ds.Contrast = v;
                    if (d.TryGetValue("contrast_set", out b64)) ds.HasContrast = b64 == "1";
                    if (d.TryGetValue("ddc_bright", out b64)) ds.DdcBright = b64 == "1";
                    if (d.TryGetValue("warmth", out b64) && int.TryParse(b64, out v)) ds.Warmth = v;
                    if (ds.Dev.Length > 0) s.Displays.Add(ds);
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Luma settings");
                sb.AppendLine("[window]");
                sb.AppendLine("x=" + X);
                sb.AppendLine("y=" + Y);
                for (int i = 0; i < Displays.Count; i++)
                {
                    DisplaySaved d = Displays[i];
                    sb.AppendLine("[display." + i + "]");
                    sb.AppendLine("dev=" + Encode(d.Dev));
                    sb.AppendLine("name=" + Encode(d.Name));
                    sb.AppendLine("brightness=" + d.Brightness);
                    sb.AppendLine("contrast=" + d.Contrast);
                    sb.AppendLine("contrast_set=" + (d.HasContrast ? "1" : "0"));
                    sb.AppendLine("ddc_bright=" + (d.DdcBright ? "1" : "0"));
                    sb.AppendLine("warmth=" + d.Warmth);
                }
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        private static string Encode(string s)
        {
            try { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
            catch { return ""; }
        }

        private static string Decode(string s)
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(s ?? "")); }
            catch { return ""; }
        }

        public DisplaySaved Find(string dev, string name)
        {
            string key = dev + "|" + name;
            foreach (DisplaySaved d in Displays)
            {
                if (d.Key == key) return d;
            }
            foreach (DisplaySaved d in Displays)
            {
                if (string.Equals(d.Dev, dev, StringComparison.OrdinalIgnoreCase)) return d;
            }
            return null;
        }

        public void Put(DisplayInfo m)
        {
            DisplaySaved d = Find(m.DeviceName, m.FriendlyName);
            if (d == null)
            {
                d = new DisplaySaved();
                Displays.Add(d);
            }
            d.Dev = m.DeviceName;
            d.Name = m.FriendlyName;
            d.Brightness = m.Brightness;
            d.Contrast = m.Contrast;
            d.Warmth = m.Warmth;
            if (m.DdcContrast) d.HasContrast = true;
            d.DdcBright = m.BrightnessSupport == DdcSupport.Supported && m.UseDdcBrightness;
        }
    }
}