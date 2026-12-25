using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    public partial class AppCore
    {
        // ==================================================================
        // Snapshot for the web UI
        // ==================================================================
        private List<object> ModeSnapshot(DisplayInfo m)
        {
            if (modeCacheGen != gen)
            {
                modeCache.Clear();
                modeCacheGen = gen;
            }
            List<object> cached;
            if (modeCache.TryGetValue(m.Index, out cached)) return cached;

            List<object> groups = new List<object>();
            List<DisplayModeInfo> modes = m.Modes ?? new List<DisplayModeInfo>();
            List<int[]> keys = new List<int[]>();
            Dictionary<string, SortedSet<int>> map = new Dictionary<string, SortedSet<int>>();
            foreach (DisplayModeInfo mi in modes)
            {
                string key = mi.Width + "x" + mi.Height;
                SortedSet<int> set;
                if (!map.TryGetValue(key, out set))
                {
                    set = new SortedSet<int>();
                    map[key] = set;
                    keys.Add(new int[] { mi.Width, mi.Height });
                }
                set.Add(mi.RefreshRate);
            }
            keys.Sort(delegate(int[] a, int[] b)
            {
                long areaA = (long)a[0] * a[1];
                long areaB = (long)b[0] * b[1];
                if (areaA != areaB) return areaB.CompareTo(areaA);
                if (a[0] != b[0]) return b[0].CompareTo(a[0]);
                return b[1].CompareTo(a[1]);
            });
            foreach (int[] k in keys)
            {
                Dictionary<string, object> g = new Dictionary<string, object>();
                g["width"] = k[0];
                g["height"] = k[1];
                List<int> rates = new List<int>();
                foreach (int hz in map[k[0] + "x" + k[1]]) rates.Add(hz);
                rates.Sort(delegate(int a, int b) { return b.CompareTo(a); });
                g["refreshRates"] = rates;
                groups.Add(g);
            }
            modeCache[m.Index] = groups;
            return groups;
        }

        /// <summary>Drops the cached auto-start probe; call after toggling the Run key.</summary>
        public void InvalidateAutoStartCache()
        {
            lock (sync) { cachedAutoStart = null; }
        }

        private Dictionary<string, object> AutoStartSnapshotLocked()
        {
            if (cachedAutoStart == null) cachedAutoStart = AutoStart.Snapshot();
            return cachedAutoStart;
        }

        private static string SupportString(DdcSupport s)
        {
            if (s == DdcSupport.Supported) return "supported";
            if (s == DdcSupport.Unsupported) return "unsupported";
            return "unknown";
        }

        public Dictionary<string, object> Snapshot()
        {
            lock (sync)
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["app"] = "luma";
                root["version"] = Version;
                root["port"] = Port;

                int total = dm.Monitors.Count, pending = 0, ddc = 0, soft = 0;
                List<object> arr = new List<object>();
                foreach (DisplayInfo m in dm.Monitors)
                {
                    string backend;
                    if (!m.StateReady) { backend = "pending"; pending++; }
                    else if (m.UseDdcBrightness) { backend = "ddc"; ddc++; }
                    else if (!m.GammaOk) { backend = "unavailable"; soft++; }
                    else if (m.BrightnessSupport == DdcSupport.Unsupported) { backend = "unsupported"; soft++; }
                    else { backend = "software"; soft++; }

                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["index"] = m.Index;
                    d["device"] = m.DeviceName;
                    d["name"] = m.FriendlyName;
                    d["primary"] = m.IsPrimary;
                    d["width"] = m.Width;
                    d["height"] = m.Height;
                    d["refreshRate"] = m.RefreshRate;
                    d["modes"] = ModeSnapshot(m);
                    d["ready"] = m.StateReady;
                    d["backend"] = backend;
                    d["useDdcBrightness"] = m.UseDdcBrightness;
                    d["ddcBrightness"] = m.DdcBrightness;
                    d["ddcContrast"] = m.DdcContrast;
                    d["brightnessSupport"] = SupportString(m.BrightnessSupport);
                    d["contrastSupport"] = SupportString(m.ContrastSupport);
                    d["lastDdcError"] = m.LastBrightDdcError != 0 ? DisplayManager.FormatDdcError(m.LastBrightDdcError) : "";
                    d["gammaOk"] = m.GammaOk;
                    d["brightness"] = m.Brightness;
                    d["contrast"] = m.Contrast;
                    d["warmth"] = m.Warmth;
                    d["kelvin"] = DisplayManager.KelvinDisplay(m.Warmth);
                    arr.Add(d);
                }
                root["displays"] = arr;

                int sum = 0;
                foreach (DisplayInfo m in dm.Monitors) sum += m.Brightness;
                int master = total > 0 ? (int)Math.Round((double)sum / total, MidpointRounding.AwayFromZero) : 100;
                root["master"] = master;

                bool hasNotice = notice != null && DateTime.Now < noticeUntil;
                int lvl = 0;
                string status;
                if (hasNotice)
                {
                    status = notice;
                    lvl = noticeLevel;
                }
                else if (pending > 0)
                {
                    status = "正在检测 DDC/CI 能力…";
                }
                else
                {
                    status = total + " 台已连接 · 硬件 " + ddc + " · 软件 " + soft;
                }
                root["status"] = status;
                root["notice"] = hasNotice ? notice : null;
                root["noticeLevel"] = lvl;
                root["hotkeys"] = "Ctrl + Alt + Shift + ↑ / ↓  调节亮度    ·    ← / →  调节色温";
                root["templates"] = TemplateSnapshotLocked();
                root["scheduledTemplateId"] = scheduleActiveId ?? "";
                root["autostart"] = AutoStartSnapshotLocked();
                root["dataDir"] = Settings.DataDir;
                return root;
            }
        }
    }
}
