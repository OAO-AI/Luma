using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Luma
{
    internal class CardUi
    {
        public DisplayInfo Mon;
        public Rectangle Bounds;
        public Slider Bright;
        public Slider Contrast;
        public Slider Warm;
        public PillButton Reset;
        public PillButton[] Presets;
    }

    public class MainForm : Form
    {
        private const string VersionText = "1.0.0";
        private static readonly int[] Presets = new int[] { 25, 50, 75, 100 };
        private static readonly int[] HotIds = new int[] { 0x4C01, 0x4C02, 0x4C03, 0x4C04 };
        private const int HK_BRIGHT_UP = 0x4C01;
        private const int HK_BRIGHT_DOWN = 0x4C02;
        private const int HK_WARM_DOWN = 0x4C03;
        private const int HK_WARM_UP = 0x4C04;

        private static readonly Color[] HeroColors = new Color[] {
            Color.FromArgb(0xE3, 0xD8, 0xFC),
            Color.FromArgb(0xF5, 0xDF, 0xF0),
            Color.FromArgb(0xFF, 0xDC, 0xC9),
            Color.FromArgb(0xCF, 0xE4, 0xFF)
        };
        private static readonly float[] HeroStops = new float[] { 0f, 0.34f, 0.66f, 1f };

        private readonly bool startOnSecondary;
        private readonly Settings settings;
        private readonly EventWaitHandle showEvent;
        private readonly DisplayManager dm = new DisplayManager();

        private float S = 1f;
        private bool exiting;
        private bool syncMaster;
        private string notice;
        private DateTime noticeUntil = DateTime.MinValue;
        private string statusText = "";
        private bool balloonShown;

        // fonts
        private Font fBrand, fMicro, fMicroBold, fHeroTitle, fHeroSub, fBadge, fSection,
                      fCardName, fCardLabel, fMicroLight, fBig, fBigUnit, fSmallBold, fSmall,
                      fFooter, fVersion, fBadgeSmall, fMenu, fMenuBold;

        // layout
        private int titleH;
        private Rectangle heroRect, masterPanelRect, headerRect, footerRect;

        // controls
        private PillButton btnMin, btnClose, btnRefresh, btnExit;
        private Slider masterSlider;
        private PillButton[] masterPresets = new PillButton[4];
        private readonly List<CardUi> cards = new List<CardUi>();

        // timers / tray
        private System.Windows.Forms.Timer ddcTimer, saveTimer, reloadTimer, noticeTimer;
        private NotifyIcon tray;
        private ContextMenuStrip trayMenu;
        private Icon winIcon, winIconSmall, trayIcon;

        public MainForm(bool startOnSecondary, Settings settings, EventWaitHandle showEvent)
        {
            this.startOnSecondary = startOnSecondary;
            this.settings = settings;
            this.showEvent = showEvent;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            Text = "Luma";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            // Window / tray icons are created from the embedded multi-size Luma.ico
            // in ApplyWindowIcons() / RefreshTrayIcon() once the DPI is known.

            ddcTimer = new System.Windows.Forms.Timer();
            ddcTimer.Interval = 55;
            ddcTimer.Tick += OnDdcTick;

            saveTimer = new System.Windows.Forms.Timer();
            saveTimer.Interval = 650;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveConfigNow(); };

            reloadTimer = new System.Windows.Forms.Timer();
            reloadTimer.Interval = 380;
            reloadTimer.Tick += delegate { reloadTimer.Stop(); ReloadMonitors(); };

            noticeTimer = new System.Windows.Forms.Timer();
            noticeTimer.Interval = 1000;
            noticeTimer.Tick += delegate
            {
                if (notice == null || DateTime.Now >= noticeUntil)
                {
                    notice = null;
                    noticeTimer.Stop();
                    UpdateProbeStatus();
                }
            };
        }

        // ==================================================================
        // Lifecycle
        // ==================================================================
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                uint dpi = Native.GetDpiForWindow(Handle);
                S = dpi > 0 ? dpi / 96f : 1f;
            }
            catch { S = 1f; }
            if (S < 0.75f) S = 0.75f;
            if (S > 3f) S = 3f;
            ApplyWindowIcons();

            dm.Discover();
            dm.LoadSaved(settings);
            foreach (DisplayInfo m in dm.Monitors) DisplayManager.ApplyGamma(m);

            BuildFonts();
            BuildTray();
            RebuildUi();
            LayoutUi();
            PositionWindow();
            RegisterHotKeys();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            if (showEvent != null) StartShowListener();

            StartProbeThreads();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !exiting)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
            Cleanup();
        }

        private void Cleanup()
        {
            try { UnregisterHotKeys(); } catch { }
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch { }
            try { SaveConfigNow(); } catch { }
            try { dm.RestoreNeutral(); } catch { }
            try { dm.DisposeHandles(); } catch { }
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
            try { if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; } } catch { }
            DisposeFonts();
            try { if (winIcon != null) { winIcon.Dispose(); winIcon = null; } } catch { }
            try { if (winIconSmall != null) { winIconSmall.Dispose(); winIconSmall = null; } } catch { }
            try { if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; } } catch { }
        }

        private void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            Close();
        }

        private void HideToTray()
        {
            Hide();
            ScheduleSave();
            if (!balloonShown && tray != null)
            {
                balloonShown = true;
                try { tray.ShowBalloonTip(2600, "Luma 仍在后台运行", "单击托盘图标可重新打开窗口，右键选择“退出”可完全退出。", ToolTipIcon.None); }
                catch { }
            }
        }

        private void ShowFromTray()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            ClampPositionToScreens();
            Activate();
            try { Native.SetForegroundWindow(Handle); } catch { }
            Invalidate();
        }

        private void StartShowListener()
        {
            Thread t = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        if (!showEvent.WaitOne()) continue;
                    }
                    catch { break; }
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate { ShowFromTray(); });
                    }
                    catch { break; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ==================================================================
        // Window messages: hotkeys, DPI
        // ==================================================================
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = 2; // DWMWCP_ROUND
                Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312) // WM_HOTKEY
            {
                HandleHotKey(m.WParam.ToInt32());
                return;
            }
            if (m.Msg == 0x02E0) // WM_DPICHANGED
            {
                base.WndProc(ref m);
                try
                {
                    int dpi = ((int)((long)m.WParam) >> 16) & 0xFFFF;
                    if (dpi >= 72 && dpi <= 480)
                    {
                        S = dpi / 96f;
                        Native.RECT rc = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                        Bounds = new Rectangle(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                        ApplyWindowIcons();
                        BuildFonts();
                        RebuildUi();
                        LayoutUi();
                        Invalidate();
                    }
                }
                catch { }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < titleH)
            {
                Native.ReleaseCapture();
                Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN / HTCAPTION
            }
        }

        private void RegisterHotKeys()
        {
            uint mods = 0x0001 | 0x0002 | 0x0004; // ALT | CONTROL | SHIFT
            Native.RegisterHotKey(Handle, HK_BRIGHT_UP, mods, 0x26);
            Native.RegisterHotKey(Handle, HK_BRIGHT_DOWN, mods, 0x28);
            Native.RegisterHotKey(Handle, HK_WARM_DOWN, mods, 0x25);
            Native.RegisterHotKey(Handle, HK_WARM_UP, mods, 0x27);
        }

        private void UnregisterHotKeys()
        {
            foreach (int id in HotIds) Native.UnregisterHotKey(Handle, id);
        }

        private void HandleHotKey(int id)
        {
            if (masterSlider == null) return;
            if (id == HK_BRIGHT_UP) SetAllBrightness(Math.Min(100, masterSlider.Value + 5));
            else if (id == HK_BRIGHT_DOWN) SetAllBrightness(Math.Max(0, masterSlider.Value - 5));
            else if (id == HK_WARM_UP) AdjustAllWarmth(5);
            else if (id == HK_WARM_DOWN) AdjustAllWarmth(-5);
        }

        private void AdjustAllWarmth(int delta)
        {
            if (cards.Count == 0) return;
            int sum = 0;
            foreach (CardUi c in cards) sum += c.Mon.Warmth;
            int avg = (int)Math.Round((double)sum / cards.Count);
            int v = DisplayManager.ClampPct(avg + delta);
            foreach (CardUi c in cards)
            {
                DisplayInfo m = c.Mon;
                m.UserTouched = true;
                m.Warmth = v;
                c.Warm.SetValueSilent(v);
                DisplayManager.ApplyGamma(m);
                InvalidateCard(c);
            }
            ScheduleSave();
        }

        // ==================================================================
        // System events
        // ==================================================================
        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            PostUi(delegate { RefreshTrayIcon(); reloadTimer.Stop(); reloadTimer.Start(); });
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock) PostUi(delegate { ReapplyGammaAll(); });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) PostUi(delegate { ReapplyGammaAll(); });
        }

        private void PostUi(MethodInvoker action)
        {
            try
            {
                if (IsHandleCreated) BeginInvoke(action);
            }
            catch { }
        }

        private void ReapplyGammaAll()
        {
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (m.Dc != IntPtr.Zero) DisplayManager.ApplyGamma(m);
            }
        }

        // ==================================================================
        // Monitor discovery / probing
        // ==================================================================
        private void StartProbeThreads()
        {
            foreach (DisplayInfo m in dm.Monitors)
            {
                DisplayInfo mm = m;
                IntPtr hp = m.HPhysical;
                bool hasHp = m.HasPhysical;
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    ProbeResult pr = DisplayManager.ProbeDdc(hp, hasHp, DisplayManager.DDC_PROBE_RETRIES, DisplayManager.DDC_PROBE_RETRY_DELAY_MS, null);
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate { OnProbeDone(mm, pr); });
                    }
                    catch { }
                });
            }
            UpdateProbeStatus();
        }

        private void OnProbeDone(DisplayInfo m, ProbeResult pr)
        {
            if (dm.Monitors.IndexOf(m) < 0) return;
            DisplayManager.CompleteProbe(m, pr);
            if (m.UseDdcBrightness && (m.HasSaved || m.UserTouched)) m.PendingBright = true;
            if (m.DdcContrast && (m.HasSaved || m.UserTouched)) m.PendingContrast = true;
            if (m.PendingBright || m.PendingContrast) StartDdcTimer();
            DisplayManager.ApplyGamma(m);

            CardUi c = FindCard(m);
            if (c != null)
            {
                c.Bright.SetValueSilent(m.Brightness);
                c.Bright.Enabled = m.UseDdcBrightness || m.GammaOk;
                c.Contrast.SetValueSilent(m.Contrast);
                c.Contrast.Enabled = m.DdcContrast;
                c.Warm.SetValueSilent(m.Warmth);
                c.Warm.Enabled = m.GammaOk;
                InvalidateCard(c);
            }
            UpdateMasterFromMonitors();
            UpdateProbeStatus();
            ScheduleSave();
        }

        private CardUi FindCard(DisplayInfo m)
        {
            foreach (CardUi c in cards) if (c.Mon == m) return c;
            return null;
        }

        private void ReloadMonitors()
        {
            SyncSettingsFromMonitors();
            ddcTimer.Stop();
            notice = null;
            noticeTimer.Stop();
            dm.DisposeHandles();
            dm.Discover();
            dm.LoadSaved(settings);
            foreach (DisplayInfo m in dm.Monitors) DisplayManager.ApplyGamma(m);
            RebuildUi();
            LayoutUi();
            ClampPositionToScreens();
            StartProbeThreads();
            Invalidate();
        }

        private void UpdateProbeStatus()
        {
            int total = dm.Monitors.Count, pending = 0, ddc = 0, soft = 0;
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (!m.StateReady) pending++;
                else if (m.UseDdcBrightness) ddc++;
                else soft++;
            }
            if (notice != null && DateTime.Now < noticeUntil) statusText = notice;
            else if (pending > 0) statusText = "正在检测 DDC/CI 能力…";
            else statusText = total + " 台已连接 · 硬件 " + ddc + " · 软件 " + soft;
            if (IsHandleCreated) Invalidate(headerRect);
        }

        private void SetNotice(string text)
        {
            notice = text;
            noticeUntil = DateTime.Now.AddSeconds(7);
            noticeTimer.Stop();
            noticeTimer.Start();
            UpdateProbeStatus();
        }

        // ==================================================================
        // DDC write queue
        // ==================================================================
        private void StartDdcTimer()
        {
            ddcTimer.Stop();
            ddcTimer.Start();
        }

        private void OnDdcTick(object sender, EventArgs e)
        {
            ddcTimer.Stop();
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (m.PendingBright && m.DdcBrightness && m.HasPhysical)
                {
                    m.PendingBright = false;
                    IntPtr h = m.HPhysical;
                    int raw = (int)Math.Round(m.Brightness / 100.0 * m.DdcMaxB);
                    if (raw < 0) raw = 0;
                    if (raw > m.DdcMaxB) raw = m.DdcMaxB;
                    DisplayInfo mm = m;
                    uint val = (uint)raw;
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        bool ok = false;
                        try { ok = Native.SetVCPFeature(h, 0x10, val); }
                        catch { }
                        if (!ok) PostUi(delegate { HandleDdcFail(mm, 0x10); });
                    });
                }
                if (m.PendingContrast && m.DdcContrast && m.HasPhysical)
                {
                    m.PendingContrast = false;
                    IntPtr h = m.HPhysical;
                    int raw = (int)Math.Round(m.Contrast / 100.0 * m.DdcMaxC);
                    if (raw < 0) raw = 0;
                    if (raw > m.DdcMaxC) raw = m.DdcMaxC;
                    DisplayInfo mm = m;
                    uint val = (uint)raw;
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        bool ok = false;
                        try { ok = Native.SetVCPFeature(h, 0x12, val); }
                        catch { }
                        if (!ok) PostUi(delegate { HandleDdcFail(mm, 0x12); });
                    });
                }
            }
        }

        private void HandleDdcFail(DisplayInfo m, byte code)
        {
            if (dm.Monitors.IndexOf(m) < 0) return;
            if (code == 0x10)
            {
                if (!m.UseDdcBrightness) return;
                m.UseDdcBrightness = false;
                m.PendingBright = false;
                DisplayManager.ApplyGamma(m);
                SetNotice("DDC/CI 写入失败，已自动切换为软件调光");
            }
            else
            {
                if (!m.DdcContrast) return;
                m.DdcContrast = false;
                m.PendingContrast = false;
                SetNotice("对比度写入失败，已停用该显示器的 DDC 对比度");
            }
            CardUi c = FindCard(m);
            if (c != null)
            {
                c.Bright.Enabled = m.UseDdcBrightness || m.GammaOk;
                c.Contrast.Enabled = m.DdcContrast;
                InvalidateCard(c);
            }
            UpdateProbeStatus();
        }

        // ==================================================================
        // Value handlers
        // ==================================================================
        private void InvalidateCard(CardUi c)
        {
            Rectangle r = c.Bounds;
            r.Inflate(Px(6), Px(6));
            Invalidate(r);
        }

        private void ScheduleSave()
        {
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void SyncSettingsFromMonitors()
        {
            foreach (DisplayInfo m in dm.Monitors)
            {
                if (m.StateReady || m.UserTouched || m.HasSaved) settings.Put(m);
            }
        }

        private void SaveConfigNow()
        {
            SyncSettingsFromMonitors();
            if (IsHandleCreated) { settings.X = Left; settings.Y = Top; }
            settings.Save();
        }

        private void SetCardBrightness(CardUi c, int v)
        {
            DisplayInfo m = c.Mon;
            v = DisplayManager.ClampPct(v);
            m.UserTouched = true;
            m.Brightness = v;
            c.Bright.SetValueSilent(v);
            if (m.UseDdcBrightness) { m.PendingBright = true; StartDdcTimer(); }
            else { DisplayManager.ApplyGamma(m); }
            UpdateMasterFromMonitors();
            InvalidateCard(c);
            Invalidate(masterPanelRect);
            ScheduleSave();
        }

        private void OnCardContrast(CardUi c)
        {
            DisplayInfo m = c.Mon;
            m.UserTouched = true;
            m.Contrast = c.Contrast.Value;
            if (m.DdcContrast) { m.PendingContrast = true; StartDdcTimer(); }
            InvalidateCard(c);
            ScheduleSave();
        }

        private void OnCardWarm(CardUi c)
        {
            DisplayInfo m = c.Mon;
            m.UserTouched = true;
            m.Warmth = c.Warm.Value;
            DisplayManager.ApplyGamma(m);
            if (!m.GammaOk) c.Warm.Enabled = false;
            InvalidateCard(c);
            ScheduleSave();
        }

        private void ResetCard(CardUi c)
        {
            DisplayInfo m = c.Mon;
            m.UserTouched = true;
            m.Brightness = 100;
            m.Warmth = 0;
            if (m.DdcContrast) m.Contrast = 100;
            c.Bright.SetValueSilent(m.Brightness);
            c.Warm.SetValueSilent(0);
            c.Contrast.SetValueSilent(m.Contrast);
            if (m.UseDdcBrightness) { m.PendingBright = true; StartDdcTimer(); }
            DisplayManager.ApplyGamma(m);
            if (m.DdcContrast) { m.PendingContrast = true; StartDdcTimer(); }
            UpdateMasterFromMonitors();
            InvalidateCard(c);
            Invalidate(masterPanelRect);
            ScheduleSave();
        }

        private void OnMasterSliderChanged(object sender, EventArgs e)
        {
            if (syncMaster) return;
            ApplyMasterValue(masterSlider.Value);
        }

        private void SetAllBrightness(int v)
        {
            v = DisplayManager.ClampPct(v);
            if (masterSlider != null)
            {
                syncMaster = true;
                masterSlider.SetValueSilent(v);
                syncMaster = false;
            }
            ApplyMasterValue(v);
        }

        private void ApplyMasterValue(int v)
        {
            v = DisplayManager.ClampPct(v);
            foreach (CardUi c in cards)
            {
                DisplayInfo m = c.Mon;
                m.UserTouched = true;
                m.Brightness = v;
                c.Bright.SetValueSilent(v);
                if (m.UseDdcBrightness) { m.PendingBright = true; StartDdcTimer(); }
                else { DisplayManager.ApplyGamma(m); }
                InvalidateCard(c);
            }
            Invalidate(masterPanelRect);
            ScheduleSave();
        }

        private void UpdateMasterFromMonitors()
        {
            if (masterSlider == null) return;
            int sum = 0;
            foreach (CardUi c in cards) sum += c.Mon.Brightness;
            int avg = cards.Count > 0 ? (int)Math.Round((double)sum / cards.Count, MidpointRounding.AwayFromZero) : 100;
            syncMaster = true;
            masterSlider.SetValueSilent(avg);
            syncMaster = false;
            if (IsHandleCreated) Invalidate(masterPanelRect);
        }

        // ==================================================================
        // UI construction
        // ==================================================================
        private int Px(float logical)
        {
            return (int)Math.Round(logical * S);
        }

        private Font F(string family, float px, FontStyle fs)
        {
            return new Font(family, Math.Max(1f, px * S), fs, GraphicsUnit.Pixel);
        }

        private void BuildFonts()
        {
            DisposeFonts();
            fBrand = F(Theme.Ui, 15.5f, FontStyle.Bold);
            fMicro = F(Theme.Mono, 9.5f, FontStyle.Regular);
            fMicroBold = F(Theme.Mono, 9.5f, FontStyle.Bold);
            fHeroTitle = F(Theme.Ui, 33f, FontStyle.Bold);
            fHeroSub = F(Theme.Ui, 12.8f, FontStyle.Regular);
            fBadge = F(Theme.Ui, 11.2f, FontStyle.Regular);
            fSection = F(Theme.Ui, 15f, FontStyle.Bold);
            fCardName = F(Theme.Ui, 14f, FontStyle.Bold);
            fCardLabel = F(Theme.Ui, 12f, FontStyle.Bold);
            fMicroLight = F(Theme.Mono, 9f, FontStyle.Regular);
            fBig = F(Theme.Ui, 29f, FontStyle.Bold);
            fBigUnit = F(Theme.Ui, 12.5f, FontStyle.Regular);
            fSmallBold = F(Theme.Ui, 11.3f, FontStyle.Bold);
            fSmall = F(Theme.Ui, 10.5f, FontStyle.Regular);
            fFooter = F(Theme.Ui, 10.3f, FontStyle.Regular);
            fVersion = F(Theme.Mono, 8.5f, FontStyle.Regular);
            fBadgeSmall = F(Theme.Ui, 10.3f, FontStyle.Regular);
            fMenu = F(Theme.Ui, 12.5f, FontStyle.Regular);
            fMenuBold = F(Theme.Ui, 12.5f, FontStyle.Bold);
        }

        private void DisposeFonts()
        {
            Font[] all = new Font[] { fBrand, fMicro, fMicroBold, fHeroTitle, fHeroSub, fBadge, fSection,
                fCardName, fCardLabel, fMicroLight, fBig, fBigUnit, fSmallBold, fSmall, fFooter, fVersion, fBadgeSmall, fMenu, fMenuBold };
            foreach (Font f in all) { try { if (f != null) f.Dispose(); } catch { } }
            fBrand = fMicro = fMicroBold = fHeroTitle = fHeroSub = fBadge = fSection = null;
            fCardName = fCardLabel = fMicroLight = fBig = fBigUnit = fSmallBold = fSmall = null;
            fFooter = fVersion = fBadgeSmall = fMenu = fMenuBold = null;
        }

        private PillButton MakeBtn(string text, PillStyle style, Color back, string family, float px, FontStyle fs, float radiusLogical, EventHandler onClick)
        {
            PillButton b = new PillButton(text, style, family, px * S, fs, radiusLogical, S);
            b.BackColor = back;
            if (onClick != null) b.Click += onClick;
            return b;
        }

        private void DisposeChildren()
        {
            for (int i = Controls.Count - 1; i >= 0; i--)
            {
                Control c = Controls[i];
                Controls.RemoveAt(i);
                try { c.Dispose(); } catch { }
            }
        }

        private void RebuildUi()
        {
            SuspendLayout();
            DisposeChildren();
            cards.Clear();

            // Title bar buttons
            btnMin = MakeBtn("\uE921", PillStyle.WinBtn, Theme.Bg, Theme.IconFont, 12.5f, FontStyle.Regular, -1, delegate { HideToTray(); });
            btnClose = MakeBtn("\uE8BB", PillStyle.WinClose, Theme.Bg, Theme.IconFont, 12.5f, FontStyle.Regular, -1, delegate { HideToTray(); });
            Controls.Add(btnMin);
            Controls.Add(btnClose);

            // Section header
            btnRefresh = MakeBtn("重新检测", PillStyle.Soft, Theme.Bg, Theme.Ui, 10.8f, FontStyle.Regular, -1, delegate { ReloadMonitors(); });
            Controls.Add(btnRefresh);

            // Footer
            btnExit = MakeBtn("退出", PillStyle.Ghost, Theme.Bg, Theme.Ui, 10.3f, FontStyle.Regular, -1, delegate { ExitApp(); });
            Controls.Add(btnExit);

            // Master slider + presets
            masterSlider = new Slider();
            masterSlider.UiScale = S;
            masterSlider.BackColor = Color.White;
            masterSlider.SetValueSilent(100);
            masterSlider.ValueChanged += OnMasterSliderChanged;
            Controls.Add(masterSlider);

            for (int i = 0; i < Presets.Length; i++)
            {
                int pv = Presets[i];
                masterPresets[i] = MakeBtn(pv.ToString(), PillStyle.Chip, Color.White, Theme.Mono, 9.6f, FontStyle.Bold, 7f, delegate { SetAllBrightness(pv); });
                Controls.Add(masterPresets[i]);
            }

            // Display cards
            foreach (DisplayInfo m in dm.Monitors)
            {
                CardUi c = new CardUi();
                c.Mon = m;
                c.Presets = new PillButton[Presets.Length];

                c.Bright = new Slider();
                c.Bright.UiScale = S;
                c.Bright.BackColor = Color.White;
                c.Bright.SetValueSilent(m.Brightness);
                c.Bright.Enabled = m.UseDdcBrightness || m.GammaOk;
                CardUi cb = c;
                c.Bright.ValueChanged += delegate { SetCardBrightness(cb, cb.Bright.Value); };
                Controls.Add(c.Bright);

                c.Contrast = new Slider();
                c.Contrast.UiScale = S;
                c.Contrast.BackColor = Color.White;
                c.Contrast.SetValueSilent(m.Contrast);
                c.Contrast.Enabled = m.StateReady && m.DdcContrast;
                c.Contrast.ValueChanged += delegate { OnCardContrast(cb); };
                Controls.Add(c.Contrast);

                c.Warm = new Slider();
                c.Warm.UiScale = S;
                c.Warm.Style = SliderStyle.Warm;
                c.Warm.BackColor = Color.White;
                c.Warm.SetValueSilent(m.Warmth);
                c.Warm.Enabled = m.GammaOk;
                c.Warm.ValueChanged += delegate { OnCardWarm(cb); };
                Controls.Add(c.Warm);

                c.Reset = MakeBtn("重置", PillStyle.Ghost, Color.White, Theme.Ui, 10.5f, FontStyle.Regular, -1, delegate { ResetCard(cb); });
                Controls.Add(c.Reset);

                for (int i = 0; i < Presets.Length; i++)
                {
                    int pv = Presets[i];
                    c.Presets[i] = MakeBtn(pv.ToString(), PillStyle.Chip, Color.White, Theme.Mono, 9.4f, FontStyle.Bold, 7f, delegate { SetCardBrightness(cb, pv); });
                    Controls.Add(c.Presets[i]);
                }
                cards.Add(c);
            }

            ResumeLayout(false);
            UpdateMasterFromMonitors();
        }

        private void LayoutUi()
        {
            int pad = Px(28);
            int W = Px(980);
            titleH = Px(56);

            heroRect = new Rectangle(pad, Px(58), W - pad * 2, Px(192));
            int mpW = Px(312), mpH = Px(150);
            masterPanelRect = new Rectangle(heroRect.Right - Px(24) - mpW, heroRect.Y + Px(21), mpW, mpH);
            headerRect = new Rectangle(pad, Px(264), W - pad * 2, Px(30));

            int startY = Px(302);
            int cardW = W - pad * 2;
            int cardH = Px(158);
            int gap = Px(12);
            for (int i = 0; i < cards.Count; i++)
            {
                cards[i].Bounds = new Rectangle(pad, startY + i * (cardH + gap), cardW, cardH);
            }
            int contentBottom = cards.Count > 0 ? cards[cards.Count - 1].Bounds.Bottom : startY;
            footerRect = new Rectangle(pad, contentBottom + Px(14), cardW, Px(26));
            int totalH = footerRect.Bottom + Px(12);

            int maxH = 0;
            try { maxH = PickTargetScreen().WorkingArea.Height - Px(16); } catch { }
            if (maxH > 0 && totalH > maxH) totalH = maxH;
            int minH = Px(180);
            if (totalH < minH) totalH = minH;

            // --- titlebar buttons ---
            if (btnClose != null) btnClose.Bounds = new Rectangle(W - pad - Px(30), Px(13), Px(30), Px(30));
            if (btnMin != null) btnMin.Bounds = new Rectangle(W - pad - Px(30) - Px(36), Px(13), Px(30), Px(30));

            // --- header / footer buttons ---
            if (btnRefresh != null) btnRefresh.Bounds = new Rectangle(headerRect.Right - Px(92), headerRect.Y + Px(1), Px(92), Px(28));
            if (btnExit != null) btnExit.Bounds = new Rectangle(footerRect.Right - Px(50), footerRect.Y, Px(50), Px(26));

            // --- master slider + chips ---
            float inset = 9.2f * S;
            if (masterSlider != null)
            {
                int ix = Px(18);
                masterSlider.Bounds = new Rectangle(
                    masterPanelRect.X + ix - (int)Math.Round(inset),
                    masterPanelRect.Y + Px(76),
                    (masterPanelRect.Width - ix * 2) + (int)Math.Round(inset) * 2,
                    Px(28));
            }
            int chipGap = Px(6);
            int chipsAvail = masterPanelRect.Width - Px(36);
            int chipW = (chipsAvail - chipGap * 3) / 4;
            for (int i = 0; i < masterPresets.Length; i++)
            {
                if (masterPresets[i] == null) continue;
                masterPresets[i].Bounds = new Rectangle(masterPanelRect.X + Px(18) + i * (chipW + chipGap), masterPanelRect.Y + Px(112), chipW, Px(22));
            }

            // --- cards ---
            int insetPx = (int)Math.Round(inset);
            int cardInset = (int)Math.Round(8.1f * S);
            for (int i = 0; i < cards.Count; i++)
            {
                CardUi c = cards[i];
                int L = c.Bounds.Left, T = c.Bounds.Top;
                int mx = L + Px(306);
                c.Bright.Bounds = new Rectangle(mx - insetPx, T + Px(58), Px(328) + insetPx * 2, Px(30));
                for (int k = 0; k < c.Presets.Length; k++)
                {
                    if (c.Presets[k] == null) continue;
                    c.Presets[k].Bounds = new Rectangle(mx + k * (Px(52) + Px(6)), T + Px(102), Px(52), Px(24));
                }
                if (c.Reset != null) c.Reset.Bounds = new Rectangle(mx + Px(328) - Px(56), T + Px(102), Px(56), Px(24));
                int rx = L + Px(680);
                c.Contrast.Bounds = new Rectangle(rx - insetPx, T + Px(42), Px(222) + insetPx * 2, Px(24));
                c.Warm.Bounds = new Rectangle(rx - cardInset, T + Px(104), Px(222) + cardInset * 2, Px(24));
            }

            Size old = ClientSize;
            ClientSize = new Size(W, totalH);
            if (ClientSize != old) Invalidate();

            // Win10 fallback rounded corners via region
            try
            {
                if (Environment.OSVersion.Version.Build < 22000)
                {
                    using (GraphicsPath gp = Theme.RoundRect(new RectangleF(0, 0, Width, Height), 14f * S))
                    {
                        Region = new Region(gp);
                    }
                }
            }
            catch { }
        }

        private Screen PickTargetScreen()
        {
            try
            {
                if (startOnSecondary && Screen.AllScreens.Length > 1)
                {
                    foreach (Screen s in Screen.AllScreens)
                    {
                        if (!s.Primary) return s;
                    }
                }
                return Screen.PrimaryScreen;
            }
            catch { return Screen.PrimaryScreen; }
        }

        private bool IsVisibleOnAnyScreen(Rectangle rect)
        {
            try
            {
                long area = (long)rect.Width * rect.Height;
                if (area <= 0) return false;
                foreach (Screen s in Screen.AllScreens)
                {
                    Rectangle inter = Rectangle.Intersect(rect, s.WorkingArea);
                    long ia = (long)inter.Width * inter.Height;
                    if (ia > 0 && ia * 100 >= area * 55) return true;
                }
            }
            catch { }
            return false;
        }

        private void PositionWindow()
        {
            Rectangle sr = new Rectangle(settings.X, settings.Y, Width, Height);
            if (settings.X != int.MinValue && settings.Y != int.MinValue && IsVisibleOnAnyScreen(sr))
            {
                Location = new Point(settings.X, settings.Y);
                return;
            }
            Screen sc = PickTargetScreen();
            Rectangle wa = sc.WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
        }

        private void ClampPositionToScreens()
        {
            Rectangle r = new Rectangle(Left, Top, Width, Height);
            if (IsVisibleOnAnyScreen(r)) return;
            Screen sc = PickTargetScreen();
            Rectangle wa = sc.WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
        }

        // ==================================================================
        // Icons (embedded multi-size Luma.ico, exact pixel size per DPI)
        // ==================================================================
        private void ApplyWindowIcons()
        {
            try
            {
                int bigSz = (int)Math.Round(32.0 * S);
                int smallSz = (int)Math.Round(16.0 * S);
                if (bigSz < 16) bigSz = 16;
                if (smallSz < 16) smallSz = 16;
                Icon nb = IconFactory.CreateAppIcon(bigSz);
                Icon ns = IconFactory.CreateAppIcon(smallSz);
                Icon oldB = winIcon, oldS = winIconSmall;
                winIcon = nb;
                winIconSmall = ns;
                Icon = nb; // let WinForms track it as the form icon
                if (IsHandleCreated)
                {
                    Native.SendMessage(Handle, 0x0080, (IntPtr)1, nb.Handle);   // WM_SETICON, ICON_BIG
                    Native.SendMessage(Handle, 0x0080, (IntPtr)0, ns.Handle);   // WM_SETICON, ICON_SMALL
                }
                if (oldB != null) oldB.Dispose();
                if (oldS != null) oldS.Dispose();
            }
            catch { }
        }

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

        // ==================================================================
        // Tray icon + menu
        // ==================================================================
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
                trayMenu.Font = fMenu;
                trayMenu.Padding = new Padding(0, 4, 0, 4);

                ToolStripMenuItem open = new ToolStripMenuItem("打开 Luma");
                open.Font = fMenuBold;
                open.ForeColor = Theme.Text;
                open.Click += delegate { ShowFromTray(); };
                trayMenu.Items.Add(open);
                trayMenu.Items.Add(new ToolStripSeparator());

                foreach (int pv in Presets)
                {
                    int v = pv;
                    ToolStripMenuItem mi = new ToolStripMenuItem("全部亮度  " + v + "%");
                    mi.ForeColor = Theme.Text;
                    mi.Click += delegate { SetAllBrightness(v); };
                    trayMenu.Items.Add(mi);
                }
                ToolStripMenuItem reset = new ToolStripMenuItem("重置全部");
                reset.ForeColor = Theme.Text;
                reset.Click += delegate { foreach (CardUi c in cards) ResetCard(c); };
                trayMenu.Items.Add(reset);

                trayMenu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem quit = new ToolStripMenuItem("退出 Luma");
                quit.ForeColor = Theme.Text;
                quit.Click += delegate { ExitApp(); };
                trayMenu.Items.Add(quit);

                tray.ContextMenuStrip = trayMenu;
                tray.MouseClick += delegate(object s, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Left) ShowFromTray();
                };
            }
            catch { }
        }

        // ==================================================================
        // Painting helpers
        // ==================================================================
        private void DrawTextEx(Graphics g, string text, Font font, Color color, RectangleF rect, StringAlignment h, StringAlignment v, bool typo, bool ellipsis)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (StringFormat sf = typo ? (StringFormat)StringFormat.GenericTypographic.Clone() : new StringFormat())
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                if (ellipsis) sf.Trimming = StringTrimming.EllipsisCharacter;
                using (SolidBrush b = new SolidBrush(color))
                {
                    g.DrawString(text, font, b, rect, sf);
                }
            }
        }

        private void DrawTextC(Graphics g, string text, Font font, Color color, RectangleF rect, StringAlignment h)
        {
            DrawTextEx(g, text, font, color, rect, h, StringAlignment.Center, false, false);
        }

        private void DrawTextTop(Graphics g, string text, Font font, Color color, RectangleF rect, StringAlignment h)
        {
            DrawTextEx(g, text, font, color, rect, h, StringAlignment.Near, true, false);
        }

        private float MeasureTracked(Graphics g, string text, Font font, float tracking)
        {
            float w = 0f;
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                foreach (char ch in text)
                {
                    w += g.MeasureString(ch.ToString(), font, 1000, sf).Width + tracking;
                }
            }
            return Math.Max(0f, w - tracking);
        }

        private void DrawTracked(Graphics g, string text, Font font, Color color, float x, float y, float tracking)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (SolidBrush b = new SolidBrush(color))
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                float cx = x;
                foreach (char ch in text)
                {
                    string s = ch.ToString();
                    float w = g.MeasureString(s, font, 1000, sf).Width;
                    if (ch != ' ') g.DrawString(s, font, b, cx, y, sf);
                    cx += w + tracking;
                }
            }
        }

        private void DrawTrackedRight(Graphics g, string text, Font font, Color color, float right, float y, float tracking)
        {
            float w = MeasureTracked(g, text, font, tracking);
            DrawTracked(g, text, font, color, right - w, y, tracking);
        }

        private void DrawTrackedCentered(Graphics g, string text, Font font, Color color, float centerX, float y, float tracking)
        {
            float w = MeasureTracked(g, text, font, tracking);
            DrawTracked(g, text, font, color, centerX - w / 2f, y, tracking);
        }

        private void DrawSun(Graphics g, float cx, float cy, float size, Color col, float stroke)
        {
            using (SolidBrush b = new SolidBrush(col))
            {
                g.FillEllipse(b, cx - size * 0.135f, cy - size * 0.135f, size * 0.27f, size * 0.27f);
            }
            using (Pen p = new Pen(col, stroke))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    float r1 = size * 0.27f, r2 = size * 0.37f;
                    g.DrawLine(p, cx + (float)Math.Cos(a) * r1, cy + (float)Math.Sin(a) * r1,
                                  cx + (float)Math.Cos(a) * r2, cy + (float)Math.Sin(a) * r2);
                }
            }
        }

        private void DrawMonitorGlyph(Graphics g, RectangleF chip, Color ink)
        {
            float cx = chip.X + chip.Width / 2f, cy = chip.Y + chip.Height / 2f;
            float w = 19f * S, h = 12f * S;
            RectangleF scr = new RectangleF(cx - w / 2f, cy - h / 2f - 2.2f * S, w, h);
            using (Pen p = new Pen(ink, 1.7f * S))
            {
                p.LineJoin = LineJoin.Round;
                using (GraphicsPath gp = Theme.RoundRect(scr, 2.6f * S)) g.DrawPath(p, gp);
                g.DrawLine(p, cx, scr.Bottom + 0.4f * S, cx, scr.Bottom + 3.8f * S);
                g.DrawLine(p, cx - 5.5f * S, scr.Bottom + 3.8f * S, cx + 5.5f * S, scr.Bottom + 3.8f * S);
            }
        }

        // ==================================================================
        // Painting
        // ==================================================================
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.Clear(Theme.Bg);

            DrawTitlebar(g);
            DrawHero(g);
            DrawSectionHeader(g);
            foreach (CardUi c in cards) DrawCard(g, c);
            DrawFooter(g);
        }

        private void DrawTitlebar(Graphics g)
        {
            int cy = titleH / 2;
            float markS = 26f * S;
            RectangleF mark = new RectangleF(Px(28), cy - markS / 2f, markS, markS);
            using (GraphicsPath p = Theme.RoundRect(mark, 8f * S))
            using (SolidBrush b = new SolidBrush(Theme.Ink))
            {
                g.FillPath(b, p);
            }
            DrawSun(g, mark.X + markS / 2f, mark.Y + markS / 2f, markS, Color.White, 1.6f * S);

            float bx = mark.Right + Px(10);
            DrawTextC(g, "Luma", fBrand, Theme.Text, new RectangleF(bx, 0, Px(90), titleH), StringAlignment.Near);
            float lumaW = g.MeasureString("Luma", fBrand).Width;
            float microY = cy - fMicro.GetHeight(g) / 2f + 0.6f * S;
            DrawTracked(g, "DISPLAY CONTROL", fMicro, Theme.Faint, bx + lumaW + Px(10), microY, 1.7f * S);
        }

        private void DrawHero(Graphics g)
        {
            Rectangle r = heroRect;
            using (GraphicsPath clip = Theme.RoundRect(r, 22f * S))
            {
                GraphicsState st = g.Save();
                g.SetClip(clip, CombineMode.Replace);

                using (LinearGradientBrush lb = new LinearGradientBrush(new PointF(r.Left, r.Top), new PointF(r.Right, r.Bottom), Color.White, Color.White))
                {
                    ColorBlend cb = new ColorBlend(HeroColors.Length);
                    cb.Colors = HeroColors;
                    cb.Positions = HeroStops;
                    lb.InterpolationColors = cb;
                    g.FillRectangle(lb, r);
                }
                // soft highlights
                using (GraphicsPath gp = new GraphicsPath())
                {
                    gp.AddEllipse(r.Left - 70f * S, r.Top - 150f * S, 580f * S, 370f * S);
                    using (PathGradientBrush pgb = new PathGradientBrush(gp))
                    {
                        pgb.CenterColor = Color.FromArgb(110, 255, 255, 255);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        g.FillPath(pgb, gp);
                    }
                }
                using (GraphicsPath gp2 = new GraphicsPath())
                {
                    gp2.AddEllipse(r.Right - 420f * S, r.Bottom - 200f * S, 520f * S, 360f * S);
                    using (PathGradientBrush pgb = new PathGradientBrush(gp2))
                    {
                        pgb.CenterColor = Color.FromArgb(75, 255, 255, 255);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        g.FillPath(pgb, gp2);
                    }
                }
                g.Restore(st);
            }

            // Badge pill
            string badge = "本地控制 · 免安装 · 零依赖";
            SizeF bs = g.MeasureString(badge, fBadge);
            float bh = 28f * S;
            float textXOff = Px(12) + 6f * S + Px(7);
            float bw = textXOff + bs.Width + Px(14);
            RectangleF br = new RectangleF(r.X + 30f * S, r.Y + 26f * S, bw, bh);
            using (GraphicsPath bp = Theme.RoundRect(br, bh / 2f))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(205, 255, 255, 255))) g.FillPath(b, bp);
                using (Pen p = new Pen(Color.FromArgb(70, 255, 255, 255), 1f)) g.DrawPath(p, bp);
            }
            float bcy = br.Y + bh / 2f, dr = 3f * S;
            using (SolidBrush db = new SolidBrush(Theme.Green)) g.FillEllipse(db, br.X + Px(12), bcy - dr, dr * 2f, dr * 2f);
            DrawTextC(g, badge, fBadge, Color.FromArgb(0x2E, 0x2C, 0x29), new RectangleF(br.X + textXOff, br.Y, bs.Width + 6f * S, bh), StringAlignment.Near);

            // Headline + subtitle + micro
            DrawTextC(g, "把屏幕调到刚刚好。", fHeroTitle, Theme.Text, new RectangleF(r.X + 30f * S, r.Y + 62f * S, r.Width - 380f * S, 48f * S), StringAlignment.Near);
            DrawTextC(g, "DDC/CI 硬件亮度优先，Gamma 软件调光兜底。所有调节都在本机完成。", fHeroSub, Theme.Body, new RectangleF(r.X + 30f * S, r.Y + 116f * S, r.Width - 390f * S, 22f * S), StringAlignment.Near);
            DrawTracked(g, "DDC/CI  ·  GAMMA RAMP  ·  PORTABLE", fMicroLight, Color.FromArgb(0x72, 0x6F, 0x67), r.X + 30f * S, r.Y + 148f * S, 1.3f * S);

            // Master panel
            Rectangle mp = masterPanelRect;
            using (GraphicsPath sp = Theme.RoundRect(new RectangleF(mp.X + 1f * S, mp.Y + 3f * S, mp.Width, mp.Height), 16f * S))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(20, 40, 30, 20)))
            {
                g.FillPath(sb, sp);
            }
            using (GraphicsPath pp = Theme.RoundRect(mp, 16f * S))
            {
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillPath(b, pp);
                using (Pen p = new Pen(Color.FromArgb(0xF0, 0xEA, 0xE2), 1f)) g.DrawPath(p, pp);
            }
            float px = mp.X, py = mp.Y;
            DrawTextC(g, "全部屏幕", fSmallBold, Theme.Text, new RectangleF(px + Px(18), py + Px(12), Px(120), Px(22)), StringAlignment.Near);
            DrawTrackedRight(g, "MASTER", fMicroLight, Theme.Faint, px + mp.Width - Px(18), py + Px(18), 1.2f * S);

            int mv = masterSlider != null ? masterSlider.Value : 100;
            string mvStr = mv.ToString();
            DrawTextTop(g, mvStr, fBig, Theme.Ink, new RectangleF(px + Px(16), py + Px(33), Px(90), Px(40)), StringAlignment.Near);
            float numW = g.MeasureString(mvStr, fBig).Width;
            DrawTextC(g, "%", fBigUnit, Theme.Muted, new RectangleF(px + Px(16) + numW - Px(1), py + Px(49), Px(30), Px(20)), StringAlignment.Near);
            DrawTextC(g, "平均亮度", fSmall, Theme.Muted, new RectangleF(px + mp.Width - Px(18) - Px(80), py + Px(45), Px(80), Px(20)), StringAlignment.Far);
        }

        private void DrawSectionHeader(Graphics g)
        {
            Rectangle hr = headerRect;
            DrawTextC(g, "显示器", fSection, Theme.Text, new RectangleF(hr.X, hr.Y, Px(80), hr.Height), StringAlignment.Near);
            float sw = g.MeasureString("显示器", fSection).Width;
            string cnt = dm.Monitors.Count.ToString("00");
            SizeF cs = g.MeasureString(cnt, fMicroBold);
            float cw = Math.Max(Px(28), cs.Width + Px(14)), ch = Px(20);
            RectangleF cr = new RectangleF(hr.X + sw + Px(6), hr.Y + (hr.Height - ch) / 2f, cw, ch);
            using (GraphicsPath cp = Theme.RoundRect(cr, 6f * S))
            using (SolidBrush cb = new SolidBrush(Color.FromArgb(0xEC, 0xE9, 0xE3)))
            {
                g.FillPath(cb, cp);
            }
            DrawTextC(g, cnt, fMicroBold, Color.FromArgb(0x5E, 0x5B, 0x55), cr, StringAlignment.Center);

            bool hasNotice = notice != null && DateTime.Now < noticeUntil;
            float right = btnRefresh != null ? btnRefresh.Left - Px(12) : hr.Right;
            float left = hr.X + Px(140);
            DrawTextC(g, statusText ?? "", fBadgeSmall, hasNotice ? Theme.Notice : Theme.Muted, new RectangleF(left, hr.Y, Math.Max(10f, right - left), hr.Height), StringAlignment.Far);
        }

        private void DrawModeBadge(Graphics g, float x, float y, DisplayInfo m)
        {
            string text;
            Color dot;
            if (!m.StateReady) { text = "检测 DDC/CI 能力…"; dot = Theme.Faint; }
            else if (m.UseDdcBrightness) { text = "DDC/CI · 硬件控制"; dot = Theme.Green; }
            else if (!m.GammaOk) { text = "Gamma 不可用"; dot = Theme.Danger; }
            else { text = "软件调光 · Gamma"; dot = Theme.Amber; }

            SizeF ts = g.MeasureString(text, fBadgeSmall);
            float h = 24f * S;
            float padL = Px(10), dotGap = Px(7);
            float w = padL + 6f * S + dotGap + ts.Width + Px(10);
            RectangleF r = new RectangleF(x, y, w, h);
            using (GraphicsPath p = Theme.RoundRect(r, h / 2f))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xFA, 0xF9, 0xF7))) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.Hairline, 1f)) g.DrawPath(pen, p);
            }
            float cy = y + h / 2f, dr = 3f * S;
            using (SolidBrush db = new SolidBrush(dot)) g.FillEllipse(db, x + padL, cy - dr, dr * 2f, dr * 2f);
            DrawTextC(g, text, fBadgeSmall, Theme.Body, new RectangleF(x + padL + 6f * S + dotGap, y, ts.Width + 6f * S, h), StringAlignment.Near);
        }

        private void DrawCard(Graphics g, CardUi c)
        {
            Rectangle r = c.Bounds;
            DisplayInfo m = c.Mon;
            float sf = S;

            using (GraphicsPath sp = Theme.RoundRect(new RectangleF(r.X + 1f * sf, r.Y + 3f * sf, r.Width - 2f * sf, r.Height), 18f * sf))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(10, 30, 25, 15)))
            {
                g.FillPath(sb, sp);
            }
            using (GraphicsPath p = Theme.RoundRect(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 18f * sf))
            {
                using (SolidBrush b = new SolidBrush(Theme.CardBg)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.CardBorder, 1f)) g.DrawPath(pen, p);
            }

            int L = r.X, T = r.Y;

            // icon chip
            RectangleF chip = new RectangleF(L + 22f * sf, T + 20f * sf, 40f * sf, 40f * sf);
            using (GraphicsPath cp = Theme.RoundRect(chip, 12f * sf))
            using (SolidBrush cb = new SolidBrush(Color.FromArgb(0xF4, 0xF2, 0xED)))
            {
                g.FillPath(cb, cp);
            }
            DrawMonitorGlyph(g, chip, Theme.Ink);

            // identity
            string micro = "DISPLAY " + m.Index.ToString("00") + (m.IsPrimary ? " · 主屏" : "");
            DrawTracked(g, micro, fMicro, Theme.Muted, L + 74f * sf, T + 21f * sf, 0.5f * sf);
            DrawTextEx(g, m.FriendlyName, fCardName, Theme.Text, new RectangleF(L + 73f * sf, T + 33f * sf, 198f * sf, 23f * sf), StringAlignment.Near, StringAlignment.Center, false, true);
            DrawTextC(g, m.Width + " × " + m.Height, fMicroLight, Theme.Muted, new RectangleF(L + 74f * sf, T + 58f * sf, 198f * sf, 16f * sf), StringAlignment.Near);
            DrawModeBadge(g, L + 22f * sf, T + 96f * sf, m);

            // dividers
            using (Pen dv = new Pen(Theme.Divider, 1f))
            {
                float x1 = L + 284f * sf + 0.5f;
                float x2 = L + 658f * sf + 0.5f;
                g.DrawLine(dv, x1, T + 22f * sf, x1, r.Bottom - 22f * sf);
                g.DrawLine(dv, x2, T + 22f * sf, x2, r.Bottom - 22f * sf);
            }

            // middle: brightness
            float mx = L + 306f * sf;
            float mw = 328f * sf;
            DrawTextC(g, "亮度", fCardLabel, Theme.Text, new RectangleF(mx, T + 18f * sf, 50f * sf, 22f * sf), StringAlignment.Near);
            DrawTracked(g, "BRIGHTNESS", fMicroLight, Theme.Faint, mx + 36f * sf, T + 24f * sf, 1f * sf);
            DrawTextTop(g, m.Brightness.ToString(), fBig, Theme.Ink, new RectangleF(mx + mw - Px(24) - 110f * sf, T + 11f * sf, 110f * sf, 40f * sf), StringAlignment.Far);
            DrawTextC(g, "%", fBigUnit, Theme.Muted, new RectangleF(mx + mw - Px(24), T + 27f * sf, Px(24), 20f * sf), StringAlignment.Far);

            // right column labels
            float rx = L + 680f * sf;
            float rw = 222f * sf;
            DrawTextC(g, "对比度", fCardLabel, Theme.Text, new RectangleF(rx, T + 16f * sf, 80f * sf, 22f * sf), StringAlignment.Near);
            string cval;
            Color ccol = Theme.Body;
            bool cbold = false;
            if (!m.StateReady) { cval = "检测中…"; ccol = Theme.Faint; }
            else if (!m.DdcContrast) { cval = "DDC/CI 不支持"; ccol = Theme.Faint; }
            else { cval = m.Contrast + "%"; cbold = true; }
            DrawTextC(g, cval, cbold ? fSmallBold : fSmall, ccol, new RectangleF(rx + rw - 120f * sf, T + 15f * sf, 120f * sf, 22f * sf), StringAlignment.Far);

            DrawTextC(g, "色温", fCardLabel, Theme.Text, new RectangleF(rx, T + 78f * sf, 80f * sf, 22f * sf), StringAlignment.Near);
            string wval = m.GammaOk ? DisplayManager.KelvinDisplay(m.Warmth) + "K" : "不可用";
            DrawTextC(g, wval, fSmallBold, m.GammaOk ? Theme.Body : Theme.Faint, new RectangleF(rx + rw - 120f * sf, T + 77f * sf, 120f * sf, 22f * sf), StringAlignment.Far);
        }

        private void DrawFooter(Graphics g)
        {
            Rectangle fr = footerRect;
            DrawTextC(g, "Ctrl + Alt + Shift + ↑ / ↓  调节亮度    ·    ← / →  调节色温", fFooter, Theme.Body, new RectangleF(fr.X, fr.Y, Px(560), fr.Height), StringAlignment.Near);
            float vx = (btnExit != null ? btnExit.Left : fr.Right) - Px(12);
            float vy = fr.Y + (fr.Height - fVersion.GetHeight(g)) / 2f;
            DrawTrackedRight(g, "LUMA " + VersionText, fVersion, Theme.Faint, vx, vy, 1.2f * S);
        }
    }

    internal class MinimalMenuRenderer : ToolStripProfessionalRenderer
    {
        public MinimalMenuRenderer() : base(new MinimalColorTable()) { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Color.White)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(Theme.Hairline, 1f)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                using (GraphicsPath p = Theme.RoundRect(r, 6f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xF1, 0xEF, 0xEA)))
                {
                    g.FillPath(b, p);
                }
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (Pen p = new Pen(Theme.Divider, 1f))
            {
                int y = e.Item.Height / 2;
                e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
            }
        }
    }

    internal class MinimalColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder { get { return Theme.Hairline; } }
        public override Color ToolStripDropDownBackground { get { return Color.White; } }
        public override Color ImageMarginGradientBegin { get { return Color.White; } }
        public override Color ImageMarginGradientMiddle { get { return Color.White; } }
        public override Color ImageMarginGradientEnd { get { return Color.White; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(0xF1, 0xEF, 0xEA); } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
    }
}


