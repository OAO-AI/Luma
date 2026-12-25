using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace Luma
{
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0xF7, 0xF6, 0xF3);
        public static readonly Color Ink = Color.FromArgb(0x11, 0x11, 0x0F);
        public static readonly Color Text = Color.FromArgb(0x1E, 0x1E, 0x1B);
        public static readonly Color Body = Color.FromArgb(0x4A, 0x48, 0x43);
        public static readonly Color Muted = Color.FromArgb(0x77, 0x74, 0x6D);
        public static readonly Color Faint = Color.FromArgb(0x93, 0x90, 0x89);
        public static readonly Color Hairline = Color.FromArgb(0xEA, 0xE7, 0xE1);
        public static readonly Color Divider = Color.FromArgb(0xEF, 0xED, 0xE8);
        public static readonly Color CardBg = Color.White;
        public static readonly Color CardBorder = Color.FromArgb(0xE8, 0xE5, 0xDF);
        public static readonly Color ChipBg = Color.FromArgb(0xFB, 0xFA, 0xF8);
        public static readonly Color ChipBorder = Color.FromArgb(0xE6, 0xE3, 0xDD);
        public static readonly Color ChipHover = Color.FromArgb(0xF1, 0xEF, 0xEA);
        public static readonly Color SoftHover = Color.FromArgb(0xF7, 0xF5, 0xF2);
        public static readonly Color Track = Color.FromArgb(0xE8, 0xE5, 0xDF);
        public static readonly Color TrackDisabled = Color.FromArgb(0xEF, 0xEC, 0xE7);
        public static readonly Color Green = Color.FromArgb(0x1F, 0x9D, 0x62);
        public static readonly Color Amber = Color.FromArgb(0xD9, 0x77, 0x06);
        public static readonly Color Danger = Color.FromArgb(0xE5, 0x48, 0x4D);
        public static readonly Color Notice = Color.FromArgb(0xB4, 0x53, 0x09);

        public static readonly string Ui = PickFont("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI");
        public static readonly string Mono = PickFont("Cascadia Mono", "Consolas", "Courier New");
        public static readonly string IconFont = PickFont("Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol");

        private static string PickFont(params string[] names)
        {
            try
            {
                InstalledFontCollection col = new InstalledFontCollection();
                List<string> have = new List<string>();
                foreach (FontFamily f in col.Families) have.Add(f.Name);
                foreach (string n in names)
                {
                    if (have.Contains(n)) return n;
                }
            }
            catch { }
            return "Segoe UI";
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (radius <= 0.01f) { p.AddRectangle(r); return p; }
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    internal static class IconFactory
    {
        private static byte[] icoBytes;
        private static bool icoTried;

        private static byte[] LoadIcoBytes()
        {
            if (icoTried) return icoBytes;
            icoTried = true;
            try
            {
                using (Stream s = typeof(IconFactory).Assembly.GetManifestResourceStream("Luma.Luma.ico"))
                {
                    if (s == null) return null;
                    byte[] buf = new byte[s.Length];
                    int read = 0;
                    while (read < buf.Length)
                    {
                        int n = s.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read != buf.Length) Array.Resize(ref buf, read);
                    icoBytes = buf;
                }
            }
            catch { icoBytes = null; }
            return icoBytes;
        }

        /// <summary>
        /// App icon at an exact pixel size. Uses the embedded multi-size Luma.ico
        /// (pixel-snapped designs for 16-56 px, so tray/taskbar stay crisp at any DPI);
        /// falls back to vector drawing only if the resource is missing.
        /// </summary>
        public static Icon CreateAppIcon(int size)
        {
            byte[] b = LoadIcoBytes();
            if (b != null)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(b))
                    using (Icon tmp = new Icon(ms, new Size(size, size)))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                catch { }
            }
            return CreateVectorIcon(size);
        }

        private static Icon CreateVectorIcon(int size)
        {
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);

                    RectangleF box = new RectangleF(size * 0.02f, size * 0.02f, size * 0.96f, size * 0.96f);
                    using (GraphicsPath p = Theme.RoundRect(box, size * 0.24f))
                    using (SolidBrush b = new SolidBrush(Theme.Ink))
                    {
                        g.FillPath(b, p);
                    }

                    float cx = size / 2f, cy = size / 2f;
                    float cr = size * 0.13f;
                    using (SolidBrush wb = new SolidBrush(Color.White))
                    {
                        g.FillEllipse(wb, cx - cr, cy - cr, cr * 2f, cr * 2f);
                    }
                    using (Pen pen = new Pen(Color.White, Math.Max(1.15f, size * 0.06f)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        for (int i = 0; i < 8; i++)
                        {
                            double a = i * Math.PI / 4.0;
                            float r1 = size * 0.265f, r2 = size * 0.355f;
                            g.DrawLine(pen, cx + (float)Math.Cos(a) * r1, cy + (float)Math.Sin(a) * r1,
                                            cx + (float)Math.Cos(a) * r2, cy + (float)Math.Sin(a) * r2);
                        }
                    }
                }
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    Native.DestroyIcon(h);
                }
            }
        }
    }
}