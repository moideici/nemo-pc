using System.Drawing;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Charte Nemo pour le menu de la zone de notification (WinForms) : fond carte, texte/traits encre (craie en
/// sombre), survol = fond Ciel avec texte encre, Atkinson Hyperlegible, trait 2 px. Repli propre sur Segoe UI.</summary>
internal static class TrayTheme
{
    private static PrivateFontCollection? _fonts;

    private static Color C(System.Windows.Media.Color c) => Color.FromArgb(c.R, c.G, c.B);

    public static Font MenuFont()
    {
        try
        {
            if (_fonts is null)
            {
                var fonts = new PrivateFontCollection();
                var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Fonts/AtkinsonHyperlegible-Regular.ttf"))!;
                using var ms = new MemoryStream();
                info.Stream.CopyTo(ms);
                var bytes = ms.ToArray();
                var ptr = Marshal.AllocCoTaskMem(bytes.Length); // volontairement jamais libéré : la collection le référence
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                fonts.AddMemoryFont(ptr, bytes.Length);
                _fonts = fonts;
            }
            return new Font(_fonts.Families[0], 11f, FontStyle.Regular, GraphicsUnit.Point);
        }
        catch (Exception ex)
        {
            Log.Warn("Police du menu indisponible, repli Segoe UI : " + ex.Message);
            return new Font("Segoe UI", 9.5f);
        }
    }

    public static Forms.ToolStripRenderer Renderer() => new NemoRenderer();

    private sealed class NemoColors : Forms.ProfessionalColorTable
    {
        private static Color Card => C(Charte.Card);
        public override Color ToolStripDropDownBackground => Card;
        public override Color ImageMarginGradientBegin => Card;
        public override Color ImageMarginGradientMiddle => Card;
        public override Color ImageMarginGradientEnd => Card;
        public override Color MenuBorder => C(Charte.Ink);
        public override Color MenuItemBorder => C(Charte.Ink);
        public override Color MenuItemSelected => C(Charte.Ciel);
        public override Color MenuItemSelectedGradientBegin => C(Charte.Ciel);
        public override Color MenuItemSelectedGradientEnd => C(Charte.Ciel);
        public override Color MenuItemPressedGradientBegin => C(Charte.Ciel);
        public override Color MenuItemPressedGradientMiddle => C(Charte.Ciel);
        public override Color MenuItemPressedGradientEnd => C(Charte.Ciel);
        public override Color CheckBackground => C(Charte.Vert);
        public override Color CheckSelectedBackground => C(Charte.Vert);
        public override Color CheckPressedBackground => C(Charte.Vert);
        public override Color SeparatorDark => C(Charte.Ink);
        public override Color SeparatorLight => Card;
    }

    private sealed class NemoRenderer : Forms.ToolStripProfessionalRenderer
    {
        public NemoRenderer() : base(new NemoColors()) { RoundedEdges = false; }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(C(Charte.Ink), 2);
            e.Graphics.DrawRectangle(pen, 1, 1, e.ToolStrip.Width - 2, e.ToolStrip.Height - 2);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var r = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);
            using var fill = new SolidBrush(C(Charte.Ciel));
            e.Graphics.FillRectangle(fill, r);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            // Paire fond/texte : survol = fond Ciel -> texte encre FIXE ; sinon texte du thème ; désactivé = atténué.
            e.TextColor = !e.Item.Enabled ? C(Charte.Muted) : e.Item.Selected ? C(Charte.EncreFixe) : C(Charte.Ink);
            // GDI (TextRenderer) ne voit pas les polices embarquées en mémoire : on dessine le texte en GDI+.
            using var brush = new SolidBrush(e.TextColor);
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                LineAlignment = StringAlignment.Center, HotkeyPrefix = System.Drawing.Text.HotkeyPrefix.None, Trimming = StringTrimming.EllipsisCharacter
            };
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            e.Graphics.DrawString(e.Text, e.TextFont ?? e.Item.Font, brush, new RectangleF(e.TextRectangle.X, e.TextRectangle.Y, e.TextRectangle.Width + 4, e.TextRectangle.Height), format);
        }

        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item is { Selected: true, Enabled: true } ? C(Charte.EncreFixe) : C(Charte.Ink);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var fill = new SolidBrush(C(Charte.Vert));
            using var pen = new Pen(C(Charte.Ink), 2);
            e.Graphics.FillRectangle(fill, r);
            e.Graphics.DrawRectangle(pen, r);
            using var tick = new Pen(C(Charte.EncreFixe), 2);
            e.Graphics.DrawLines(tick, new[] { new Point(r.X + 4, r.Y + r.Height / 2), new Point(r.X + r.Width / 2 - 1, r.Bottom - 5), new Point(r.Right - 4, r.Y + 4) });
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(C(Charte.Ink)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }
}
