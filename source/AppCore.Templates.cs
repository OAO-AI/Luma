using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    public partial class AppCore
    {
        // ==================================================================
        // Templates (named snapshots of every display's parameters)
        // ==================================================================
        private static string NormalizeTemplateName(string raw, out string error)
        {
            error = null;
            string n = (raw ?? "").Trim();
            n = n.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            while (n.IndexOf("  ", StringComparison.Ordinal) >= 0) n = n.Replace("  ", " ");
            if (n.Length == 0) { error = "模板名称不能为空"; return null; }
            if (n.Length > 24) { error = "模板名称最多 24 个字符"; return null; }
            return n;
        }

        private static string TemplateStamp()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        }

        private LumaTemplate FindTemplateLocked(string id)
        {
            foreach (LumaTemplate t in templates.Items)
            {
                if (t.Id == id) return t;
            }
            return null;
        }

        /// <summary>Captures the current parameters of all displays as a named template (same name overwrites).</summary>
        public bool SaveTemplate(string rawName, out string error)
        {
            error = null;
            string name = NormalizeTemplateName(rawName, out error);
            if (name == null) return false;
            lock (sync)
            {
                LumaTemplate t = null;
                foreach (LumaTemplate x in templates.Items)
                {
                    if (x.Name == name) { t = x; break; }
                }
                string now = TemplateStamp();
                bool isNew = t == null;
                if (isNew)
                {
                    t = new LumaTemplate();
                    t.Id = "t" + DateTime.Now.ToString("yyyyMMddHHmmssfff") + Guid.NewGuid().ToString("N").Substring(0, 4);
                    t.Name = name;
                    t.Created = now;
                    templates.Items.Add(t);
                }
                t.Updated = now;
                t.Displays = new List<TemplateDisplay>();
                foreach (DisplayInfo m in dm.Monitors)
                {
                    TemplateDisplay td = new TemplateDisplay();
                    td.Device = m.DeviceName ?? "";
                    td.Name = m.FriendlyName ?? "";
                    td.Index = m.Index;
                    td.Brightness = DisplayManager.ClampPct(m.Brightness);
                    td.Contrast = DisplayManager.ClampPct(m.Contrast);
                    td.HasContrast = m.DdcContrast;
                    td.Warmth = DisplayManager.ClampPct(m.Warmth);
                    td.HasMode = m.Width > 0 && m.Height > 0 && m.RefreshRate > 0;
                    td.Width = m.Width;
                    td.Height = m.Height;
                    td.RefreshRate = m.RefreshRate;
                    t.Displays.Add(td);
                }
                string saveErr;
                if (!templates.Save(out saveErr))
                {
                    if (isNew) templates.Items.Remove(t);
                    error = saveErr ?? "保存模板失败";
                    return false;
                }
                return true;
            }
        }

        public bool RenameTemplate(string id, string rawName, out string error)
        {
            error = null;
            string name = NormalizeTemplateName(rawName, out error);
            if (name == null) return false;
            lock (sync)
            {
                LumaTemplate t = FindTemplateLocked(id);
                if (t == null) { error = "找不到该模板"; return false; }
                foreach (LumaTemplate x in templates.Items)
                {
                    if (x.Id != id && x.Name == name) { error = "已存在同名模板「" + name + "」"; return false; }
                }
                string oldName = t.Name;
                t.Name = name;
                t.Updated = TemplateStamp();
                string saveErr;
                if (!templates.Save(out saveErr))
                {
                    t.Name = oldName;
                    error = saveErr ?? "重命名失败";
                    return false;
                }
                return true;
            }
        }

        public bool DeleteTemplate(string id, out string error)
        {
            error = null;
            lock (sync)
            {
                LumaTemplate t = FindTemplateLocked(id);
                if (t == null) { error = "找不到该模板"; return false; }
                int at = templates.Items.IndexOf(t);
                templates.Items.RemoveAt(at);
                string saveErr;
                if (!templates.Save(out saveErr))
                {
                    templates.Items.Insert(Math.Min(at, templates.Items.Count), t);
                    error = saveErr ?? "删除模板失败";
                    return false;
                }
                return true;
            }
        }

        private void ApplyTemplateDisplayLocked(DisplayInfo m, TemplateDisplay td, ref bool wake, ref string modeWarning)
        {
            bool touched = false;
            if (m.UseDdcBrightness || m.GammaOk)
            {
                m.Brightness = DisplayManager.ClampPct(td.Brightness);
                m.NeutralGammaBrightness = false;
                if (m.UseDdcBrightness) { m.PendingBright = true; wake = true; }
                touched = true;
            }
            if (td.HasContrast && m.DdcContrast)
            {
                m.Contrast = DisplayManager.ClampPct(td.Contrast);
                m.PendingContrast = true;
                wake = true;
                touched = true;
            }
            if (m.GammaOk)
            {
                m.Warmth = DisplayManager.ClampPct(td.Warmth);
                touched = true;
            }
            if (td.HasMode && td.Width > 0 && td.Height > 0 && td.RefreshRate > 0)
            {
                if (!(m.Width == td.Width && m.Height == td.Height && m.RefreshRate == td.RefreshRate))
                {
                    if (DisplayManager.ModeSupported(m, td.Width, td.Height, td.RefreshRate))
                    {
                        int result = 0;
                        bool ok = false;
                        lock (ioLock)
                        {
                            try { ok = DisplayManager.SetMode(m, td.Width, td.Height, td.RefreshRate, out result); }
                            catch { ok = false; result = -1; }
                            if (ok)
                            {
                                try { DisplayManager.LoadModes(m); } catch { }
                            }
                        }
                        if (ok)
                        {
                            m.Width = td.Width;
                            m.Height = td.Height;
                            m.RefreshRate = td.RefreshRate;
                            touched = true;
                        }
                        else if (modeWarning == null)
                        {
                            modeWarning = m.FriendlyName + " 的显示模式切换失败：" + DisplayManager.DescribeChangeResult(result);
                        }
                    }
                    else if (modeWarning == null)
                    {
                        modeWarning = m.FriendlyName + " 不支持模板中的 " + td.Width + " × " + td.Height + " @ " + td.RefreshRate + " Hz";
                    }
                }
            }
            if (touched)
            {
                m.UserTouched = true;
                try { DisplayManager.ApplyGamma(m); } catch { }
            }
        }

        /// <summary>Applies a template; displays are matched by device name, then name, then position.</summary>
        public bool ApplyTemplate(string id, out string error)
        {
            error = null;
            lastTemplateModeWarning = null;
            lock (sync)
            {
                LumaTemplate t = FindTemplateLocked(id);
                if (t == null) { error = "找不到该模板"; return false; }
                List<DisplayInfo> monitors = dm.Monitors;
                int n = monitors.Count;
                int nc = t.Displays.Count;
                bool[] usedMon = new bool[n];
                bool[] paired = new bool[nc];
                int[] match = new int[nc];
                for (int c = 0; c < nc; c++) match[c] = -1;

                // 1) exact device path
                for (int c = 0; c < nc; c++)
                {
                    string dev = t.Displays[c].Device ?? "";
                    if (dev.Length == 0) continue;
                    for (int i = 0; i < n; i++)
                    {
                        if (usedMon[i]) continue;
                        if (string.Equals(monitors[i].DeviceName, dev, StringComparison.OrdinalIgnoreCase))
                        {
                            usedMon[i] = true; paired[c] = true; match[c] = i; break;
                        }
                    }
                }
                // 2) friendly name
                for (int c = 0; c < nc; c++)
                {
                    if (paired[c]) continue;
                    string nm = t.Displays[c].Name ?? "";
                    if (nm.Length == 0) continue;
                    for (int i = 0; i < n; i++)
                    {
                        if (usedMon[i]) continue;
                        if (string.Equals(monitors[i].FriendlyName, nm, StringComparison.Ordinal))
                        {
                            usedMon[i] = true; paired[c] = true; match[c] = i; break;
                        }
                    }
                }
                // 3) same position
                for (int c = 0; c < nc; c++)
                {
                    if (paired[c]) continue;
                    int want = t.Displays[c].Index;
                    for (int i = 0; i < n; i++)
                    {
                        if (usedMon[i]) continue;
                        if (monitors[i].Index == want)
                        {
                            usedMon[i] = true; paired[c] = true; match[c] = i; break;
                        }
                    }
                }

                bool wake = false;
                string modeWarning = null;
                int applied = 0;
                for (int c = 0; c < nc; c++)
                {
                    if (match[c] < 0) continue;
                    ApplyTemplateDisplayLocked(monitors[match[c]], t.Displays[c], ref wake, ref modeWarning);
                    applied++;
                }
                if (applied == 0)
                {
                    error = "模板中的显示器与当前设备不匹配";
                    return false;
                }
                lastTemplateModeWarning = modeWarning;
                if (!string.IsNullOrEmpty(modeWarning)) SetNoticeLocked(modeWarning, 2);
                if (wake) ddcWake.Set();
                ScheduleSaveLocked();
                return true;
            }
        }

        private List<object> TemplateSnapshotLocked()
        {
            List<object> arr = new List<object>();
            foreach (LumaTemplate t in templates.Items)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["id"] = t.Id;
                d["name"] = t.Name;
                d["created"] = t.Created;
                d["updated"] = t.Updated;
                List<object> ds = new List<object>();
                foreach (TemplateDisplay td in t.Displays)
                {
                    Dictionary<string, object> x = new Dictionary<string, object>();
                    x["device"] = td.Device;
                    x["name"] = td.Name;
                    x["index"] = td.Index;
                    x["brightness"] = td.Brightness;
                    x["contrast"] = td.Contrast;
                    x["hasContrast"] = td.HasContrast;
                    x["warmth"] = td.Warmth;
                    x["kelvin"] = DisplayManager.KelvinDisplay(td.Warmth);
                    x["hasMode"] = td.HasMode;
                    x["width"] = td.Width;
                    x["height"] = td.Height;
                    x["refreshRate"] = td.RefreshRate;
                    ds.Add(x);
                }
                d["displays"] = ds;
                d["scheduleEnabled"] = t.ScheduleEnabled;
                d["start"] = t.Start;
                d["end"] = t.End;
                d["scheduled"] = !string.IsNullOrEmpty(scheduleActiveId) && t.Id == scheduleActiveId;
                arr.Add(d);
            }
            return arr;
        }

    }
}
