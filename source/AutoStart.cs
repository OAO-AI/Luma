using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace Luma
{
    /// <summary>
    /// Per-user auto-start via HKCU\...\Run (no administrator rights needed).
    /// Registers the current executable with --minimized so logon starts Luma
    /// silently in the notification area.
    /// </summary>
    public static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Luma";

        public static string ExecutablePath()
        {
            try { return System.Reflection.Assembly.GetExecutingAssembly().Location; }
            catch { return ""; }
        }

        public static string ExpectedCommand()
        {
            string exe = ExecutablePath();
            if (string.IsNullOrEmpty(exe)) return "";
            return "\"" + exe + "\" --minimized";
        }

        public static string ReadRegistered()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (k == null) return null;
                    object v = k.GetValue(ValueName);
                    return v as string;
                }
            }
            catch { return null; }
        }

        public static Dictionary<string, object> Snapshot()
        {
            string expected = ExpectedCommand();
            string registered = ReadRegistered();
            bool supported = expected.Length > 0;
            bool matches = supported && !string.IsNullOrEmpty(registered) &&
                string.Equals(registered, expected, StringComparison.OrdinalIgnoreCase);

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["supported"] = supported;
            d["enabled"] = matches;
            d["registered"] = registered;
            d["command"] = expected;
            d["stale"] = !string.IsNullOrEmpty(registered) && !matches;
            return d;
        }

        public static bool SetEnabled(bool enabled, out string error)
        {
            error = null;
            try
            {
                string expected = ExpectedCommand();
                if (expected.Length == 0)
                {
                    error = "无法确定当前程序路径";
                    return false;
                }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null)
                    {
                        error = "无法打开当前用户的启动项";
                        return false;
                    }
                    if (enabled) k.SetValue(ValueName, expected, RegistryValueKind.String);
                    else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "写入开机启动项失败：" + ex.Message;
                return false;
            }
        }
    }
}