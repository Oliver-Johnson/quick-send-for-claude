// ---------------------------------------------------------------------------
// Drawing LaTeX maths on Linux, with Avalonia. Maths.cs (shared with Windows)
// reads the TeX and lays it out; this measures glyphs for it and draws the
// result.
//
// Windows uses Cambria Math, which Linux doesn't have. This uses the first
// OpenType maths font it finds: STIX Two Math, Latin Modern Math, a TeX Gyre
// maths font, Libertinus Math or DejaVu Math TeX Gyre. If none is installed
// as a system font, it loads Latin Modern Math from TeX Live, which anyone
// writing LaTeX is likely to have. To use another, set QUICK_SEND_MATH_FONT
// to the font file's path.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace ClaudeQuickSend
{
    internal static class TexMath
    {
        // Maths fonts' letters are smaller than Inter's: scale formulas so
        // their x-height matches the text around them.
        private static double scale;

        private static double Scale
        {
            get
            {
                if (scale == 0)
                {
                    scale = 1.07;
                    try
                    {
                        double math = Fonts.Measure("x", 100, MFont.Math).Up;
                        double text = Fonts.InkHeight("x", Look.TextFont, 100);
                        if (math > 1 && text > 1) scale = Math.Max(1.0, Math.Min(1.3, text / math));
                    }
                    catch (Exception ex)
                    {
                        Program.Log(ex);
                    }
                }
                return scale;
            }
        }

        // An element showing the formula, sitting on the text's baseline, or
        // null if it couldn't be typeset.
        public static Control Inline(string tex, double textSize, IBrush brush)
        {
            return Build(tex, textSize, brush, false);
        }

        public static Control Display(string tex, double textSize, IBrush brush)
        {
            return Build(tex, textSize, brush, true);
        }

        public static MathView Build(string tex, double textSize, IBrush brush, bool display)
        {
            if (string.IsNullOrEmpty(tex) || tex.Trim().Length == 0) return null;
            try
            {
                MNode node = new TexParser(tex).ParseFormula();
                var layout = new MathLayout(textSize * Scale);
                MBox box = layout.Layout(node, display ? MathLayout.D : MathLayout.T);
                if (box.W <= 0) return null;
                return new MathView(box, brush);
            }
            catch (Exception ex)
            {
                Program.Log(new Exception("Couldn't typeset: " + tex, ex));
                return null;
            }
        }
    }

    // Draws a laid-out formula.
    internal sealed class MathView : Control
    {
        private readonly MBox box;
        private readonly IBrush brush;
        private IBrush back, strike;
        private double pad, above, below, strikeAt, strikeWidth;

        public MathView(MBox box, IBrush brush)
        {
            this.box = box;
            this.brush = brush;
            // Where the formula's baseline is, so it lines up with the text.
            TextBlock.SetBaselineOffset(this, box.A);
        }

        // Ink above and below the baseline.
        public double Ascent
        {
            get { return box.A; }
        }

        public double Descent
        {
            get { return box.D; }
        }

        // Picks the formula out like the words around it in a diff: a
        // coloured band behind it, from 'above' the baseline to 'below' it
        // (or the formula's own height if that's more), and for cut text a
        // line through it.
        public void Mark(IBrush background, IBrush strikeBrush, double above, double below, double textSize)
        {
            back = background;
            strike = strikeBrush;
            pad = background != null ? 1.5 : 0;
            this.above = Math.Max(above, box.A);
            this.below = Math.Max(below, box.D);
            strikeAt = 0.3 * textSize;
            strikeWidth = Math.Max(1, 0.07 * textSize);
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            return new Size(Math.Max(0, box.W) + 2 * pad, Math.Max(0, box.A + box.D));
        }

        public override void Render(DrawingContext dc)
        {
            double w = Math.Max(0, box.W) + 2 * pad;
            if (back != null) dc.DrawRectangle(back, null, new Rect(0, box.A - above, w, above + below));
            using (dc.PushTransform(Matrix.CreateTranslation(pad, 0)))
            {
                foreach (MOp op in box.Ops) op.Draw(dc, box.A, brush);
            }
            if (strike != null) dc.DrawRectangle(strike, null, new Rect(0, box.A - strikeAt - strikeWidth / 2, w, strikeWidth));
        }
    }

    internal static partial class TexSpans
    {
        // The formula in a match, typeset; null if it couldn't be.
        public static MathView Typeset(Match m, double textSize, IBrush brush)
        {
            if (m.Groups["display"].Success) return TexMath.Build(m.Groups["display"].Value, textSize, brush, true);
            if (m.Groups["inline"].Success) return TexMath.Build(m.Groups["inline"].Value, textSize, brush, false);
            if (m.Groups["bare"].Success) return TexMath.Build(m.Groups["bare"].Value, textSize, brush, false);
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // Glyph measurements, for the layout in Maths.cs
    // -----------------------------------------------------------------------
    internal static class Fonts
    {
        // Maths fonts, best first, each with the text font that goes with it.
        private static readonly string[,] Pairs =
        {
            { "STIX Two Math", "STIX Two Text" },
            { "Latin Modern Math", "Latin Modern Roman" },
            { "TeX Gyre Termes Math", "TeX Gyre Termes" },
            { "TeX Gyre Pagella Math", "TeX Gyre Pagella" },
            { "Libertinus Math", "Libertinus Serif" },
            { "DejaVu Math TeX Gyre", "DejaVu Serif" },
            { "Cambria Math", "Cambria" },
            { "Noto Sans Math", "Noto Serif" }
        };

        private static Typeface mathFace, textFace, boldFace, italicFace;
        private static readonly Dictionary<string, Metrics> cache = new Dictionary<string, Metrics>();

        private static void Choose()
        {
            if (mathFace.FontFamily != null) return;
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (FontFamily f in FontManager.Current.SystemFonts) installed.Add(f.Name);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
            FontFamily math = null, text = null;
            // A maths font file of your choice, e.g. STIXTwoMath-Regular.otf.
            string chosen = Environment.GetEnvironmentVariable("QUICK_SEND_MATH_FONT");
            if (!string.IsNullOrEmpty(chosen) && File.Exists(chosen)) math = FromFile(chosen);
            for (int i = 0; i < Pairs.GetLength(0) && math == null; i++)
            {
                if (!installed.Contains(Pairs[i, 0])) continue;
                math = new FontFamily(Pairs[i, 0]);
                if (installed.Contains(Pairs[i, 1])) text = new FontFamily(Pairs[i, 1]);
            }
            if (math == null) math = TexLiveMathFont();
            if (math == null) math = new FontFamily("DejaVu Serif, Noto Serif, Liberation Serif, serif");
            // A maths font has ordinary letters too; bold and italic are then
            // made from them.
            if (text == null) text = math;
            mathFace = new Typeface(math, FontStyle.Normal, FontWeight.Normal);
            textFace = new Typeface(text, FontStyle.Normal, FontWeight.Normal);
            boldFace = new Typeface(text, FontStyle.Normal, FontWeight.Bold);
            italicFace = new Typeface(text, FontStyle.Italic, FontWeight.Normal);
        }

        // Latin Modern Math from TeX Live, loaded from its file when it isn't
        // installed as a system font.
        private static FontFamily TexLiveMathFont()
        {
            try
            {
                string path = null;
                string found;
                if (Shell.Has("kpsewhich") && Shell.Run("kpsewhich", out found, "latinmodern-math.otf")) path = found.Trim();
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    foreach (string candidate in new[]
                    {
                        "/usr/share/texmf/fonts/opentype/public/lm-math/latinmodern-math.otf",
                        "/usr/share/texlive/texmf-dist/fonts/opentype/public/lm-math/latinmodern-math.otf",
                        "/usr/share/texmf-dist/fonts/opentype/public/lm-math/latinmodern-math.otf"
                    })
                    {
                        if (File.Exists(candidate))
                        {
                            path = candidate;
                            break;
                        }
                    }
                }
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                return FromFile(path);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                return null;
            }
        }

        private static FontFamily FromFile(string path)
        {
            try
            {
                var collection = new FileFontCollection(new Uri("fonts:QuickSendMath"));
                string family = collection.Load(path);
                if (family == null) return null;
                FontManager.Current.AddFontCollection(collection);
                return new FontFamily("fonts:QuickSendMath#" + family);
            }
            catch (Exception ex)
            {
                Program.Log(new Exception("Couldn't load the maths font " + path, ex));
                return null;
            }
        }

        public static FormattedText Format(string text, double size, MFont font, IBrush brush)
        {
            Choose();
            return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(font), size, brush);
        }

        public static Metrics Measure(string text, double size, MFont font)
        {
            string key = text + "\u0001" + size.ToString("R", CultureInfo.InvariantCulture) + "\u0001" + (int)font;
            Metrics m;
            lock (cache)
            {
                if (cache.TryGetValue(key, out m)) return m;
            }
            FormattedText ft = Format(text, size, font, Brushes.Black);
            m.Advance = ft.WidthIncludingTrailingWhitespace;
            Geometry geometry = ft.BuildGeometry(new Point(0, 0));
            Rect ink = geometry != null ? geometry.Bounds : default(Rect);
            if (ink.Width <= 0 && ink.Height <= 0)
            {
                m.Up = m.Down = 0;
                m.Left = 0;
                m.Right = m.Advance;
            }
            else
            {
                m.Up = ft.Baseline - ink.Top;
                m.Down = ink.Bottom - ft.Baseline;
                m.Left = ink.Left;
                m.Right = ink.Right;
            }
            lock (cache)
            {
                if (cache.Count > 4000) cache.Clear();
                cache[key] = m;
            }
            return m;
        }

        // How far a letter's ink reaches above the baseline in another font.
        public static double InkHeight(string text, FontFamily family, double size)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family), size, Brushes.Black);
            Geometry g = ft.BuildGeometry(new Point(0, 0));
            return g == null ? 0 : ft.Baseline - g.Bounds.Top;
        }

        private static Typeface Face(MFont font)
        {
            switch (font)
            {
                case MFont.Text: return textFace;
                case MFont.TextBold: return boldFace;
                case MFont.TextItalic: return italicFace;
                default: return mathFace;
            }
        }
    }

    // A font loaded from a file rather than installed on the system.
    internal sealed class FileFontCollection : FontCollectionBase
    {
        private readonly Uri key;

        public FileFontCollection(Uri key)
        {
            this.key = key;
        }

        public override Uri Key
        {
            get { return key; }
        }

        // Adds the font in the file; its family name, or null if it couldn't.
        public string Load(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                GlyphTypeface face;
                if (!TryAddGlyphTypeface(stream, out face) || face == null) return null;
                return face.FamilyName;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Drawing the glyphs, rules and strokes a layout is made of
    // -----------------------------------------------------------------------
    internal abstract partial class MOp
    {
        public abstract void Draw(DrawingContext dc, double baseline, IBrush brush);
    }

    internal sealed partial class TextOp
    {
        private FormattedText formatted;

        protected override MOp Copy()
        {
            var o = (TextOp)MemberwiseClone();
            o.formatted = null;
            return o;
        }

        public override void Draw(DrawingContext dc, double baseline, IBrush brush)
        {
            if (formatted == null) formatted = Fonts.Format(Text, Size, Font, brush);
            double y = baseline - Y;
            bool scaled = SX != 1 || SY != 1;
            Matrix m = scaled
                ? Matrix.CreateTranslation(-X, -y) * Matrix.CreateScale(SX, SY) * Matrix.CreateTranslation(X, y)
                : Matrix.Identity;
            using (dc.PushTransform(m))
            using (dc.PushOpacity(Faint ? 0.6 : 1))
            {
                dc.DrawText(formatted, new Point(X, y - formatted.Baseline));
            }
        }
    }

    internal sealed partial class RuleOp
    {
        public override void Draw(DrawingContext dc, double baseline, IBrush brush)
        {
            if (W <= 0 || H <= 0) return;
            dc.DrawRectangle(brush, null, new Rect(X, baseline - Y - H, W, H));
        }
    }

    internal sealed partial class LineOp
    {
        public override void Draw(DrawingContext dc, double baseline, IBrush brush)
        {
            if (Points == null || Points.Length < 2) return;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext g = geometry.Open())
            {
                g.BeginFigure(new Point(X + Points[0].X, baseline - Y - Points[0].Y), false);
                for (int k = 1; k < Points.Length; k++)
                {
                    g.LineTo(new Point(X + Points[k].X, baseline - Y - Points[k].Y));
                }
                g.EndFigure(false);
            }
            var pen = new Pen(brush, Thickness, null, PenLineCap.Round, PenLineJoin.Round);
            dc.DrawGeometry(null, pen, geometry);
        }
    }
}
