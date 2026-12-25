using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    public partial class AppCore
    {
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
                try { signaled = ddcWake.WaitOne(NextDdcWaitMs()); }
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

        /// <summary>
        /// How long the DDC worker may sleep before its next write or retry is due.
        /// Returns Timeout.Infinite when there is nothing pending, so the idle thread does
        /// not wake up periodically; a queued write signals ddcWake immediately.
        /// </summary>
        private int NextDdcWaitMs()
        {
            DateTime now = DateTime.Now;
            int wait = Timeout.Infinite;
            lock (sync)
            {
                if (!running) return 0;
                foreach (DisplayInfo m in dm.Monitors)
                {
                    if (m.PendingBright && m.UseDdcBrightness && m.DdcBrightness && m.HasPhysical)
                    {
                        if (m.BrightRetryAt <= now) return 0;
                        int ms = (int)Math.Ceiling((m.BrightRetryAt - now).TotalMilliseconds);
                        if (ms < 1) ms = 1;
                        if (wait == Timeout.Infinite || ms < wait) wait = ms;
                    }
                    if (m.PendingContrast && m.DdcContrast && m.HasPhysical)
                    {
                        if (m.ContrastRetryAt <= now) return 0;
                        int ms = (int)Math.Ceiling((m.ContrastRetryAt - now).TotalMilliseconds);
                        if (ms < 1) ms = 1;
                        if (wait == Timeout.Infinite || ms < wait) wait = ms;
                    }
                }
            }
            return wait;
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

    }
}
