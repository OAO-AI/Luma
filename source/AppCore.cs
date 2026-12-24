using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    /// <summary>
    /// Thread-safe core of Luma: owns the display model, DDC write queue,
    /// gamma application, debounced settings persistence and the snapshot
    /// exposed to the local web UI.
    /// </summary>
    public class AppCore : IDisposable
    {
        public const string Version = "1.5.0";

        private readonly Settings settings;
        private readonly TemplateStore templates = new TemplateStore();
        private readonly ScheduleRuntimeStore scheduleRuntime = new ScheduleRuntimeStore();
        private readonly DisplayManager dm = new DisplayManager();
        private readonly object sync = new object();
        private readonly object ioLock = new object();
        private readonly AutoResetEvent ddcWake = new AutoResetEvent(false);

        private Thread ddcThread;
        private volatile bool running;
        private Timer saveTimer;
        private Timer scheduleTimer;
        private Timer resumeTimer;
        private readonly List<Timer> probeTimers = new List<Timer>();
        private string lastTemplateModeWarning;
        private readonly object probeTimerLock = new object();
        private bool saveScheduled;
        private int gen;
        private string scheduleActiveId = "";
        private List<TemplateDisplay> scheduleRollback;

        private string notice;
        private DateTime noticeUntil = DateTime.MinValue;
        private int noticeLevel;

        public int Port;

        public AppCore(Settings settings)
        {
            this.settings = settings;
            try { templates.Load(); } catch { }
            try
            {
                scheduleRuntime.Load();
                scheduleActiveId = scheduleRuntime.ActiveId ?? "";
                if (scheduleRuntime.Rollback != null && scheduleRuntime.Rollback.Count > 0)
                    scheduleRollback = scheduleRuntime.Rollback;
            }
            catch { scheduleActiveId = ""; scheduleRollback = null; }
        }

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

        // ==================================================================
        // Template scheduling (one daily time window per template, off by default)
        // ==================================================================
        public bool SetTemplateSchedule(string id, bool enabled, string startRaw, string endRaw, out string error)
        {
            error = null;
            lock (sync)
            {
                LumaTemplate t = FindTemplateLocked(id);
                if (t == null) { error = "找不到该模板"; return false; }
                int sm, em;
                string start = TemplateStore.FormatTime(startRaw == null ? t.Start : startRaw, out sm);
                if (start == null) { error = "开始时间格式无效（应为 HH:mm）"; return false; }
                string end = TemplateStore.FormatTime(endRaw == null ? t.End : endRaw, out em);
                if (end == null) { error = "结束时间格式无效（应为 HH:mm）"; return false; }
                if (sm == em) { error = "开始时间和结束时间不能相同"; return false; }

                bool oldEnabled = t.ScheduleEnabled;
                string oldStart = t.Start, oldEnd = t.End;
                t.ScheduleEnabled = enabled;
                t.Start = start;
                t.End = end;
                string saveErr;
                if (!templates.Save(out saveErr))
                {
                    t.ScheduleEnabled = oldEnabled;
                    t.Start = oldStart;
                    t.End = oldEnd;
                    error = saveErr ?? "保存定时设置失败";
                    return false;
                }
                return true;
            }
        }

        private LumaTemplate ActiveScheduleLocked(DateTime now)
        {
            int nowMin = now.Hour * 60 + now.Minute;
            long todayBase = now.Date.Ticks / TimeSpan.TicksPerMinute;
            LumaTemplate best = null;
            long bestStart = -1;
            foreach (LumaTemplate t in templates.Items)
            {
                if (!t.ScheduleEnabled) continue;
                int sm, em;
                if (TemplateStore.FormatTime(t.Start, out sm) == null) continue;
                if (TemplateStore.FormatTime(t.End, out em) == null) continue;
                if (sm == em) continue;
                long windowStart = -1;
                if (sm < em)
                {
                    if (nowMin >= sm && nowMin < em) windowStart = todayBase + sm;
                }
                else
                {
                    // Overnight window, e.g. 22:00 -> 07:00
                    if (nowMin >= sm) windowStart = todayBase + sm;
                    else if (nowMin < em) windowStart = todayBase - 1440 + sm;
                }
                if (windowStart >= 0 && windowStart > bestStart)
                {
                    bestStart = windowStart;
                    best = t;
                }
            }
            return best;
        }

        private List<TemplateDisplay> CaptureDisplaysLocked()
        {
            List<TemplateDisplay> list = new List<TemplateDisplay>();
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
                list.Add(td);
            }
            return list;
        }

        private int[] MatchTemplateItemsLocked(List<TemplateDisplay> items)
        {
            List<DisplayInfo> monitors = dm.Monitors;
            int n = monitors.Count;
            int nc = items.Count;
            bool[] usedMon = new bool[n];
            bool[] paired = new bool[nc];
            int[] match = new int[nc];
            for (int c = 0; c < nc; c++) match[c] = -1;

            // 1) exact device path
            for (int c = 0; c < nc; c++)
            {
                string dev = items[c].Device ?? "";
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
                string nm = items[c].Name ?? "";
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
                int want = items[c].Index;
                for (int i = 0; i < n; i++)
                {
                    if (usedMon[i]) continue;
                    if (monitors[i].Index == want)
                    {
                        usedMon[i] = true; paired[c] = true; match[c] = i; break;
                    }
                }
            }
            return match;
        }

        private bool RestoreRollbackLocked(out string modeWarning)
        {
            modeWarning = null;
            if (scheduleRollback == null || scheduleRollback.Count == 0) return false;
            List<DisplayInfo> monitors = dm.Monitors;
            int[] match = MatchTemplateItemsLocked(scheduleRollback);
            bool wake = false;
            int restored = 0;
            for (int c = 0; c < scheduleRollback.Count; c++)
            {
                if (match[c] < 0) continue;
                ApplyTemplateDisplayLocked(monitors[match[c]], scheduleRollback[c], ref wake, ref modeWarning);
                restored++;
            }
            if (restored > 0)
            {
                if (wake) ddcWake.Set();
                ScheduleSaveLocked();
            }
            return restored > 0;
        }

        private void SaveScheduleRuntimeLocked()
        {
            try
            {
                scheduleRuntime.ActiveId = scheduleActiveId ?? "";
                scheduleRuntime.Rollback = scheduleRollback ?? new List<TemplateDisplay>();
                string err;
                scheduleRuntime.Save(out err);
            }
            catch { }
        }

        /// <summary>
        /// Checks the schedule clock: enters a template window (applying the template),
        /// switches between overlapping windows, or restores the pre-schedule snapshot
        /// once no scheduled window is active.
        /// </summary>
        public void RunScheduleCheck()
        {
            lock (sync)
            {
                if (!running) return;
                DateTime now = DateTime.Now;
                LumaTemplate desired = ActiveScheduleLocked(now);
                string desiredId = desired != null ? desired.Id : "";
                if (desiredId == (scheduleActiveId ?? "")) return;

                if (desired == null)
                {
                    string restoreWarning;
                    bool restored = RestoreRollbackLocked(out restoreWarning);
                    scheduleActiveId = "";
                    scheduleRollback = null;
                    SaveScheduleRuntimeLocked();
                    if (restored)
                    {
                        if (restoreWarning != null)
                            SetNoticeLocked("定时时段结束，已恢复启用前参数；" + restoreWarning, 2);
                        else
                            SetNoticeLocked("定时时段结束，已恢复启用前参数", 1);
                    }
                    return;
                }

                if (string.IsNullOrEmpty(scheduleActiveId))
                {
                    if (scheduleRollback == null || scheduleRollback.Count == 0)
                        scheduleRollback = CaptureDisplaysLocked();
                }
                string err;
                if (!ApplyTemplate(desired.Id, out err)) return;
                string modeWarning = lastTemplateModeWarning;
                scheduleActiveId = desired.Id;
                SaveScheduleRuntimeLocked();
                if (!string.IsNullOrEmpty(modeWarning))
                    SetNoticeLocked("已按定时启用模板「" + desired.Name + "」；" + modeWarning, 2);
                else
                    SetNoticeLocked("已按定时启用模板「" + desired.Name + "」", 1);
            }
        }

        private void ScheduleTimerTick(object state)
        {
            try { RunScheduleCheck(); } catch { }
        }

        private void StartScheduler()
        {
            Timer t = new Timer(ScheduleTimerTick, null, 1500, 10000);
            scheduleTimer = t;
        }

        // ==================================================================
        // Lifecycle
        // ==================================================================
        public void Start()
        {
            running = true;
            lock (sync)
            {
                lock (ioLock)
                {
                    dm.Discover();
                }
                dm.LoadSaved(settings);
                foreach (DisplayInfo m in dm.Monitors)
                {
                    try { DisplayManager.ApplyGamma(m); } catch { }
                }
            }
            ddcThread = new Thread(DdcLoop);
            ddcThread.IsBackground = true;
            ddcThread.Name = "LumaDdc";
            ddcThread.Start();
            saveTimer = new Timer(SaveTimerTick, null, Timeout.Infinite, Timeout.Infinite);
            StartProbes();
            StartScheduler();
        }

        public void Shutdown()
        {
            running = false;
            CancelProbeTimers();
            try { ddcWake.Set(); } catch { }
            try { if (ddcThread != null) ddcThread.Join(900); } catch { }
            ddcThread = null;
            Timer st = saveTimer;
            saveTimer = null;
            if (st != null) { try { st.Dispose(); } catch { } }
            Timer sch = scheduleTimer;
            scheduleTimer = null;
            if (sch != null) { try { sch.Dispose(); } catch { } }
            Timer rt = resumeTimer;
            resumeTimer = null;
            if (rt != null) { try { rt.Dispose(); } catch { } }
            lock (sync)
            {
                try
                {
                    SyncSettingsLocked();
                    settings.Save();
                }
                catch { }
            }
            lock (sync)
            {
                lock (ioLock)
                {
                    try { dm.RestoreNeutral(); } catch { }
                    try { dm.DisposeHandles(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            try { Shutdown(); } catch { }
            try { ddcWake.Dispose(); } catch { }
        }

        // ==================================================================
        // Probing (retries, delayed re-checks for software-mode displays)
        // ==================================================================
        private void CancelProbeTimers()
        {
            List<Timer> copy;
            lock (probeTimerLock)
            {
                copy = new List<Timer>(probeTimers);
                probeTimers.Clear();
            }
            foreach (Timer t in copy)
            {
                try { t.Dispose(); } catch { }
            }
        }

        private void ScheduleSoftwareRecheck(int expectedGen, params int[] delaysMs)
        {
            foreach (int delay in delaysMs)
            {
                Timer timer = null;
                timer = new Timer(delegate(object state)
                {
                    lock (probeTimerLock) probeTimers.Remove(timer);
                    try { timer.Dispose(); } catch { }
                    ReprobeSoftwareDisplays(expectedGen);
                }, null, Timeout.Infinite, Timeout.Infinite);
                lock (probeTimerLock) probeTimers.Add(timer);
                try { timer.Change(delay, Timeout.Infinite); } catch { }
            }
        }

        private void StartProbes()
        {
            TriggerReprobe(true);
        }

        /// <summary>Starts a full probe round. markPending=true shows "检测中" on every card.</summary>
        private void TriggerReprobe(bool markPending)
        {
            int myGen;
            List<DisplayInfo> list;
            CancelProbeTimers();
            lock (sync)
            {
                if (!running) return;
                myGen = ++gen;
                list = new List<DisplayInfo>(dm.Monitors);
                foreach (DisplayInfo m in list)
                {
                    m.Probing = false;
                    if (markPending) m.StateReady = false;
                }
            }
            foreach (DisplayInfo m in list) QueueProbe(m, myGen);
            // Re-check displays that fell back to software, or that are in optimistic DDC mode
            // after a transient failure (3s / 10s / 30s after startup/refresh).
            ScheduleSoftwareRecheck(myGen, 3000, 10000, 30000);
        }

        private void QueueProbe(DisplayInfo mm, int g)
        {
            lock (sync)
            {
                if (!running || g != gen || !dm.Monitors.Contains(mm)) return;
                if (mm.Probing) return;
                mm.Probing = true;
            }
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                ProbeResult pr;
                lock (ioLock)
                {
                    pr = DisplayManager.ProbeDdc(mm.HPhysical, mm.HasPhysical,
                        DisplayManager.DDC_PROBE_RETRIES,
                        DisplayManager.DDC_PROBE_RETRY_DELAY_MS,
                        delegate { return g != gen || !running; });
                }
                bool wake = false;
                lock (sync)
                {
                    if (g != gen || !running || !dm.Monitors.Contains(mm)) return;
                    mm.Probing = false;
                    bool wasReady = mm.StateReady;
                    bool wasDdc = mm.UseDdcBrightness;
                    bool wasContrast = mm.DdcContrast;
                    DisplayManager.CompleteProbe(mm, pr);
                    if (mm.UseDdcBrightness && (mm.HasSaved || mm.UserTouched))
                    {
                        mm.PendingBright = true;
                        wake = true;
                    }
                    if (mm.DdcContrast && (mm.HasSaved || mm.UserTouched))
                    {
                        mm.PendingContrast = true;
                        wake = true;
                    }
                    try { DisplayManager.ApplyGamma(mm); } catch { }
                    if (wasReady && ((!wasDdc && mm.UseDdcBrightness) || (!wasContrast && mm.DdcContrast)))
                    {
                        SetNoticeLocked("DDC/CI 已恢复响应，已切换为硬件控制", 1);
                    }
                    ScheduleSaveLocked();
                }
                if (wake) ddcWake.Set();
            });
        }

        private void ReprobeSoftwareDisplays(int expectedGen)
        {
            List<DisplayInfo> targets = new List<DisplayInfo>();
            lock (sync)
            {
                if (!running || expectedGen != gen) return;
                foreach (DisplayInfo m in dm.Monitors)
                {
                    if (m.Probing) continue;
                    bool needBright = (!m.UseDdcBrightness && m.BrightnessSupport != DdcSupport.Unsupported)
                        || (m.UseDdcBrightness && m.LastBrightDdcError != 0);
                    bool needContrast = !m.DdcContrast && m.ContrastSupport != DdcSupport.Unsupported && m.UseDdcBrightness;
                    if (needBright || needContrast) targets.Add(m);
                }
            }
            foreach (DisplayInfo m in targets) QueueProbe(m, expectedGen);
        }

        /// <summary>Called after session unlock / resume: re-apply Gamma immediately, then re-probe after a short grace period.</summary>
        public void OnSessionResumed()
        {
            ReapplyGammaAll();
            Timer old = resumeTimer;
            resumeTimer = null;
            if (old != null) { try { old.Dispose(); } catch { } }

            Timer t = null;
            t = new Timer(delegate
            {
                try { t.Dispose(); } catch { }
                if (!ReferenceEquals(resumeTimer, t)) return;
                resumeTimer = null;
                lock (sync) { if (!running) return; }
                TriggerReprobe(false);
            }, null, Timeout.Infinite, Timeout.Infinite);
            resumeTimer = t;
            try { t.Change(1500, Timeout.Infinite); } catch { }
        }

        // ==================================================================
        // DDC write queue (55 ms coalescing, latest value wins; transient retries)
        // ==================================================================
        private static uint RawLocked(int pct, int max)
        {
            if (max <= 0) max = 100;
            int raw = (int)Math.Round(DisplayManager.ClampPct(pct) / 100.0 * max);
            if (raw < 0) raw = 0;
            if (raw > max) raw = max;
            return (uint)raw;
        }

        private void DdcLoop()
        {
            while (running)
            {
                bool signaled;
                try { signaled = ddcWake.WaitOne(120); }
                catch { break; }
                if (!running) break;
                if (signaled) Thread.Sleep(55);

                List<DisplayInfo> list;
                int myGen;
                lock (sync)
                {
                    if (!running) break;
                    list = new List<DisplayInfo>(dm.Monitors);
                    myGen = gen;
                }
                foreach (DisplayInfo m in list)
                {
                    bool pb = false, pc = false;
                    IntPtr hp = IntPtr.Zero;
                    uint braw = 0, craw = 0;
                    DateTime now = DateTime.Now;
                    lock (sync)
                    {
                        if (!dm.Monitors.Contains(m)) continue;
                        if (m.PendingBright && m.UseDdcBrightness && m.DdcBrightness && m.HasPhysical && m.BrightRetryAt <= now)
                        {
                            m.PendingBright = false;
                            pb = true;
                            hp = m.HPhysical;
                            braw = RawLocked(m.Brightness, m.DdcMaxB);
                        }
                        if (m.PendingContrast && m.DdcContrast && m.HasPhysical && m.ContrastRetryAt <= now)
                        {
                            m.PendingContrast = false;
                            pc = true;
                            hp = m.HPhysical;
                            craw = RawLocked(m.Contrast, m.DdcMaxC);
                        }
                    }
                    if (pb)
                    {
                        bool ok = false;
                        int err = 0;
                        lock (ioLock)
                        {
                            try { ok = DisplayManager.DdcSetVcp(hp, DisplayManager.VCP_BRIGHTNESS, braw, out err); }
                            catch { ok = false; err = -1; }
                        }
                        if (ok) HandleDdcWriteOk(m, DisplayManager.VCP_BRIGHTNESS, myGen);
                        else HandleDdcFail(m, DisplayManager.VCP_BRIGHTNESS, err, myGen);
                    }
                    if (pb && pc && running) Thread.Sleep(70);
                    if (pc)
                    {
                        bool ok = false;
                        int err = 0;
                        lock (ioLock)
                        {
                            try { ok = DisplayManager.DdcSetVcp(hp, DisplayManager.VCP_CONTRAST, craw, out err); }
                            catch { ok = false; err = -1; }
                        }
                        if (ok) HandleDdcWriteOk(m, DisplayManager.VCP_CONTRAST, myGen);
                        else HandleDdcFail(m, DisplayManager.VCP_CONTRAST, err, myGen);
                    }
                }
            }
        }

        private void HandleDdcWriteOk(DisplayInfo m, byte code, int myGen)
        {
            lock (sync)
            {
                if (myGen != gen || !dm.Monitors.Contains(m)) return;
                if (code == DisplayManager.VCP_BRIGHTNESS)
                {
                    m.BrightFailStreak = 0;
                    m.BrightRetryAt = DateTime.MinValue;
                    m.LastBrightDdcError = 0;
                }
                else
                {
                    m.ContrastFailStreak = 0;
                    m.ContrastRetryAt = DateTime.MinValue;
                    m.LastContrastDdcError = 0;
                }
            }
        }

        private void HandleDdcFail(DisplayInfo m, byte code, int err, int myGen)
        {
            lock (sync)
            {
                if (myGen != gen || !running || !dm.Monitors.Contains(m)) return;
                bool unsupported = DisplayManager.IsUnsupportedDdcError(err);
                if (code == DisplayManager.VCP_BRIGHTNESS)
                {
                    if (!m.UseDdcBrightness) { m.PendingBright = false; return; }
                    m.LastBrightDdcError = err;
                    if (unsupported)
                    {
                        m.BrightnessSupport = DdcSupport.Unsupported;
                        m.DdcBrightness = false;
                        m.UseDdcBrightness = false;
                        m.PendingBright = false;
                        m.BrightFailStreak = 0;
                        m.BrightRetryAt = DateTime.MinValue;
                        m.NeutralGammaBrightness = true; // 不把 DDC 百分比叠加到硬件亮度上造成二次压暗
                        try { DisplayManager.ApplyGamma(m); } catch { }
                        SetNoticeLocked("该显示器不支持 DDC/CI 亮度控制，已切换为软件 Gamma", 2);
                        ScheduleSaveLocked();
                        return;
                    }
                    // Transient error (e.g. monitor still waking up after unlock): NEVER fall back to
                    // software Gamma here — hardware brightness is still at the DDC level, so applying
                    // the brightness percentage again in Gamma would double-dim the screen.
                    // Keep hardware mode and retry with exponential backoff.
                    m.BrightFailStreak = Math.Min(m.BrightFailStreak + 1, 6);
                    int backoff = Math.Min(8000, 250 * (1 << (m.BrightFailStreak - 1)));
                    m.LastBrightDdcError = err;
                    m.PendingBright = true;
                    m.BrightRetryAt = DateTime.Now.AddMilliseconds(backoff);
                    if (m.BrightFailStreak == 1)
                        SetNoticeLocked("DDC/CI 暂未响应，正在自动重试（保持硬件亮度模式）", 1);
                    if (m.BrightFailStreak == 3)
                        ScheduleSoftwareRecheck(myGen, 3000, 10000);
                    ScheduleSaveLocked();
                }
                else if (code == DisplayManager.VCP_CONTRAST)
                {
                    if (!m.DdcContrast) { m.PendingContrast = false; return; }
                    m.LastContrastDdcError = err;
                    if (unsupported)
                    {
                        m.ContrastSupport = DdcSupport.Unsupported;
                        m.DdcContrast = false;
                        m.PendingContrast = false;
                        m.ContrastFailStreak = 0;
                        m.ContrastRetryAt = DateTime.MinValue;
                        SetNoticeLocked("该显示器不支持 DDC/CI 对比度调节，已停用", 2);
                        ScheduleSaveLocked();
                        return;
                    }
                    m.ContrastFailStreak++;
                    if (m.ContrastFailStreak >= DisplayManager.DDC_WRITE_FAIL_LIMIT)
                    {
                        m.ContrastFailStreak = 0;
                        m.ContrastRetryAt = DateTime.MinValue;
                        m.DdcContrast = false;
                        m.PendingContrast = false;
                        SetNoticeLocked("对比度 DDC 写入连续失败，已暂时停用，将自动复查", 2);
                        ScheduleSoftwareRecheck(myGen, 3000, 10000);
                        ScheduleSaveLocked();
                    }
                    else
                    {
                        m.PendingContrast = true;
                        m.ContrastRetryAt = DateTime.Now.AddMilliseconds(m.ContrastFailStreak == 1 ? 250 : 500);
                    }
                }
            }
        }

        private void SetNoticeLocked(string text, int level)
        {
            notice = text;
            noticeLevel = level;
            noticeUntil = DateTime.Now.AddSeconds(7);
        }

        // ==================================================================
        // Mutations
        // ==================================================================
        private DisplayInfo FindLocked(int index)
        {
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (m.Index == index) return m;
            }
            return null;
        }

        public bool SetDisplay(int index, string field, int value, out string error)
        {
            error = null;
            lock (sync)
            {
                DisplayInfo m = FindLocked(index);
                if (m == null) { error = "找不到该显示器"; return false; }
                int v = DisplayManager.ClampPct(value);
                if (field == "brightness")
                {
                    if (!m.UseDdcBrightness && !m.GammaOk)
                    {
                        error = "该显示器的亮度不可调（DDC/CI 与 Gamma 均不可用）";
                        return false;
                    }
                    m.UserTouched = true;
                    m.Brightness = v;
                    m.NeutralGammaBrightness = false;
                    if (m.UseDdcBrightness)
                    {
                        m.PendingBright = true;
                        ddcWake.Set();
                    }
                    else
                    {
                        try { DisplayManager.ApplyGamma(m); } catch { }
                    }
                }
                else if (field == "contrast")
                {
                    if (!m.DdcContrast)
                    {
                        error = m.ContrastSupport == DdcSupport.Unsupported ? "该显示器不支持 DDC/CI 对比度调节" : "该显示器的 DDC/CI 对比度暂不可用";
                        return false;
                    }
                    m.UserTouched = true;
                    m.Contrast = v;
                    m.PendingContrast = true;
                    ddcWake.Set();
                }
                else if (field == "warmth")
                {
                    if (!m.GammaOk)
                    {
                        error = "该显示器不支持 Gamma 色温调节";
                        return false;
                    }
                    m.UserTouched = true;
                    m.Warmth = v;
                    try { DisplayManager.ApplyGamma(m); } catch { }
                }
                else
                {
                    error = "未知参数";
                    return false;
                }
                ScheduleSaveLocked();
                return true;
            }
        }

        public bool SetDisplayMode(int index, int width, int height, int refreshRate, out string error)
        {
            error = null;
            lock (sync)
            {
                DisplayInfo m = FindLocked(index);
                if (m == null) { error = "找不到该显示器"; return false; }
                if (width <= 0 || height <= 0 || refreshRate <= 0)
                {
                    error = "分辨率或刷新率无效";
                    return false;
                }
                if (!DisplayManager.ModeSupported(m, width, height, refreshRate))
                {
                    error = "该显示器不支持所选分辨率或刷新率";
                    return false;
                }
                int result = 0;
                bool ok = false;
                lock (ioLock)
                {
                    try { ok = DisplayManager.SetMode(m, width, height, refreshRate, out result); }
                    catch { ok = false; result = -1; }
                    if (ok)
                    {
                        try { DisplayManager.LoadModes(m); } catch { }
                    }
                }
                if (!ok)
                {
                    error = "切换显示模式失败：" + DisplayManager.DescribeChangeResult(result);
                    return false;
                }
                // Update immediately; the system DisplaySettingsChanged event will refresh handles later.
                m.Width = width;
                m.Height = height;
                m.RefreshRate = refreshRate;
                try { DisplayManager.ApplyGamma(m); } catch { }
                SetNoticeLocked("已切换显示模式：" + width + " × " + height + " @ " + refreshRate + " Hz", 1);
                return true;
            }
        }

        public void SetAllBrightness(int value)
        {
            int v = DisplayManager.ClampPct(value);
            lock (sync)
            {
                foreach (DisplayInfo m in dm.Monitors)
                {
                    m.UserTouched = true;
                    m.Brightness = v;
                    m.NeutralGammaBrightness = false;
                    if (m.UseDdcBrightness)
                    {
                        m.PendingBright = true;
                    }
                    else
                    {
                        try { DisplayManager.ApplyGamma(m); } catch { }
                    }
                }
                ddcWake.Set();
                ScheduleSaveLocked();
            }
        }

        public void AdjustAllWarmth(int delta)
        {
            lock (sync)
            {
                if (dm.Monitors.Count == 0) return;
                int sum = 0;
                foreach (DisplayInfo m in dm.Monitors) sum += m.Warmth;
                int avg = (int)Math.Round((double)sum / dm.Monitors.Count);
                int v = DisplayManager.ClampPct(avg + delta);
                foreach (DisplayInfo m in dm.Monitors)
                {
                    m.UserTouched = true;
                    m.Warmth = v;
                    try { DisplayManager.ApplyGamma(m); } catch { }
                }
                ScheduleSaveLocked();
            }
        }

        private void ResetCoreLocked(DisplayInfo m, ref bool wake)
        {
            m.UserTouched = true;
            m.Brightness = 100;
            m.Warmth = 0;
            m.NeutralGammaBrightness = false;
            if (m.DdcContrast) m.Contrast = 100;
            if (m.UseDdcBrightness) { m.PendingBright = true; wake = true; }
            try { DisplayManager.ApplyGamma(m); } catch { }
            if (m.DdcContrast) { m.PendingContrast = true; wake = true; }
        }

        public bool ResetDisplay(int index)
        {
            lock (sync)
            {
                DisplayInfo m = FindLocked(index);
                if (m == null) return false;
                bool wake = false;
                ResetCoreLocked(m, ref wake);
                if (wake) ddcWake.Set();
                ScheduleSaveLocked();
                return true;
            }
        }

        public void ResetAll()
        {
            lock (sync)
            {
                bool wake = false;
                foreach (DisplayInfo m in dm.Monitors) ResetCoreLocked(m, ref wake);
                if (wake) ddcWake.Set();
                ScheduleSaveLocked();
            }
        }

        public void ReloadMonitors()
        {
            lock (sync)
            {
                gen++; // cancel any in-flight probe retries before disposing handles
                SyncSettingsLocked();
                notice = null;
                noticeUntil = DateTime.MinValue;
                noticeLevel = 0;
                lock (ioLock)
                {
                    dm.DisposeHandles();
                    dm.Discover();
                    dm.LoadSaved(settings);
                    foreach (DisplayInfo m in dm.Monitors)
                    {
                        try { DisplayManager.ApplyGamma(m); } catch { }
                    }
                }
            }
            StartProbes();
        }

        public void ReapplyGammaAll()
        {
            lock (sync)
            {
                foreach (DisplayInfo m in dm.Monitors)
                {
                    if (m.Dc != IntPtr.Zero)
                    {
                        try { DisplayManager.ApplyGamma(m); } catch { }
                    }
                }
            }
        }

        public int MasterBrightness()
        {
            lock (sync)
            {
                if (dm.Monitors.Count == 0) return 100;
                int sum = 0;
                foreach (DisplayInfo m in dm.Monitors) sum += m.Brightness;
                return (int)Math.Round((double)sum / dm.Monitors.Count, MidpointRounding.AwayFromZero);
            }
        }

        public void HandleHotKey(int id)
        {
            if (id == 0x4C01) SetAllBrightness(Math.Min(100, MasterBrightness() + 5));
            else if (id == 0x4C02) SetAllBrightness(Math.Max(0, MasterBrightness() - 5));
            else if (id == 0x4C03) AdjustAllWarmth(-5);
            else if (id == 0x4C04) AdjustAllWarmth(5);
        }

        // ==================================================================
        // Persistence
        // ==================================================================
        private void SyncSettingsLocked()
        {
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (m.StateReady || m.UserTouched || m.HasSaved) settings.Put(m);
            }
        }

        private void ScheduleSaveLocked()
        {
            saveScheduled = true;
            Timer st = saveTimer;
            if (st != null)
            {
                try { st.Change(650, Timeout.Infinite); } catch { }
            }
        }

        private void SaveTimerTick(object state)
        {
            lock (sync)
            {
                if (!saveScheduled) return;
                saveScheduled = false;
                try
                {
                    SyncSettingsLocked();
                    settings.Save();
                }
                catch { }
            }
        }

        // ==================================================================
        // Snapshot for the web UI
        // ==================================================================
        private static List<object> ModeSnapshot(DisplayInfo m)
        {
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
            return groups;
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
                root["autostart"] = AutoStart.Snapshot();
                root["dataDir"] = Settings.DataDir;
                return root;
            }
        }
    }
}