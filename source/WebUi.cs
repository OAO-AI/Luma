using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace Luma
{
    /// <summary>Loads the embedded web UI and icon assets from the exe.</summary>
    internal static class WebUi
    {
        private static string indexHtml;
        private static string stylesCss;
        private static string appJs;
        private static byte[] icoBytes;
        private static bool loaded;

        private static byte[] ReadResource(string name)
        {
            try
            {
                Assembly asm = typeof(WebUi).Assembly;
                using (Stream s = asm.GetManifestResourceStream(name))
                {
                    if (s == null) return null;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        private static string ReadText(string name)
        {
            byte[] b = ReadResource(name);
            if (b == null) return "";
            return Encoding.UTF8.GetString(b);
        }

        private static void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            indexHtml = ReadText("Luma.web.index.html");
            stylesCss = ReadText("Luma.web.styles.css");
            appJs = ReadText("Luma.web.app.js");
            icoBytes = ReadResource("Luma.Luma.ico");
        }

        public static string IndexHtml(string token)
        {
            EnsureLoaded();
            string html = indexHtml.Replace("__LUMA_TOKEN__", token);
            // Dev builds run under their own window title so they can be
            // debugged beside a production instance without clashing.
            try
            {
                if (Environment.GetEnvironmentVariable("LUMA_DEV_INSTANCE") == "1")
                {
                    html = html.Replace("<title>Luma — 显示控制</title>",
                        "<title>Luma Dev — 显示控制</title>");
                }
            }
            catch { }
            return html;
        }

        public static string StylesCss()
        {
            EnsureLoaded();
            return stylesCss;
        }

        public static string AppJs()
        {
            EnsureLoaded();
            return appJs;
        }

        public static byte[] IcoBytes()
        {
            EnsureLoaded();
            return icoBytes;
        }
    }
}