using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Luma
{
    internal static class Cli
    {
        private static StreamWriter OutW;
        private static StreamWriter ErrW;

        private static void Out() { Out(""); }
        private static void Out(string s) { if (OutW != null) OutW.WriteLine(s); else Console.WriteLine(s); }
        private static void Err(string s) { if (ErrW != null) ErrW.WriteLine(s); else Console.Error.WriteLine(s); }

        public static int Run(string[] args)
        {
            try
            {
                if (Console.IsOutputRedirected)
                {
                    OutW = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                    OutW.AutoFlush = true;
                    ErrW = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false));
                    ErrW.AutoFlush = true;
                }
                else
                {
                    try { Native.AttachConsole(-1); } catch { }
                }
            }
            catch { }

            try
            {
                string cmd = args[0].ToLowerInvariant();
                if (cmd == "--help" || cmd == "-h" || cmd == "/?") { PrintHelp(); return 0; }
                if (cmd == "--version") { Out("Luma " + AppCore.Version); return 0; }
                if (cmd == "--list") return ListCmd(args);
                if (cmd == "--brightness") return SetCmd("brightness", args);
                if (cmd == "--contrast") return SetCmd("contrast", args);
                if (cmd == "--warmth") return SetCmd("warmth", args);
                if (cmd == "--mode") return ModeCmd(args);

                Err("luma: unknown option " + args[0]);
                PrintHelp();
                return 2;
            }
            catch (Exception ex)
            {
                try { Err("luma: " + ex.Message); } catch { }
                return 1;
            }
        }

        private static void PrintHelp()
        {
            Out("Luma " + AppCore.Version + " — 轻量屏幕亮度与显示参数控制");
            Out();
            Out("用法:");
            Out("  Luma.exe                              打开界面（关闭窗口后驻留托盘）");
            Out("  Luma.exe --screen secondary           在副屏打开界面（调试用）");
            Out("  Luma.exe --minimized                  启动后只驻留托盘，不打开界面窗口");
            Out("  Luma.exe --no-tray                    不创建托盘图标");
            Out("  Luma.exe --port <端口>                指定本地界面端口（默认 17895，被占用自动顺延）");
            Out("  Luma.exe --list [--json]              列出显示器、控制方式与当前数值");
            Out("  Luma.exe --brightness <all|序号> <0-100>   设置亮度（DDC/CI 或软件 Gamma）");
            Out("  Luma.exe --contrast   <all|序号> <0-100>   设置对比度（仅 DDC/CI 支持时）");
            Out("  Luma.exe --warmth     <all|序号> <0-100>   设置色温暖度（0=6500K, 100=2700K）");
            Out("  Luma.exe --mode       <序号> <宽>x<高>[@刷新率]  切换分辨率与刷新率（省略刷新率时取该分辨率最高值）");
            Out("  Luma.exe --version                    显示版本");
            Out();
            Out("界面由本机 127.0.0.1 上的内嵌页面提供，并在系统的 Microsoft Edge 应用窗口中打开。");
            Out("序号从 1 开始，与 --list 的输出一致。命令行修改会写入 Luma-data\\settings.ini。");
        }

        private static string Esc(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append(" ");
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string BackendName(DisplayInfo m)
        {
            if (m.UseDdcBrightness) return "ddc";
            if (!m.GammaOk) return "unavailable";
            if (m.BrightnessSupport == DdcSupport.Unsupported) return "unsupported";
            return "software";
        }

        private static int ListCmd(string[] args)
        {
            bool json = false;
            foreach (string a in args) if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) json = true;

            Settings st = Settings.Load();
            using (DisplayManager dm = new DisplayManager())
            {
                dm.Discover();
                dm.LoadSaved(st);
                dm.ProbeAllSync();

                if (json)
                {
                    StringBuilder sb = new StringBuilder();
                    sb.Append("{\"displays\":[");
                    for (int i = 0; i < dm.Monitors.Count; i++)
                    {
                        DisplayInfo m = dm.Monitors[i];
                        if (i > 0) sb.Append(",");
                        sb.Append("{");
                        sb.Append("\"index\":").Append(m.Index).Append(",");
                        sb.Append("\"name\":\"").Append(Esc(m.FriendlyName)).Append("\",");
                        sb.Append("\"device\":\"").Append(Esc(m.DeviceName)).Append("\",");
                        sb.Append("\"primary\":").Append(m.IsPrimary ? "true" : "false").Append(",");
                        sb.Append("\"width\":").Append(m.Width).Append(",");
                        sb.Append("\"height\":").Append(m.Height).Append(",");
                        sb.Append("\"refreshRate\":").Append(m.RefreshRate).Append(",");
                        sb.Append("\"backend\":\"").Append(BackendName(m)).Append("\",");
                        sb.Append("\"ddc\":{\"brightness\":").Append(m.DdcBrightness ? "true" : "false")
                          .Append(",\"contrast\":").Append(m.DdcContrast ? "true" : "false").Append("},");
                        sb.Append("\"brightness\":").Append(m.Brightness).Append(",");
                        sb.Append("\"contrast\":").Append(m.DdcContrast ? m.Contrast.ToString() : "null").Append(",");
                        sb.Append("\"warmth\":").Append(m.Warmth).Append(",");
                        sb.Append("\"kelvin\":").Append(DisplayManager.KelvinDisplay(m.Warmth));
                        sb.Append("}");
                    }
                    sb.Append("]}");
                    Out(sb.ToString());
                }
                else
                {
                    Out("idx  device          primary  resolution   backend   brightness  contrast  warmth         name");
                    foreach (DisplayInfo m in dm.Monitors)
                    {
                        string contrast = m.DdcContrast ? (m.Contrast + "%") : "-";
                        string warmth = m.Warmth + " (" + DisplayManager.KelvinDisplay(m.Warmth) + "K)";
                        Out(string.Format("{0,-4} {1,-15} {2,-8} {3,-12} {4,-9} {5,-10} {6,-9} {7,-14} {8}",
                            m.Index, m.DeviceName, m.IsPrimary ? "yes" : "no",
                            m.Width + "x" + m.Height + "@" + m.RefreshRate, BackendName(m),
                            m.Brightness + "%", contrast, warmth, m.FriendlyName));
                    }
                }
            }
            return 0;
        }

        private static int ModeCmd(string[] args)
        {
            if (args.Length < 3)
            {
                Err("用法: Luma.exe --mode <序号> <宽>x<高>[@刷新率]");
                return 2;
            }
            int idx;
            if (!int.TryParse(args[1], out idx))
            {
                Err("luma: 目标必须是显示器序号（1-N）");
                return 2;
            }
            string spec = args[2].Trim().ToLowerInvariant();
            int at = spec.IndexOf('@');
            string resPart = at >= 0 ? spec.Substring(0, at) : spec;
            int reqHz = 0;
            if (at >= 0)
            {
                if (!int.TryParse(spec.Substring(at + 1), out reqHz) || reqHz <= 0)
                {
                    Err("luma: 刷新率必须是正整数");
                    return 2;
                }
            }
            int x = resPart.IndexOf('x');
            int w, h;
            if (x <= 0 || !int.TryParse(resPart.Substring(0, x), out w) || !int.TryParse(resPart.Substring(x + 1), out h) || w <= 0 || h <= 0)
            {
                Err("luma: 分辨率格式应为 宽x高，例如 1920x1080 或 1920x1080@60");
                return 2;
            }

            using (DisplayManager dm = new DisplayManager())
            {
                dm.Discover();
                DisplayInfo target = null;
                foreach (DisplayInfo m in dm.Monitors) if (m.Index == idx) { target = m; break; }
                if (target == null)
                {
                    Err("luma: 找不到序号 " + idx + " 的显示器");
                    return 2;
                }
                int hz = reqHz;
                if (hz <= 0)
                {
                    foreach (DisplayModeInfo mi in target.Modes)
                    {
                        if (mi.Width == w && mi.Height == h && mi.RefreshRate > hz) hz = mi.RefreshRate;
                    }
                }
                if (hz <= 0 || !DisplayManager.ModeSupported(target, w, h, hz))
                {
                    Err("luma: 该显示器不支持 " + w + "x" + h + (reqHz > 0 ? "@" + reqHz : ""));
                    return 3;
                }
                int result;
                if (!DisplayManager.SetMode(target, w, h, hz, out result))
                {
                    Err("luma: 切换显示模式失败：" + DisplayManager.DescribeChangeResult(result));
                    return 3;
                }
                Out(string.Format("{0}  {1}  {2}  mode={3}x{4}@{5}Hz", target.Index, target.DeviceName, target.FriendlyName, w, h, hz));
                return 0;
            }
        }

        private static int SetCmd(string op, string[] args)
        {
            if (args.Length < 3)
            {
                Err("用法: Luma.exe --" + op + " <all|序号> <0-100>");
                return 2;
            }
            string target = args[1];
            int val;
            if (!int.TryParse(args[2], out val) || val < 0 || val > 100)
            {
                Err("luma: 数值必须是 0-100 的整数");
                return 2;
            }

            Settings st = Settings.Load();
            int rc = 0;
            using (DisplayManager dm = new DisplayManager())
            {
                dm.Discover();
                dm.LoadSaved(st);
                dm.ProbeAllSync();

                List<DisplayInfo> targets = new List<DisplayInfo>();
                if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
                {
                    targets.AddRange(dm.Monitors);
                }
                else
                {
                    int idx;
                    if (!int.TryParse(target, out idx))
                    {
                        Err("luma: 目标必须是 all 或显示器序号（1-" + dm.Monitors.Count + "）");
                        return 2;
                    }
                    foreach (DisplayInfo m in dm.Monitors) if (m.Index == idx) targets.Add(m);
                    if (targets.Count == 0)
                    {
                        Err("luma: 找不到序号 " + idx + " 的显示器");
                        return 2;
                    }
                }

                foreach (DisplayInfo m in targets)
                {
                    bool ok = true;
                    string extra = "";
                    if (op == "brightness")
                    {
                        m.UserTouched = true;
                        m.Brightness = val;
                        if (m.UseDdcBrightness)
                        {
                            int werr;
                            bool wok = DisplayManager.WriteDdcBrightnessWithRetry(m, 2, 200, out werr);
                            if (!wok)
                            {
                                m.DdcBrightness = false;
                                m.UseDdcBrightness = false;
                                if (DisplayManager.IsUnsupportedDdcError(werr)) m.BrightnessSupport = DdcSupport.Unsupported;
                                DisplayManager.ApplyGamma(m);
                                extra = DisplayManager.IsUnsupportedDdcError(werr)
                                    ? " (DDC not supported, fell back to software)"
                                    : " (DDC write failed, fell back to software)";
                                if (!m.GammaOk) { ok = false; extra = " (DDC failed, gamma unavailable)"; }
                            }
                        }
                        else
                        {
                            DisplayManager.ApplyGamma(m);
                            if (!m.GammaOk) { ok = false; extra = " (gamma unavailable on this display)"; }
                        }
                    }
                    else if (op == "contrast")
                    {
                        if (!m.DdcContrast)
                        {
                            ok = false;
                            extra = " (DDC/CI contrast not supported)";
                        }
                        else
                        {
                            m.UserTouched = true;
                            m.Contrast = val;
                            int werr;
                            if (!DisplayManager.WriteDdcContrastWithRetry(m, 2, 200, out werr))
                            {
                                if (DisplayManager.IsUnsupportedDdcError(werr))
                                {
                                    m.ContrastSupport = DdcSupport.Unsupported;
                                    m.DdcContrast = false;
                                    extra = " (DDC/CI contrast not supported)";
                                }
                                else
                                {
                                    extra = " (DDC write failed)";
                                }
                                ok = false;
                            }
                        }
                    }
                    else if (op == "warmth")
                    {
                        m.UserTouched = true;
                        m.Warmth = val;
                        DisplayManager.ApplyGamma(m);
                        if (!m.GammaOk) { ok = false; extra = " (gamma unavailable on this display)"; }
                    }

                    if (ok) st.Put(m);
                    if (ok) Out(string.Format("{0}  {1}  {2}  {3}={4}  backend={5}{6}",
                        m.Index, m.DeviceName, m.FriendlyName, op, val, BackendName(m), extra));
                    else
                    {
                        Err(string.Format("{0}  {1}  {2}: {3}{4}", m.Index, m.DeviceName, m.FriendlyName, op, extra));
                        rc = 3;
                    }
                }
                st.Save();
            }
            return rc;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0].StartsWith("-") && !IsGuiFlag(args[0]))
            {
                return Cli.Run(args);
            }

            bool secondary = false, minimized = false, noTray = false;
            int port = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--screen", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                    string.Equals(args[i + 1], "secondary", StringComparison.OrdinalIgnoreCase)) secondary = true;
                else if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) minimized = true;
                else if (string.Equals(a, "--no-window", StringComparison.OrdinalIgnoreCase)) minimized = true;
                else if (string.Equals(a, "--no-tray", StringComparison.OrdinalIgnoreCase)) noTray = true;
                else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int p;
                    if (int.TryParse(args[i + 1], out p) && p >= 1024 && p <= 65535) port = p;
                }
            }

            // LUMA_DEV_INSTANCE=1 lets a side-by-side development build run without
            // colliding with an already running copy (separate mutex / wake event / port).
            bool devInstance = Environment.GetEnvironmentVariable("LUMA_DEV_INSTANCE") == "1";
            string mutexName = devInstance ? "Local\\LumaDisplayControlDev" : "Local\\LumaDisplayControl";
            string eventName = devInstance ? "Local\\LumaShowDev" : "Local\\LumaShow";

            bool createdNew;
            Mutex mutex = new Mutex(true, mutexName, out createdNew);
            if (!createdNew)
            {
                SignalExisting(eventName);
                return 0;
            }

            AppCore app = null;
            HttpServer server = null;
            LumaContext ctx = null;
            EventWaitHandle showEvent = null;
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Settings settings = Settings.Load();
                app = new AppCore(settings);
                app.Start();

                server = new HttpServer(app);
                int preferred = port > 0 ? port : (devInstance ? 17995 : 17895);
                server.Start(preferred);

                try { showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName); }
                catch { }

                ctx = new LumaContext(app, server, secondary, minimized, noTray, devInstance, showEvent);
                server.ShowRequested = ctx.RequestShowWindow;
                server.QuitRequested = ctx.RequestQuit;
                ctx.Start();

                Application.Run(ctx);
            }
            catch (Exception ex)
            {
                try
                {
                    if (ctx == null)
                    {
                        if (server != null) server.Stop();
                        if (app != null) app.Dispose();
                        if (showEvent != null) showEvent.Dispose();
                    }
                }
                catch { }
                try { MessageBox.Show("Luma 启动失败：\n" + ex.Message, "Luma", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                catch { }
                return 1;
            }
            finally
            {
                try { if (ctx != null) ctx.Cleanup(); } catch { }
                try { if (server != null) server.Stop(); } catch { }
                try { if (app != null) app.Dispose(); } catch { }
                try { if (showEvent != null) showEvent.Dispose(); } catch { }
                try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
            }
            return 0;
        }

        private static bool IsGuiFlag(string a)
        {
            return string.Equals(a, "--screen", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--no-window", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--no-tray", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase);
        }

        private static void SignalExisting(string eventName)
        {
            for (int i = 0; i < 12; i++)
            {
                EventWaitHandle ev;
                try
                {
                    if (EventWaitHandle.TryOpenExisting(eventName, out ev))
                    {
                        try { ev.Set(); } finally { ev.Dispose(); }
                        return;
                    }
                }
                catch { }
                Thread.Sleep(40);
            }
        }
    }
}

