using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Luma
{
    /// <summary>
    /// Flat, hairline-bordered context menu renderer used by the tray menu.
    /// (Moved out of the retired legacy MainForm.cs; behavior unchanged.)
    /// </summary>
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