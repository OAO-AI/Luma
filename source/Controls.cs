using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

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

    public enum SliderStyle { Solid, Warm }

    /// <summary>Custom drawn slider: 0..100, rounded track, circular thumb.</summary>
    public class Slider : Control
    {
        private int val;
        private bool dragging;
        private bool hover;
        private SliderStyle style = SliderStyle.Solid;
        public float UiScale = 1f;

        public event EventHandler ValueChanged;

        public Slider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            BackColor = Color.White;
        }

        public SliderStyle Style
        {
            get { return style; }
            set { style = value; Invalidate(); }
        }

        public int Value
        {
            get { return val; }
            set
            {
                int v = value;
                if (v < 0) v = 0;
                if (v > 100) v = 100;
                if (v == val) return;
                val = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        public void SetValueSilent(int value)
        {
            int v = value;
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            if (v == val) return;
            val = v;
            Invalidate();
        }

        private float ThumbRadius
        {
            get { return (style == SliderStyle.Warm ? 7f : 8.2f) * UiScale; }
        }

        private float TrackHeight
        {
            get { return (style == SliderStyle.Warm ? 5f : 6f) * UiScale; }
        }

        private float TrackX0 { get { return ThumbRadius + 1f * UiScale; } }
        private float TrackX1 { get { return Width - ThumbRadius - 1f * UiScale; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(BackColor);

            float cy = Height / 2f;
            float x0 = TrackX0, x1 = TrackX1;
            if (x1 <= x0 + 1f) return;
            float th = TrackHeight;
            RectangleF track = new RectangleF(x0, cy - th / 2f, x1 - x0, th);
            float pos = x0 + (x1 - x0) * (val / 100f);

            if (!Enabled)
            {
                using (GraphicsPath tp = Theme.RoundRect(track, th / 2f))
                using (SolidBrush b = new SolidBrush(Theme.TrackDisabled))
                {
                    g.FillPath(b, tp);
                }
                return;
            }

            using (GraphicsPath tp = Theme.RoundRect(track, th / 2f))
            {
                if (style == SliderStyle.Warm)
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(new PointF(x0 - 1f, 0), new PointF(x1 + 1f, 0), Color.White, Color.White))
                    {
                        ColorBlend cb = new ColorBlend(4);
                        cb.Colors = new Color[] {
                            Color.FromArgb(0xB4, 0xCB, 0xF7),
                            Color.FromArgb(0xF2, 0xEF, 0xE8),
                            Color.FromArgb(0xFF, 0xD2, 0xA2),
                            Color.FromArgb(0xFF, 0x9A, 0x52)
                        };
                        cb.Positions = new float[] { 0f, 0.40f, 0.72f, 1f };
                        lb.InterpolationColors = cb;
                        g.FillPath(lb, tp);
                    }
                }
                else
                {
                    using (SolidBrush tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
                    GraphicsState st = g.Save();
                    g.SetClip(tp, CombineMode.Intersect);
                    using (SolidBrush fb = new SolidBrush(Theme.Ink))
                    {
                        float fillW = pos - x0;
                        if (fillW > 0.01f) g.FillRectangle(fb, x0 - 1f, cy - th / 2f - 1f, fillW + 1f, th + 2f);
                    }
                    g.Restore(st);
                }
            }

            // Thumb
            float tr = ThumbRadius;
            if (Focused || hover)
            {
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(Focused ? 30 : 18, 17, 17, 15)))
                {
                    g.FillEllipse(halo, pos - tr - 4f * UiScale, cy - tr - 4f * UiScale, (tr + 4f * UiScale) * 2f, (tr + 4f * UiScale) * 2f);
                }
            }
            if (!dragging)
            {
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(22, 0, 0, 0)))
                {
                    g.FillEllipse(sh, pos - tr, cy - tr + 1.2f * UiScale, tr * 2f, tr * 2f);
                }
            }
            using (SolidBrush wb = new SolidBrush(Color.White))
            {
                g.FillEllipse(wb, pos - tr, cy - tr, tr * 2f, tr * 2f);
            }
            using (Pen bp = new Pen(Theme.Ink, (style == SliderStyle.Warm ? 1.7f : 2f) * UiScale))
            {
                g.DrawEllipse(bp, pos - tr, cy - tr, tr * 2f, tr * 2f);
            }
        }

        private void UpdateFromX(int x)
        {
            float x0 = TrackX0, x1 = TrackX1;
            if (x1 <= x0) return;
            float t = (x - x0) / (x1 - x0);
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            Value = (int)Math.Round(t * 100f);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && Enabled)
            {
                Focus();
                dragging = true;
                Capture = true;
                UpdateFromX(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) UpdateFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging && e.Button == MouseButtons.Left)
            {
                dragging = false;
                Capture = false;
                Invalidate();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragging) { dragging = false; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled) return;
            int step = e.Delta > 0 ? 2 : -2;
            Value = val + step;
            HandledMouseEventArgs he = e as HandledMouseEventArgs;
            if (he != null) he.Handled = true;
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End || k == Keys.PageUp || k == Keys.PageDown) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled) return;
            int step = (e.Shift ? 5 : 1);
            switch (e.KeyCode)
            {
                case Keys.Left:
                case Keys.Down: Value = val - step; e.Handled = true; break;
                case Keys.Right:
                case Keys.Up: Value = val + step; e.Handled = true; break;
                case Keys.PageDown: Value = val - 10; e.Handled = true; break;
                case Keys.PageUp: Value = val + 10; e.Handled = true; break;
                case Keys.Home: Value = 0; e.Handled = true; break;
                case Keys.End: Value = 100; e.Handled = true; break;
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }
    }

    public enum PillStyle { Primary, Soft, Ghost, Chip, WinBtn, WinClose }

    /// <summary>Custom painted rounded button used for pills, chips and window buttons.</summary>
    public class PillButton : Control
    {
        private PillStyle style;
        private float radiusLogical;
        private float scale = 1f;
        private Font ownFont;
        private bool hover;
        private bool down;

        public PillButton(string text, PillStyle style, string fontName, float sizePx, FontStyle fontStyle, float radiusLogical, float scale)
        {
            this.style = style;
            this.radiusLogical = radiusLogical;
            this.scale = scale;
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            ownFont = new Font(fontName, Math.Max(1f, sizePx), fontStyle, GraphicsUnit.Pixel);
            Font = ownFont;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ownFont != null)
            {
                ownFont.Dispose();
                ownFont = null;
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.Clear(BackColor);

            Color bg, border, fg;
            ResolveColors(out bg, out border, out fg);

            float rad = radiusLogical < 0 ? Height / 2f : Math.Min(radiusLogical * scale, Height / 2f);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (GraphicsPath p = Theme.RoundRect(r, rad))
            {
                if (bg != Color.Transparent)
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                }
                if (border != Color.Transparent)
                {
                    using (Pen pen = new Pen(border, 1f)) g.DrawPath(pen, p);
                }
            }

            using (SolidBrush tb = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(Text, Font, tb, new RectangleF(0, 0, Width, Height), sf);
            }
        }

        private void ResolveColors(out Color bg, out Color border, out Color fg)
        {
            bg = Color.Transparent; border = Color.Transparent; fg = Theme.Text;
            switch (style)
            {
                case PillStyle.Primary:
                    bg = down ? Color.Black : (hover ? Color.FromArgb(0x2B, 0x2B, 0x28) : Theme.Ink);
                    fg = Color.White;
                    break;
                case PillStyle.Soft:
                    bg = down ? Color.FromArgb(0xEE, 0xEB, 0xE6) : (hover ? Theme.SoftHover : Color.White);
                    border = Color.FromArgb(0xE2, 0xDF, 0xD9);
                    fg = Theme.Text;
                    break;
                case PillStyle.Ghost:
                    bg = down ? Color.FromArgb(0xE7, 0xE4, 0xDE) : (hover ? Theme.ChipHover : Color.Transparent);
                    fg = Color.FromArgb(0x55, 0x53, 0x4E);
                    break;
                case PillStyle.Chip:
                    if (hover) { bg = Theme.Ink; border = Theme.Ink; fg = Color.White; }
                    else { bg = Theme.ChipBg; border = Theme.ChipBorder; fg = Color.FromArgb(0x3A, 0x38, 0x35); }
                    if (down && hover) { bg = Color.Black; }
                    break;
                case PillStyle.WinBtn:
                    bg = down ? Color.FromArgb(0xE3, 0xE0, 0xDA) : (hover ? Color.FromArgb(0xEC, 0xEA, 0xE5) : Color.Transparent);
                    fg = Color.FromArgb(0x3F, 0x3D, 0x39);
                    break;
                case PillStyle.WinClose:
                    if (hover || down) { bg = Theme.Danger; fg = Color.White; }
                    else { fg = Color.FromArgb(0x3F, 0x3D, 0x39); }
                    break;
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (down) { down = false; Invalidate(); } }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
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
