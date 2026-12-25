using System;
using System.Collections.Generic;
using System.Threading;

namespace Luma
{
    public partial class AppCore
    {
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

    }
}
