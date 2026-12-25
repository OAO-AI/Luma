using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Luma
{
    /// <summary>
    /// WinForms application context that owns everything which is not the UI
    /// window: hidden message window (global hotkeys), tray icon, single
    /// instance wake event, system event hooks, and the Edge app window
    /// lifecycle / icon guard. The visible UI itself is the local web page
    /// hosted in an Edge app-mode window.
    /// </summary>
    public class LumaContext : ApplicationContext
    {
        private const int HK_BRIGHT_UP = 0x4C01;
        private const int HK_BRIGHT_DOWN = 0x4C02;
        private const int HK_WARM_DOWN = 0x4C03;
        private const int HK_WARM_UP = 0x4C04;
        private static readonly int[] HotIds = new int[] { HK_BRIGHT_UP, HK_BRIGHT_DOWN, HK_WARM_DOWN, HK_WARM_UP };
        private static readonly int[] Presets = new int[] { 25, 50, 75, 100 };

        private readonly AppCore app;
        private readonly HttpServer server;
        private readonly bool startSecondary;
        private readonly bool startMinimized;
        private readonly bool noTray;
        private readonly EventWaitHandle showEvent;
        private readonly WindowManager windows;

        private HiddenForm form;
        private NotifyIcon tray;
        private ContextMenuStrip trayMenu;
        private Icon trayIcon;
        private System.Windows.Forms.Timer watcher;
        private System.Windows.Forms.Timer reloadTimer;
        private Thread showThread;

        private IntPtr lastHwnd = IntPtr.Zero;
        private DateTime guardUntil = DateTime.MinValue;
        private DateTime nextIconCheck = DateTime.MinValue;
        private bool exiting;
        private bool balloonShown;
        // Watcher cadence: slow while no window exists, fast right after a window
        // appears (icon guard), then steady polling with icon checks every 4 s.
        private const int IdleWatchMs = 2500;
        private const int GuardWatchMs = 800;
        private const int SteadyWatchMs = 2000;
        private static readonly TimeSpan SteadyIconCheckEvery = TimeSpan.FromSeconds(4);

        private class HiddenForm : Form
        {
            public event Action<int> HotKey;

            public HiddenForm()
            {
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-32000, -32000);
                Size = new Size(1, 1);
                Text = "Luma Host";
            }

            protected override void SetVisibleCore(bool value)
            {
                // Never shown; the handle exists only for hotkeys/messages.
                base.SetVisibleCore(false);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW
                    return cp;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0312) // WM_HOTKEY
                {
                    Action<int> h = HotKey;
                    if (h != null) { try { h(m.WParam.ToInt32()); } catch { } }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        public LumaContext(AppCore app, HttpServer server, bool startSecondary, bool startMinimized,
            bool noTray, bool devInstance, EventWaitHandle showEvent)
        {
            this.app = app;
            this.server = server;
            this.startSecondary = startSecondary;
            this.startMinimized = startMinimized;
            this.noTray = noTray;
            this.showEvent = showEvent;
            this.windows = new WindowManager(server.Port, devInstance);
        }

        // ==================================================================
        // Start
        // ==================================================================
        public void Start()
        {
            form = new HiddenForm();
            form.HotKey += delegate(int id) { app.HandleHotKey(id); };
            IntPtr h = form.Handle; // force handle creation
            RegisterHotKeys(h);

            reloadTimer = new System.Windows.Forms.Timer();
            reloadTimer.Interval = 380;
            reloadTimer.Tick += delegate
            {
                reloadTimer.Stop();
                try { app.ReloadMonitors(); } catch { }
            };

            if (!noTray) BuildTray();

            try
            {
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            catch { }

            if (showEvent != null) StartShowListener();

            watcher = new System.Windows.Forms.Timer();
            watcher.Interval = IdleWatchMs;
            watcher.Tick += delegate { WatcherTick(); };
            watcher.Start();

            if (!startMinimized)
            {
                ShowWindow();
            }
        }

        // ==================================================================
        // Window show / focus / watcher
        // ==================================================================
        private void ShowWindow()
        {
            if (exiting) return;
            IntPtr hwnd = windows.EnsureWindow(startSecondary, true);
            if (hwnd != IntPtr.Zero)
            {
                BeginIconGuard(hwnd);
            }
        }

        private void BeginIconGuard(IntPtr hwnd)
        {
            lastHwnd = hwnd;
            guardUntil = DateTime.Now.AddMilliseconds(2600);
            nextIconCheck = DateTime.MinValue;
            if (watcher != null && watcher.Interval != GuardWatchMs) watcher.Interval = GuardWatchMs;
            windows.ApplyIcons(hwnd);
        }

        private void WatcherTick()
        {
            if (exiting) return;
            DateTime now = DateTime.Now;
            IntPtr hwnd = windows.FindWindow();
            if (hwnd != lastHwnd)
            {
                if (hwnd != IntPtr.Zero)
                {
                    BeginIconGuard(hwnd);
                }
                else
                {
                    bool wasOpen = lastHwnd != IntPtr.Zero;
                    lastHwnd = IntPtr.Zero;
                    if (watcher != null && watcher.Interval != IdleWatchMs) watcher.Interval = IdleWatchMs;
                    if (wasOpen && !balloonShown && tray != null)
                    {
                        balloonShown = true;
                        try
                        {
                            tray.ShowBalloonTip(2600, "Luma 仍在后台运行",
                                "单击托盘图标可重新打开窗口，右键选择“退出”可完全退出。", ToolTipIcon.None);
                        }
                        catch { }
                    }
                }
                return;
            }
            if (hwnd == IntPtr.Zero) return;
            if (now < guardUntil)
            {
                windows.ApplyIcons(hwnd);
                return;
            }
            if (watcher != null && watcher.Interval != SteadyWatchMs) watcher.Interval = SteadyWatchMs;
            if (now >= nextIconCheck)
            {
                nextIconCheck = now + SteadyIconCheckEvery;
                if (!windows.IconsMatch(hwnd)) windows.ApplyIcons(hwnd);
            }
        }

        // ==================================================================
        // Called from HTTP threads
        // ==================================================================
        public void RequestShowWindow()
        {
            HiddenForm f = form;
            if (f == null || f.IsDisposed) return;
            try { f.BeginInvoke((MethodInvoker)delegate { ShowWindow(); }); } catch { }
        }

        public void RequestQuit()
        {
            HiddenForm f = form;
            if (f == null || f.IsDisposed) return;
            try { f.BeginInvoke((MethodInvoker)QuitApp); } catch { }
        }

        // ==================================================================
        // Show event (second launch)
        // ==================================================================
        private void StartShowListener()
        {
            showThread = new Thread(delegate()
            {
                while (true)
                {
                    try { if (!showEvent.WaitOne()) continue; } catch { break; }
                    if (exiting) break;
                    HiddenForm f = form;
                    if (f == null || f.IsDisposed) break;
                    try { f.BeginInvoke((MethodInvoker)delegate { ShowWindow(); }); } catch { break; }
                }
            });
            showThread.IsBackground = true;
            showThread.Name = "LumaShow";
            showThread.Start();
        }

        // ==================================================================
        // Hotkeys
        // ==================================================================
        private void RegisterHotKeys(IntPtr hwnd)
        {
            try
            {
                uint mods = 0x0001 | 0x0002 | 0x0004; // ALT | CONTROL | SHIFT
                Native.RegisterHotKey(hwnd, HK_BRIGHT_UP, mods, 0x26);
                Native.RegisterHotKey(hwnd, HK_BRIGHT_DOWN, mods, 0x28);
                Native.RegisterHotKey(hwnd, HK_WARM_DOWN, mods, 0x25);
                Native.RegisterHotKey(hwnd, HK_WARM_UP, mods, 0x27);
            }
            catch { }
        }

        private void UnregisterHotKeys()
        {
            try
            {
                if (form == null || !form.IsHandleCreated) return;
                foreach (int id in HotIds) Native.UnregisterHotKey(form.Handle, id);
            }
            catch { }
        }

        // ==================================================================
        // Tray icon + menu
        // ==================================================================
        private void RefreshTrayIcon()
        {
            if (tray == null) return;
            try
            {
                int dpi = 96;
                try { uint d = Native.GetDpiForSystem(); if (d >= 72 && d <= 480) dpi = (int)d; }
                catch { int sm = Native.GetSystemMetrics(49); if (sm > 0) dpi = 96 * sm / 16; }
                int sz = (int)Math.Round(16.0 * dpi / 96.0);
                if (sz < 16) sz = 16;
                Icon ni = IconFactory.CreateAppIcon(sz);
                Icon old = trayIcon;
                trayIcon = ni;
                tray.Icon = ni;
                if (old != null) old.Dispose();
            }
            catch { }
        }

        private void BuildTray()
        {
            try
            {
                tray = new NotifyIcon();
                tray.Text = "Luma · 屏幕亮度控制";
                RefreshTrayIcon();
                tray.Visible = true;

                trayMenu = new ContextMenuStrip();
                trayMenu.ShowImageMargin = false;
                trayMenu.ShowCheckMargin = false;
                trayMenu.Renderer = new MinimalMenuRenderer();
                trayMenu.BackColor = Color.White;
                trayMenu.ForeColor = Theme.Text;
                Font menuFont = new Font("Microsoft YaHei UI", 9.4f, FontStyle.Regular);
                Font menuFontBold = new Font("Microsoft YaHei UI", 9.4f, FontStyle.Bold);
                trayMenu.Font = menuFont;
                trayMenu.Padding = new Padding(0, 4, 0, 4);

                ToolStripMenuItem open = new ToolStripMenuItem("打开 Luma");
                open.Font = menuFontBold;
                open.ForeColor = Theme.Text;
                open.Click += delegate { ShowWindow(); };
                trayMenu.Items.Add(open);
                trayMenu.Items.Add(new ToolStripSeparator());

                foreach (int pv in Presets)
                {
                    int v = pv;
                    ToolStripMenuItem mi = new ToolStripMenuItem("全部亮度  " + v + "%");
                    mi.ForeColor = Theme.Text;
                    mi.Click += delegate { app.SetAllBrightness(v); };
                    trayMenu.Items.Add(mi);
                }
                ToolStripMenuItem reset = new ToolStripMenuItem("重置全部");
                reset.ForeColor = Theme.Text;
                reset.Click += delegate { app.ResetAll(); };
                trayMenu.Items.Add(reset);

                trayMenu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem quit = new ToolStripMenuItem("退出 Luma");
                quit.ForeColor = Theme.Text;
                quit.Click += delegate { QuitApp(); };
                trayMenu.Items.Add(quit);

                tray.ContextMenuStrip = trayMenu;
                tray.MouseClick += delegate(object s, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Left) ShowWindow();
                };
            }
            catch { }
        }

        // ==================================================================
        // System events
        // ==================================================================
        private void PostUi(MethodInvoker action)
        {
            HiddenForm f = form;
            if (f == null || f.IsDisposed) return;
            try { f.BeginInvoke(action); } catch { }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            PostUi(delegate
            {
                RefreshTrayIcon();
                if (reloadTimer != null) { reloadTimer.Stop(); reloadTimer.Start(); }
            });
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock) PostUi(delegate { app.OnSessionResumed(); });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) PostUi(delegate { app.OnSessionResumed(); });
        }

        // ==================================================================
        // Quit / cleanup
        // ==================================================================
        private void QuitApp()
        {
            if (exiting) return;
            Cleanup();
            try { ExitThread(); } catch { }
        }

        /// <summary>Idempotent teardown; safe to call from Program's finally.</summary>
        public void Cleanup()
        {
            if (exiting) return;
            exiting = true;

            try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
            try { if (watcher != null) { watcher.Stop(); watcher.Dispose(); watcher = null; } } catch { }
            try { if (reloadTimer != null) { reloadTimer.Stop(); reloadTimer.Dispose(); reloadTimer = null; } } catch { }
            try { UnregisterHotKeys(); } catch { }
            try { windows.CloseWindow(); } catch { }
            try { Thread.Sleep(500); UiCache.Clean(System.IO.Path.Combine(Settings.DataDir, "ui-profile"), 4); } catch { }
            try { server.Stop(); } catch { }
            try { app.Shutdown(); } catch { }
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
            try { if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; } } catch { }
            try { if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; } } catch { }
            try { windows.Dispose(); } catch { }
            try { if (form != null) { form.Dispose(); form = null; } } catch { }
        }
    }
}