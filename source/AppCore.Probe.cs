using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    public partial class AppCore
    {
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

    }
}
