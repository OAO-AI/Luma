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
    public partial class AppCore : IDisposable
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
        private Dictionary<string, object> cachedAutoStart;
        private readonly Dictionary<int, List<object>> modeCache = new Dictionary<int, List<object>>();
        private int modeCacheGen = -1;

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

    }
}
