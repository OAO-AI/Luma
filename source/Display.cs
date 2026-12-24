using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Luma
{
    public enum DdcSupport
    {
        Unknown,
        Supported,
        Unsupported
    }

    public class DisplayModeInfo
    {
        public int Width;
        public int Height;
        public int RefreshRate;
    }

    public class DisplayInfo : IDisposable
    {
        public int Index;
        public string DeviceName = "";   // \\.\DISPLAY1
        public string FriendlyName = "";
        public string Description = "";
        public int Width, Height;
        public int RefreshRate = 60;
        public int BitsPerPel = 32;
        public bool IsPrimary;
        public List<DisplayModeInfo> Modes = new List<DisplayModeInfo>();

        public IntPtr HMonitor = IntPtr.Zero;
        public IntPtr HPhysical = IntPtr.Zero;
        /// <summary>dxva2 的物理显示器句柄在当前系统上可能为 0；不能用 IntPtr.Zero 判断无效。</summary>
        public bool HasPhysical;
        internal Native.PHYSICAL_MONITOR[] PhysArr;
        public uint PhysCount;

        public IntPtr Dc = IntPtr.Zero;
        public bool GammaOk = true;

        // DDC/CI capability
        public bool DdcBrightness;
        public bool DdcContrast;
        public int DdcMaxB = 100;
        public int DdcMaxC = 100;
        public int HwBrightRaw;
        public int HwContrastRaw;
        public bool UseDdcBrightness;

        // DDC/CI capability knowledge: distinguishes "not supported" from "no response".
        public DdcSupport BrightnessSupport = DdcSupport.Unknown;
        public DdcSupport ContrastSupport = DdcSupport.Unknown;
        public int LastBrightDdcError;
        public int LastContrastDdcError;
        public int BrightFailStreak;
        public int ContrastFailStreak;
        public DateTime BrightRetryAt = DateTime.MinValue;
        public DateTime ContrastRetryAt = DateTime.MinValue;
        public bool Probing;
        /// <summary>误从 DDC 回退到软件模式时先保持 Gamma 亮度中性，等用户主动调亮度后再按软件映射压暗。</summary>
        public bool NeutralGammaBrightness;

        // Live values
        public int Brightness = 100;
        public int Contrast = 50;
        public int Warmth = 0;

        // State
        public bool StateReady;
        public bool UserTouched;
        public bool HasSaved;
        public bool SavedHasContrast;
        public bool PendingBright;
        public bool PendingContrast;

        public string Key { get { return DeviceName + "|" + FriendlyName; } }

        public void DisposeHandles()
        {
            try
            {
                if (PhysArr != null && PhysCount > 0) Native.DestroyPhysicalMonitors(PhysCount, PhysArr);
            }
            catch { }
            PhysArr = null;
            PhysCount = 0;
            HPhysical = IntPtr.Zero;
            HasPhysical = false;
            try
            {
                if (Dc != IntPtr.Zero) Native.DeleteDC(Dc);
            }
            catch { }
            Dc = IntPtr.Zero;
        }

        public void Dispose()
        {
            DisposeHandles();
        }
    }

    public class ProbeResult
    {
        public bool DdcB;
        public bool DdcC;
        public bool UnsupportedB;
        public bool UnsupportedC;
        public int ErrB;
        public int ErrC;
        public int AttemptsB;
        public int AttemptsC;
        public int MaxB;
        public int CurB;
        public int MaxC;
        public int CurC;
    }

    public class DisplayManager : IDisposable
    {
        public List<DisplayInfo> Monitors = new List<DisplayInfo>();

        private static double[] kelvinBase;

        // ------------------------------------------------------------------
        // Enumeration
        // ------------------------------------------------------------------
        public void Discover()
        {
            DisposeHandles();
            Monitors.Clear();

            Dictionary<string, string> friendly = Native.GetFriendlyNames();
            List<RawMonitor> raws = new List<RawMonitor>();
            Native.MonitorEnumProc proc = delegate(IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr data)
            {
                Native.MONITORINFOEX mi = new Native.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (Native.GetMonitorInfo(hMon, ref mi))
                {
                    RawMonitor raw = new RawMonitor();
                    raw.H = hMon;
                    raw.Info = mi;
                    raws.Add(raw);
                }
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            raws.Sort(delegate(RawMonitor a, RawMonitor b)
            {
                int c = a.Info.rcMonitor.Left.CompareTo(b.Info.rcMonitor.Left);
                if (c != 0) return c;
                return a.Info.rcMonitor.Top.CompareTo(b.Info.rcMonitor.Top);
            });

            int idx = 0;
            foreach (RawMonitor raw in raws)
            {
                idx++;
                DisplayInfo m = new DisplayInfo();
                m.Index = idx;
                m.DeviceName = raw.Info.szDevice;
                m.HMonitor = raw.H;
                m.Width = raw.Info.rcMonitor.Right - raw.Info.rcMonitor.Left;
                m.Height = raw.Info.rcMonitor.Bottom - raw.Info.rcMonitor.Top;
                m.IsPrimary = (raw.Info.dwFlags & 1) != 0;

                string desc = null;
                try
                {
                    uint cnt;
                    if (Native.GetNumberOfPhysicalMonitorsFromHMONITOR(raw.H, out cnt) && cnt > 0)
                    {
                        Native.PHYSICAL_MONITOR[] arr = new Native.PHYSICAL_MONITOR[cnt];
                        if (Native.GetPhysicalMonitorsFromHMONITOR(raw.H, cnt, arr))
                        {
                            m.PhysArr = arr;
                            m.PhysCount = cnt;
                            m.HPhysical = arr[0].hPhysicalMonitor;
                            m.HasPhysical = true;
                            desc = arr[0].szPhysicalMonitorDescription;
                        }
                    }
                }
                catch { }
                m.Description = desc ?? "";

                string name = null;
                if (friendly.ContainsKey(m.DeviceName)) name = friendly[m.DeviceName];
                if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(desc) && !IsGenericDescription(desc)) name = desc.Trim();
                if (string.IsNullOrEmpty(name)) name = "显示器 " + idx.ToString("00");
                m.FriendlyName = name;

                try { m.Dc = Native.CreateDC("DISPLAY", m.DeviceName, IntPtr.Zero, IntPtr.Zero); }
                catch { m.Dc = IntPtr.Zero; }
                m.GammaOk = m.Dc != IntPtr.Zero;

                LoadModes(m);
                Monitors.Add(m);
            }
        }

        /// <summary>Reads the current mode and all supported modes for a display device.</summary>
        public static void LoadModes(DisplayInfo m)
        {
            try
            {
                Native.DEVMODE cur = new Native.DEVMODE();
                cur.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
                if (!Native.EnumDisplaySettingsEx(m.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref cur, 0))
                {
                    m.Modes = new List<DisplayModeInfo>();
                    return;
                }
                m.Width = cur.dmPelsWidth > 0 ? cur.dmPelsWidth : m.Width;
                m.Height = cur.dmPelsHeight > 0 ? cur.dmPelsHeight : m.Height;
                m.RefreshRate = cur.dmDisplayFrequency > 0 ? cur.dmDisplayFrequency : 60;
                m.BitsPerPel = cur.dmBitsPerPel > 0 ? cur.dmBitsPerPel : 32;

                Dictionary<string, SortedSet<int>> map = new Dictionary<string, SortedSet<int>>();
                for (int i = 0; i < 4096; i++)
                {
                    Native.DEVMODE dm = new Native.DEVMODE();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
                    if (!Native.EnumDisplaySettingsEx(m.DeviceName, i, ref dm, 0)) break;
                    if (dm.dmPelsWidth <= 0 || dm.dmPelsHeight <= 0) continue;
                    if (dm.dmBitsPerPel != m.BitsPerPel) continue;
                    if ((dm.dmDisplayFlags & Native.DM_INTERLACED) != 0) continue;
                    int hz = dm.dmDisplayFrequency > 0 ? dm.dmDisplayFrequency : m.RefreshRate;
                    string key = dm.dmPelsWidth + "x" + dm.dmPelsHeight;
                    SortedSet<int> rates;
                    if (!map.TryGetValue(key, out rates))
                    {
                        rates = new SortedSet<int>();
                        map[key] = rates;
                    }
                    rates.Add(hz);
                }

                List<DisplayModeInfo> list = new List<DisplayModeInfo>();
                foreach (KeyValuePair<string, SortedSet<int>> kv in map)
                {
                    int w, h;
                    int x = kv.Key.IndexOf('x');
                    if (x <= 0) continue;
                    if (!int.TryParse(kv.Key.Substring(0, x), out w)) continue;
                    if (!int.TryParse(kv.Key.Substring(x + 1), out h)) continue;
                    foreach (int hz in kv.Value)
                    {
                        DisplayModeInfo info = new DisplayModeInfo();
                        info.Width = w;
                        info.Height = h;
                        info.RefreshRate = hz;
                        list.Add(info);
                    }
                }
                // Guarantee the current mode is selectable even on drivers that omit it from enumeration.
                bool hasCurrent = false;
                foreach (DisplayModeInfo mi in list)
                {
                    if (mi.Width == m.Width && mi.Height == m.Height && mi.RefreshRate == m.RefreshRate) { hasCurrent = true; break; }
                }
                if (!hasCurrent)
                {
                    DisplayModeInfo ci = new DisplayModeInfo();
                    ci.Width = m.Width;
                    ci.Height = m.Height;
                    ci.RefreshRate = m.RefreshRate;
                    list.Add(ci);
                }
                list.Sort(delegate(DisplayModeInfo a, DisplayModeInfo b)
                {
                    long areaA = (long)a.Width * a.Height;
                    long areaB = (long)b.Width * b.Height;
                    if (areaA != areaB) return areaB.CompareTo(areaA);
                    if (a.Width != b.Width) return b.Width.CompareTo(a.Width);
                    if (a.Height != b.Height) return b.Height.CompareTo(a.Height);
                    return b.RefreshRate.CompareTo(a.RefreshRate);
                });
                m.Modes = list;
            }
            catch
            {
                if (m.Modes == null) m.Modes = new List<DisplayModeInfo>();
            }
        }

        public static bool ModeSupported(DisplayInfo m, int width, int height, int refreshRate)
        {
            foreach (DisplayModeInfo mi in m.Modes)
            {
                if (mi.Width == width && mi.Height == height && mi.RefreshRate == refreshRate) return true;
            }
            return false;
        }

        public static bool SetMode(DisplayInfo m, int width, int height, int refreshRate, out int result)
        {
            result = 0;
            Native.DEVMODE dm = new Native.DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
            if (!Native.EnumDisplaySettingsEx(m.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref dm, 0))
            {
                result = -1;
                return false;
            }
            dm.dmPelsWidth = width;
            dm.dmPelsHeight = height;
            dm.dmDisplayFrequency = refreshRate;
            dm.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT | Native.DM_DISPLAYFREQUENCY | Native.DM_BITSPERPEL;
            int test = Native.ChangeDisplaySettingsEx(m.DeviceName, ref dm, IntPtr.Zero, Native.CDS_TEST, IntPtr.Zero);
            if (test != Native.DISP_CHANGE_SUCCESSFUL)
            {
                result = test;
                return false;
            }
            result = Native.ChangeDisplaySettingsEx(m.DeviceName, ref dm, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
            return result == Native.DISP_CHANGE_SUCCESSFUL;
        }

        public static string DescribeChangeResult(int code)
        {
            switch (code)
            {
                case 0: return "成功";
                case 1: return "需要重启电脑后生效";
                case -1: return "显卡驱动拒绝了该显示模式";
                case -2: return "显卡或显示器不支持所选分辨率/刷新率";
                case -3: return "显示设置未写入注册表";
                case -4: return "显示模式参数无效";
                case -5: return "显示模式参数无效";
                case -6: return "不支持双屏显示模式";
                default: return "切换显示模式失败（代码 " + code + "）";
            }
        }

        private class RawMonitor
        {
            public IntPtr H;
            public Native.MONITORINFOEX Info;
        }

        private static bool IsGenericDescription(string d)
        {
            if (string.IsNullOrEmpty(d)) return true;
            string l = d.ToLowerInvariant();
            return l.Contains("generic") || l.Contains("通用") || l.Contains("pnp") || l.Contains("non-pnp");
        }

        public void DisposeHandles()
        {
            foreach (DisplayInfo m in Monitors) m.DisposeHandles();
            Monitors.Clear();
        }

        public void Dispose()
        {
            DisposeHandles();
        }

        // ------------------------------------------------------------------
        // Saved settings
        // ------------------------------------------------------------------
        public void LoadSaved(Settings st)
        {
            foreach (DisplayInfo m in Monitors)
            {
                DisplaySaved s = st.Find(m.DeviceName, m.FriendlyName);
                if (s == null) continue;
                m.HasSaved = true;
                m.Brightness = ClampPct(s.Brightness);
                m.Warmth = ClampPct(s.Warmth);
                if (s.HasContrast)
                {
                    m.Contrast = ClampPct(s.Contrast);
                    m.SavedHasContrast = true;
                }
                // 上次已确认使用 DDC 硬件亮度：启动时先按硬件模式处理（Gamma 亮度保持 1.0），
                // 避免冷启动/解锁瞬间 DDC 探测失败时把 Brightness 再乘进 Gamma 造成二次压暗。
                if (s.DdcBright || s.HasContrast)
                {
                    m.BrightnessSupport = DdcSupport.Supported;
                    m.DdcBrightness = true;
                    m.UseDdcBrightness = true;
                }
            }
        }

        public static int ClampPct(int v)
        {
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }

        // ------------------------------------------------------------------
        // DDC/CI
        // ------------------------------------------------------------------
        public const byte VCP_BRIGHTNESS = 0x10;
        public const byte VCP_CONTRAST = 0x12;
        public const int ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED = unchecked((int)0xC0262584);
        public const int ERROR_GRAPHICS_DDCCI_INVALID_DATA = unchecked((int)0xC0262585);
        public const int DDC_PROBE_RETRIES = 3;
        public const int DDC_PROBE_RETRY_DELAY_MS = 250;
        public const int DDC_BETWEEN_FEATURES_MS = 80;
        public const int DDC_WRITE_FAIL_LIMIT = 3;

        public static bool IsUnsupportedDdcError(int err)
        {
            return err == ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED;
        }

        public static bool IsTransientDdcError(int err)
        {
            return err != ERROR_GRAPHICS_DDCCI_VCP_NOT_SUPPORTED;
        }

        public static string FormatDdcError(int err)
        {
            if (err == 0) return "";
            return "0x" + ((uint)err).ToString("X8");
        }

        // Serializes DDC/CI bus access across all Luma instances (dev + production).
        private static class DdcBus
        {
            private static readonly Mutex busMutex = new Mutex(false, "Local\\LumaDdcAccess");
            private const int TimeoutMs = 2500;

            public static bool Enter()
            {
                try
                {
                    try { return busMutex.WaitOne(TimeoutMs); }
                    catch (AbandonedMutexException) { return true; }
                }
                catch { return false; }
            }

            public static void Exit()
            {
                try { busMutex.ReleaseMutex(); } catch { }
            }
        }

        public static bool DdcGetVcp(IntPtr hPhysical, byte code, out uint cur, out uint max, out int err)
        {
            cur = 0;
            max = 0;
            err = 0;
            bool locked = DdcBus.Enter();
            if (!locked) { err = -1; return false; }
            try
            {
                uint type;
                bool ok = Native.GetVCPFeatureAndVCPFeatureReply(hPhysical, code, out type, out cur, out max);
                int lastErr = Marshal.GetLastWin32Error();
                err = ok ? 0 : lastErr;
                if (!ok && err == 0) err = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                return ok;
            }
            catch
            {
                err = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                return false;
            }
            finally
            {
                DdcBus.Exit();
            }
        }

        public static bool DdcSetVcp(IntPtr hPhysical, byte code, uint value, out int err)
        {
            err = 0;
            bool locked = DdcBus.Enter();
            if (!locked) { err = -1; return false; }
            try
            {
                bool ok = Native.SetVCPFeature(hPhysical, code, value);
                int lastErr = Marshal.GetLastWin32Error();
                err = ok ? 0 : lastErr;
                if (!ok && err == 0) err = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                return ok;
            }
            catch
            {
                err = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                return false;
            }
            finally
            {
                DdcBus.Exit();
            }
        }

        private static bool SleepCancelable(int ms, Func<bool> cancelled)
        {
            int remaining = ms;
            while (remaining > 0)
            {
                if (cancelled != null && cancelled()) return false;
                int step = Math.Min(25, remaining);
                Thread.Sleep(step);
                remaining -= step;
            }
            return cancelled == null || !cancelled();
        }

        private static bool ProbeOneFeature(IntPtr hPhysical, byte code, int retries, int retryDelayMs,
            Func<bool> cancelled, out bool unsupported, out uint cur, out uint max, out int lastErr, out int attempts)
        {
            unsupported = false;
            cur = 0;
            max = 0;
            lastErr = 0;
            attempts = 0;
            int total = Math.Max(0, retries) + 1;
            for (int i = 0; i < total; i++)
            {
                if (cancelled != null && cancelled()) break;
                attempts++;
                uint c, m;
                int err;
                bool ok = DdcGetVcp(hPhysical, code, out c, out m, out err);
                if (ok && m > 0 && c <= m)
                {
                    cur = c;
                    max = m;
                    lastErr = 0;
                    return true;
                }
                if (ok) err = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                lastErr = err;
                if (IsUnsupportedDdcError(err))
                {
                    unsupported = true;
                    return false;
                }
                if (i < total - 1)
                {
                    // Exponential backoff: 250ms, 500ms, 1000ms ... so a display that is
                    // still waking up after unlock/resume gets a fair chance to answer.
                    int delay = retryDelayMs * (1 << Math.Min(i, 3));
                    if (!SleepCancelable(delay, cancelled)) break;
                }
            }
            return false;
        }

        public static ProbeResult ProbeDdc(IntPtr hPhysical)
        {
            return ProbeDdc(hPhysical, true, DDC_PROBE_RETRIES, DDC_PROBE_RETRY_DELAY_MS, null);
        }

        public static ProbeResult ProbeDdc(IntPtr hPhysical, bool hasPhysical, int retries, int retryDelayMs, Func<bool> cancelled)
        {
            ProbeResult pr = new ProbeResult();
            if (!hasPhysical)
            {
                pr.ErrB = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                pr.ErrC = ERROR_GRAPHICS_DDCCI_INVALID_DATA;
                return pr;
            }
            bool unsupported;
            uint cur, max;
            int err, attempts;

            bool okB = ProbeOneFeature(hPhysical, VCP_BRIGHTNESS, retries, retryDelayMs, cancelled,
                out unsupported, out cur, out max, out err, out attempts);
            pr.UnsupportedB = unsupported;
            pr.ErrB = err;
            pr.AttemptsB = attempts;
            if (okB)
            {
                pr.DdcB = true;
                pr.MaxB = (int)max;
                pr.CurB = (int)cur;
            }

            if (!SleepCancelable(DDC_BETWEEN_FEATURES_MS, cancelled)) return pr;

            bool okC = ProbeOneFeature(hPhysical, VCP_CONTRAST, retries, retryDelayMs, cancelled,
                out unsupported, out cur, out max, out err, out attempts);
            pr.UnsupportedC = unsupported;
            pr.ErrC = err;
            pr.AttemptsC = attempts;
            if (okC)
            {
                pr.DdcC = true;
                pr.MaxC = (int)max;
                pr.CurC = (int)cur;
            }
            return pr;
        }

        public void ProbeAllSync()
        {
            foreach (DisplayInfo m in Monitors)
            {
                ProbeResult pr = ProbeDdc(m.HPhysical, m.HasPhysical, DDC_PROBE_RETRIES, DDC_PROBE_RETRY_DELAY_MS, null);
                CompleteProbe(m, pr);
            }
        }

        /// <summary>Merges a probe result into the live model (no gamma/DDC writes).</summary>
        public static void CompleteProbe(DisplayInfo m, ProbeResult pr)
        {
            m.StateReady = true;
            bool prevUseDdc = m.UseDdcBrightness;

            if (pr.DdcB)
            {
                m.DdcBrightness = true;
                m.BrightnessSupport = DdcSupport.Supported;
                m.DdcMaxB = pr.MaxB > 0 ? pr.MaxB : 100;
                m.HwBrightRaw = pr.CurB;
                m.UseDdcBrightness = true;
                m.NeutralGammaBrightness = false;
                m.BrightFailStreak = 0;
                m.BrightRetryAt = DateTime.MinValue;
                m.LastBrightDdcError = 0;
                if (!m.UserTouched && !m.HasSaved) m.Brightness = PctOf(pr.CurB, pr.MaxB);
            }
            else
            {
                m.LastBrightDdcError = pr.ErrB;
                if (pr.UnsupportedB)
                {
                    // 明确不支持亮度 VCP：才真正切换为软件 Gamma。
                    m.BrightnessSupport = DdcSupport.Unsupported;
                    m.DdcBrightness = false;
                    m.UseDdcBrightness = false;
                    m.PendingBright = false;
                    if (prevUseDdc) m.NeutralGammaBrightness = true;
                }
                else if (prevUseDdc || m.BrightnessSupport == DdcSupport.Supported)
                {
                    // 瞬时无响应（如锁屏唤醒、冷启动刚整备完总线）：保持硬件控制模式，
                    // 不把 Brightness 叠加进 Gamma；后台重试探测。
                    m.BrightnessSupport = DdcSupport.Supported;
                    m.DdcBrightness = true;
                    m.UseDdcBrightness = true;
                }
                else
                {
                    // 未知能力的显示器首次探测失败：允许软件 Gamma 逻辑继续工作。
                    m.DdcBrightness = false;
                    m.UseDdcBrightness = false;
                    m.PendingBright = false;
                }
                // 不再把未知/瞬时失败直接当作 Unsupported。
            }

            if (pr.DdcC)
            {
                m.DdcContrast = true;
                m.ContrastSupport = DdcSupport.Supported;
                m.DdcMaxC = pr.MaxC > 0 ? pr.MaxC : 100;
                m.HwContrastRaw = pr.CurC;
                m.ContrastFailStreak = 0;
                m.ContrastRetryAt = DateTime.MinValue;
                m.LastContrastDdcError = 0;
                if (!m.UserTouched && !m.HasSaved) m.Contrast = PctOf(pr.CurC, pr.MaxC);
            }
            else
            {
                m.DdcContrast = false;
                m.PendingContrast = false;
                m.LastContrastDdcError = pr.ErrC;
                if (pr.UnsupportedC) m.ContrastSupport = DdcSupport.Unsupported;
            }
        }

        public static int PctOf(int cur, int max)
        {
            if (max <= 0) return 0;
            int v = (int)Math.Round(100.0 * cur / max);
            return ClampPct(v);
        }

        public static bool WriteDdcBrightness(DisplayInfo m)
        {
            int err;
            return WriteDdcBrightnessWithRetry(m, 0, 0, out err);
        }

        public static bool WriteDdcBrightnessWithRetry(DisplayInfo m, int retries, int retryDelayMs, out int err)
        {
            err = 0;
            if (!m.HasPhysical || !m.DdcBrightness) { err = ERROR_GRAPHICS_DDCCI_INVALID_DATA; return false; }
            uint raw = (uint)Math.Round(m.Brightness / 100.0 * m.DdcMaxB);
            if (raw > (uint)m.DdcMaxB) raw = (uint)m.DdcMaxB;
            return DdcSetWithRetry(m.HPhysical, VCP_BRIGHTNESS, raw, retries, retryDelayMs, out err);
        }

        public static bool WriteDdcContrast(DisplayInfo m)
        {
            int err;
            return WriteDdcContrastWithRetry(m, 0, 0, out err);
        }

        public static bool WriteDdcContrastWithRetry(DisplayInfo m, int retries, int retryDelayMs, out int err)
        {
            err = 0;
            if (!m.HasPhysical || !m.DdcContrast) { err = ERROR_GRAPHICS_DDCCI_INVALID_DATA; return false; }
            uint raw = (uint)Math.Round(m.Contrast / 100.0 * m.DdcMaxC);
            if (raw > (uint)m.DdcMaxC) raw = (uint)m.DdcMaxC;
            return DdcSetWithRetry(m.HPhysical, VCP_CONTRAST, raw, retries, retryDelayMs, out err);
        }

        public static bool DdcSetWithRetry(IntPtr hPhysical, byte code, uint raw, int retries, int retryDelayMs, out int err)
        {
            err = 0;
            int total = Math.Max(0, retries) + 1;
            for (int i = 0; i < total; i++)
            {
                bool ok = DdcSetVcp(hPhysical, code, raw, out err);
                if (ok) return true;
                if (IsUnsupportedDdcError(err)) return false;
                if (i < total - 1) Thread.Sleep(retryDelayMs);
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Software control: gamma ramp (brightness when no DDC + color temp)
        // ------------------------------------------------------------------
        public static void ApplyGamma(DisplayInfo m)
        {
            if (m.Dc == IntPtr.Zero)
            {
                m.GammaOk = false;
                return;
            }
            // Brightness factor 0.08 .. 1.0 for software dimming; neutral when DDC drives brightness.
            double b = (m.UseDdcBrightness || m.NeutralGammaBrightness) ? 1.0 : (0.08 + 0.92 * (ClampPct(m.Brightness) / 100.0));
            double[] mul = KelvinMultipliers(m.Warmth);
            ushort[] ramp = new ushort[768];
            for (int ch = 0; ch < 3; ch++)
            {
                // Windows validates that every channel's maximum is >= 0x8000 (50%).
                // Linear scaling therefore only works down to 50%; below that we keep the
                // channel ceiling at 50% and bend the midtones with a power curve so the
                // perceived dimming still follows the slider smoothly.
                double gain = b * mul[ch];
                if (gain > 1.0) gain = 1.0;
                if (gain < 0.001) gain = 0.001;
                double top = Math.Max(0.5, gain);
                double exp;
                if (top >= 0.9999) exp = 1.0;
                else exp = Math.Log(gain) / Math.Log(top);
                if (exp < 1.0) exp = 1.0;
                int off = ch * 256;
                for (int i = 0; i < 256; i++)
                {
                    double v = i / 255.0;
                    double o = top * Math.Pow(v, exp);
                    if (o > 1.0) o = 1.0;
                    if (o < 0.0) o = 0.0;
                    ramp[off + i] = (ushort)Math.Round(o * 65535.0);
                }
            }
            bool ok = false;
            try { ok = Native.SetDeviceGammaRamp(m.Dc, ramp); }
            catch { ok = false; }
            m.GammaOk = ok;
        }

        public void RestoreNeutral()
        {
            ushort[] ramp = new ushort[768];
            for (int ch = 0; ch < 3; ch++)
            {
                for (int i = 0; i < 256; i++) ramp[ch * 256 + i] = (ushort)(i * 257);
            }
            foreach (DisplayInfo m in Monitors)
            {
                if (m.Dc == IntPtr.Zero) continue;
                try { Native.SetDeviceGammaRamp(m.Dc, ramp); }
                catch { }
            }
        }

        /// <summary>Approximate colour temperature for a warmth value 0..100 (0 = 6500K, 100 = 2700K).</summary>
        public static double KelvinRaw(int warmth)
        {
            int w = ClampPct(warmth);
            return 6500.0 - 38.0 * w;
        }

        public static int KelvinDisplay(int warmth)
        {
            return (int)Math.Round(KelvinRaw(warmth) / 100.0) * 100;
        }

        public static double[] KelvinMultipliers(int warmth)
        {
            int w = ClampPct(warmth);
            if (w <= 0) return new double[] { 1.0, 1.0, 1.0 };
            if (kelvinBase == null) kelvinBase = KelvinRgb(6500.0);
            double[] k = KelvinRgb(KelvinRaw(w));
            double[] mul = new double[3];
            for (int ch = 0; ch < 3; ch++)
            {
                double v = k[ch] / kelvinBase[ch];
                if (v < 0) v = 0;
                if (v > 1) v = 1;
                mul[ch] = v;
            }
            return mul;
        }

        // Tanner Helland's kelvin -> RGB approximation.
        private static double[] KelvinRgb(double kelvin)
        {
            double t = kelvin / 100.0;
            double r, g, b;
            if (t <= 66)
            {
                r = 255;
                g = 99.4708025861 * Math.Log(t) - 161.1195681661;
                b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            }
            else
            {
                r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);
                g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
                b = 255;
            }
            return new double[] { Clamp255(r), Clamp255(g), Clamp255(b) };
        }

        private static double Clamp255(double v)
        {
            if (v < 0) return 0;
            if (255 < v) return 255;
            return v;
        }
    }
}