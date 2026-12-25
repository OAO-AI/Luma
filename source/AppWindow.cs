using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Luma
{
    /// <summary>
    /// Hosts Luma's UI inside an Edge app-mode window ("--app"), following the
    /// same pattern as Hush / Chord: the UI is a local web page served on
    /// 127.0.0.1 by this process, rendered by Chromium in an isolated profile,
    /// and enhanced with pixel-exact native window icons from Luma.ico.
    /// Only a single UI window is kept alive; re-showing focuses it.
    /// </summary>
    public class WindowManager : IDisposable
    {
        private const int WM_SETICON = 0x0080;
        private const int WM_GETICON = 0x007F;
        private const int WM_CLOSE = 0x0010;
        private const int ICON_SMALL = 0;
        private const int ICON_BIG = 1;

        private readonly int port;
        private readonly bool devProfile;
        private readonly Dictionary<int, Icon> iconCache = new Dictionary<int, Icon>();
        private readonly Dictionary<IntPtr, DateTime> lastTaskbarRefresh = new Dictionary<IntPtr, DateTime>();
        private Native.EnumWindowsProc enumProc;
        private IntPtr foundHwnd;
        [ThreadStatic] private static StringBuilder tlsClsBuf;
        [ThreadStatic] private static StringBuilder tlsTitleBuf;
        private const uint IconQueryTimeoutMs = 150;
        private const uint IconSetTimeoutMs = 200;

        public WindowManager(int port, bool devProfile)
        {
            this.port = port;
            this.devProfile = devProfile;
        }

        // ==================================================================
        // Edge executable lookup
        // ==================================================================
        public static string FindEdge()
        {
            List<string> candidates = new List<string>();
            string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            string pf = Environment.GetEnvironmentVariable("ProgramFiles");
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(pf86)) candidates.Add(Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"));
            if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
            if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, @"Microsoft\Edge\Application\msedge.exe"));
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        // ==================================================================
        // Window lookup
        // ==================================================================
        public bool IsLumaTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            string t = title.Trim();
            // A dev instance gets its own title prefix so it never adopts or
            // closes the window of a production instance running alongside.
            if (devProfile) return t.StartsWith("Luma Dev", StringComparison.Ordinal);
            return t == "Luma"
                || t.StartsWith("Luma — ", StringComparison.Ordinal)
                || t.StartsWith("Luma – ", StringComparison.Ordinal);
        }

        private bool EnumProc(IntPtr hwnd, IntPtr lParam)
        {
            try
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                StringBuilder cls = tlsClsBuf ?? (tlsClsBuf = new StringBuilder(96));
                cls.Clear();
                int n = Native.GetClassName(hwnd, cls, cls.Capacity);
                if (n < 17) return true;
                if (string.CompareOrdinal(cls.ToString(0, 17), "Chrome_WidgetWin_") != 0) return true;

                int len = Native.GetWindowTextLength(hwnd);
                if (len <= 0) return true;
                StringBuilder sb = tlsTitleBuf ?? (tlsTitleBuf = new StringBuilder(512));
                sb.Clear();
                if (len + 2 > sb.Capacity) sb.EnsureCapacity(len + 2);
                int m = Native.GetWindowText(hwnd, sb, sb.Capacity);
                if (m <= 0) return true;
                if (!IsLumaTitle(sb.ToString(0, m))) return true;

                if (!Native.IsIconic(hwnd))
                {
                    Native.RECT rc;
                    if (Native.GetWindowRect(hwnd, out rc))
                    {
                        if (rc.Right - rc.Left < 300 || rc.Bottom - rc.Top < 200) return true;
                    }
                }
                foundHwnd = hwnd;
                return false;
            }
            catch { return true; }
        }

        public IntPtr FindWindow()
        {
            foundHwnd = IntPtr.Zero;
            if (enumProc == null) enumProc = new Native.EnumWindowsProc(EnumProc);
            try { Native.EnumWindows(enumProc, IntPtr.Zero); } catch { }
            return foundHwnd;
        }

        // ==================================================================
        // Window operations (call on the UI thread)
        // ==================================================================
        public void Activate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, 9); // SW_RESTORE
                else Native.ShowWindow(hwnd, 5);                       // SW_SHOW
                // A synthetic Alt tap lifts the foreground lock for background processes.
                Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
                Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
                uint cur = Native.GetCurrentThreadId();
                IntPtr fg = Native.GetForegroundWindow();
                uint tmp;
                uint fgTid = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, out tmp) : 0;
                uint tgtTid = Native.GetWindowThreadProcessId(hwnd, out tmp);
                if (fgTid != 0 && fgTid != cur) Native.AttachThreadInput(cur, fgTid, true);
                if (tgtTid != 0 && tgtTid != cur) Native.AttachThreadInput(cur, tgtTid, true);
                Native.BringWindowToTop(hwnd);
                Native.SetForegroundWindow(hwnd);
                if (tgtTid != 0 && tgtTid != cur) Native.AttachThreadInput(cur, tgtTid, false);
                if (fgTid != 0 && fgTid != cur) Native.AttachThreadInput(cur, fgTid, false);
            }
            catch { }
        }

        private static Rectangle PickWorkArea(bool preferSecondary)
        {
            try
            {
                Screen target = null;
                if (preferSecondary && Screen.AllScreens.Length > 1)
                {
                    foreach (Screen s in Screen.AllScreens)
                    {
                        if (!s.Primary) { target = s; break; }
                    }
                }
                if (target == null) target = Screen.PrimaryScreen;
                return target.WorkingArea;
            }
            catch
            {
                return new Rectangle(0, 0, 1280, 720);
            }
        }

        private static float SafeScale(uint dpi)
        {
            if (dpi < 72 || dpi > 480) return 1f;
            return dpi / 96f;
        }

        private static float SystemScale()
        {
            try { return SafeScale(Native.GetDpiForSystem()); }
            catch { return 1f; }
        }

        // Physical-pixel bounds for a window of dipW x dipH CSS pixels on the
        // target work area: scaled by the monitor DPI, clamped to fit, centred.
        private static Rectangle ComputeTargetBounds(IntPtr hwnd, bool preferSecondary, int dipW, int dipH)
        {
            Rectangle wa = PickWorkArea(preferSecondary);
            float scale = 1f;
            if (hwnd != IntPtr.Zero)
            {
                try { scale = SafeScale(Native.GetDpiForWindow(hwnd)); } catch { }
            }
            if (scale <= 0f) scale = SystemScale();
            int w = (int)Math.Round(dipW * scale);
            int h = (int)Math.Round(dipH * scale);
            int margin = (int)Math.Round(12 * scale);
            int maxW = Math.Max(320, wa.Width - margin * 2);
            int maxH = Math.Max(240, wa.Height - margin * 2);
            if (w > maxW) w = maxW;
            if (h > maxH) h = maxH;
            int x = wa.X + (wa.Width - w) / 2;
            int y = wa.Y + (wa.Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        // Chromium takes --window-size / --window-position in DIPs; passing raw
        // physical pixels makes the window oversized and off-centre on 125%/150%
        // displays. Compute the placement in CSS pixels for the launch flags.
        private static void ComputeLaunchArgs(bool preferSecondary, int dipW, int dipH, out int wDip, out int hDip, out int xDip, out int yDip)
        {
            Rectangle wa = PickWorkArea(preferSecondary);
            float scale = SystemScale();
            int workW = (int)Math.Floor(wa.Width / scale);
            int workH = (int)Math.Floor(wa.Height / scale);
            int left = (int)Math.Round(wa.X / scale);
            int top = (int)Math.Round(wa.Y / scale);
            wDip = Math.Min(dipW, Math.Max(640, workW - 24));
            hDip = Math.Min(dipH, Math.Max(480, workH - 24));
            xDip = left + (workW - wDip) / 2;
            yDip = top + (workH - hDip) / 2;
            if (xDip < left) xDip = left;
            if (yDip < top) yDip = top;
        }

        private static string Quote(string s)
        {
            if (s == null || s.IndexOf(' ') < 0) return s;
            return "\"" + s + "\"";
        }

        /// <summary>
        /// Focuses the existing Luma Edge window, or launches one when none is
        /// open and allowCreate is true. Blocks briefly while a new window starts.
        /// </summary>
        public IntPtr EnsureWindow(bool preferSecondary, bool allowCreate)
        {
            IntPtr hwnd = FindWindow();
            if (hwnd != IntPtr.Zero)
            {
                Activate(hwnd);
                ApplyIcons(hwnd);
                return hwnd;
            }
            if (!allowCreate) return IntPtr.Zero;

            string url = "http://127.0.0.1:" + port + "/";
            string profileDir = Path.Combine(Settings.DataDir, "ui-profile");
            try { Directory.CreateDirectory(profileDir); } catch { }
            try { UiCache.Clean(profileDir, 1); } catch { }

            int winW = 1220, winH = 820;
            int wDip, hDip, xDip, yDip;
            ComputeLaunchArgs(preferSecondary, winW, winH, out wDip, out hDip, out xDip, out yDip);

            string edge = FindEdge();
            bool launched = false;
            if (edge != null)
            {
                StringBuilder args = new StringBuilder(512);
                args.Append("--app=").Append(url).Append(' ');
                args.Append("--user-data-dir=").Append(Quote(profileDir)).Append(' ');
                args.Append("--no-first-run --no-default-browser-check --disable-sync --disable-background-mode --no-service-autorun ");
                args.Append("--disable-component-update --disable-background-networking --disable-domain-reliability --no-pings ");
                args.Append("--disable-client-side-phishing-detection --disable-extensions ");
                args.Append("--disk-cache-size=20971520 --media-cache-size=10485760 ");
                args.Append("--disable-features=msEdgeFirstRunExperience,msEdgeSidebarV2,OptimizationHints ");
                if (devProfile) args.Append("--remote-debugging-port=17996 ");
                args.Append("--window-size=").Append(wDip).Append(',').Append(hDip).Append(' ');
                args.Append("--window-position=").Append(xDip).Append(',').Append(yDip);
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(edge, args.ToString());
                    psi.UseShellExecute = false;
                    Process p = Process.Start(psi);
                    launched = true;
                }
                catch { launched = false; }
            }

            if (launched)
            {
                for (int i = 0; i < 50; i++)
                {
                    Thread.Sleep(120);
                    hwnd = FindWindow();
                    if (hwnd != IntPtr.Zero)
                    {
                        // Always enforce exact physical-pixel bounds so the window
                        // is centred on the work area regardless of display scaling
                        // or any placement Edge restored from the profile.
                        Rectangle rect = ComputeTargetBounds(hwnd, preferSecondary, winW, winH);
                        try { Native.MoveWindow(hwnd, rect.X, rect.Y, rect.Width, rect.Height, true); } catch { }
                        Thread.Sleep(120);
                        if (Native.IsWindow(hwnd))
                        {
                            try { Native.MoveWindow(hwnd, rect.X, rect.Y, rect.Width, rect.Height, true); } catch { }
                        }
                        ApplyIcons(hwnd);
                        return hwnd;
                    }
                }
                return IntPtr.Zero;
            }

            // Fallback: default browser (normal tab).
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("rundll32", "url.dll,FileProtocolHandler " + url);
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch { }
            return IntPtr.Zero;
        }

        public void CloseWindow()
        {
            IntPtr hwnd = FindWindow();
            if (hwnd == IntPtr.Zero) return;
            try { Native.PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            for (int i = 0; i < 24; i++)
            {
                Thread.Sleep(45);
                if (!Native.IsWindow(hwnd)) break;
            }
        }

        // ==================================================================
        // Native window icons (pixel-exact 24px-per-100%-DPI taskbar icon)
        // ==================================================================
        private Icon IconForSize(int size)
        {
            if (size < 16) size = 16;
            if (size > 256) size = 256;
            Icon icon;
            if (iconCache.TryGetValue(size, out icon)) return icon;
            try { icon = IconFactory.CreateAppIcon(size); }
            catch { icon = null; }
            iconCache[size] = icon;
            return icon;
        }

        private static int TaskbarSizeForWindow(IntPtr hwnd)
        {
            int dpi = 96;
            try
            {
                uint d = Native.GetDpiForWindow(hwnd);
                if (d >= 72 && d <= 480) dpi = (int)d;
                else
                {
                    uint ds = Native.GetDpiForSystem();
                    if (ds >= 72 && ds <= 480) dpi = (int)ds;
                }
            }
            catch { }
            int big = (24 * dpi + 48) / 96;
            if (big < 16) big = 16;
            return big;
        }

        private static int SmallIconSize()
        {
            int sm = 16;
            try
            {
                int v = Native.GetSystemMetrics(49); // SM_CXSMICON
                if (v >= 16 && v <= 256) sm = v;
            }
            catch { }
            return sm;
        }

        // Synchronous SendMessage cross-process calls can block the UI thread when
        // Edge is busy, so every icon query/set goes through SendMessageTimeout.
        private static bool TryGetIcon(IntPtr hwnd, int which, out IntPtr icon)
        {
            icon = IntPtr.Zero;
            try
            {
                IntPtr result;
                IntPtr ok = Native.SendMessageTimeout(hwnd, WM_GETICON, (IntPtr)which, IntPtr.Zero,
                    Native.SMTO_ABORTIFHUNG, IconQueryTimeoutMs, out result);
                if (ok == IntPtr.Zero) return false;
                icon = result;
                return true;
            }
            catch { return false; }
        }

        private static bool TrySetIcon(IntPtr hwnd, int which, IntPtr icon)
        {
            try
            {
                IntPtr result;
                IntPtr ok = Native.SendMessageTimeout(hwnd, WM_SETICON, (IntPtr)which, icon,
                    Native.SMTO_ABORTIFHUNG, IconSetTimeoutMs, out result);
                return ok != IntPtr.Zero;
            }
            catch { return false; }
        }

        public bool IconsMatch(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return true;
            try
            {
                Icon ismall = IconForSize(SmallIconSize());
                Icon ibig = IconForSize(TaskbarSizeForWindow(hwnd));
                IntPtr curSmall, curBig;
                // A hung window times out: treat it as matching so we do not keep hammering it.
                if (!TryGetIcon(hwnd, ICON_SMALL, out curSmall)) return true;
                if (!TryGetIcon(hwnd, ICON_BIG, out curBig)) return true;
                if (ismall != null && curSmall != ismall.Handle) return false;
                if (ibig != null && curBig != ibig.Handle) return false;
                return true;
            }
            catch { return true; }
        }

        /// <summary>
        /// Replaces the Edge window icons with exact-size frames from Luma.ico.
        /// Chromium only supplies a 16px favicon upscaled into its "big" icon,
        /// which Windows 11 then shrinks into the 24px taskbar slot and blurs.
        /// </summary>
        public void ApplyIcons(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return;
            try
            {
                int small = SmallIconSize();
                int big = TaskbarSizeForWindow(hwnd);
                Icon ismall = IconForSize(small);
                Icon ibig = IconForSize(big);
                bool changed = false;

                if (ismall != null)
                {
                    IntPtr h = ismall.Handle;
                    IntPtr cur;
                    if (TryGetIcon(hwnd, ICON_SMALL, out cur) && cur != h && TrySetIcon(hwnd, ICON_SMALL, h))
                        changed = true;
                }
                if (ibig != null)
                {
                    IntPtr h = ibig.Handle;
                    IntPtr cur;
                    if (TryGetIcon(hwnd, ICON_BIG, out cur) && cur != h && TrySetIcon(hwnd, ICON_BIG, h))
                        changed = true;
                }
                if (changed) ScheduleTaskbarRefresh(hwnd);
            }
            catch { }
        }

        private void ScheduleTaskbarRefresh(IntPtr hwnd)
        {
            DateTime last;
            if (lastTaskbarRefresh.TryGetValue(hwnd, out last) && (DateTime.Now - last).TotalMilliseconds < 700) return;
            lastTaskbarRefresh[hwnd] = DateTime.Now;
            Thread t = new Thread(delegate() { RefreshTaskbarTab(hwnd); });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Name = "LumaTaskbarIcon";
            t.Start();
        }

        // ---- ITaskbarList: re-create the taskbar button so Explorer picks up
        //      the replaced ICON_BIG immediately instead of keeping its cache.
        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        private class CTaskbarList { }

        private static void RefreshTaskbarTab(IntPtr hwnd)
        {
            try
            {
                ITaskbarList tb = (ITaskbarList)new CTaskbarList();
                tb.HrInit();
                tb.DeleteTab(hwnd);
                Thread.Sleep(110);
                tb.AddTab(hwnd);
            }
            catch { }
        }

        public void Dispose()
        {
            foreach (Icon ic in iconCache.Values)
            {
                try { if (ic != null) ic.Dispose(); } catch { }
            }
            iconCache.Clear();
        }
    }
}