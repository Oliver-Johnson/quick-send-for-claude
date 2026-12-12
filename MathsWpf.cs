// ---------------------------------------------------------------------------
// Drawing LaTeX maths on Windows, with WPF and Cambria Math (which Windows
// includes). Maths.cs reads the TeX and lays it out; this draws the result.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClaudeQuickSend
{
    internal static class TexMath
    {
        // Cambria Math's letters are a little smaller than Segoe UI's.
        private const double Scale = 1.07;

        // An element showing the formula, sitting on the text's baseline, or
        // null if it couldn't be typeset.
        public static FrameworkElement Inline(string tex, double textSize, Brush brush)
        {
            return Build(tex, textSize, brush, false);
        }

        public static FrameworkElement Display(string tex, double textSize, Brush brush)
        {
            return Build(tex, textSize, brush, true);
        }

        public static MathView Build(string tex, double textSize, Brush brush, bool display)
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
    internal sealed class MathView : FrameworkElement
    {
        private readonly MBox box;
        private readonly Brush brush;
        private Brush back, strike;
        private double pad, above, below, strikeAt, strikeWidth;

        public MathView(MBox box, Brush brush)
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
        public void Mark(Brush background, Brush strikeBrush, double above, double below, double textSize)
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

        protected override void OnRender(DrawingContext dc)
        {
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double w = Math.Max(0, box.W) + 2 * pad;
            if (back != null) dc.DrawRectangle(back, null, new Rect(0, box.A - above, w, above + below));
            if (pad > 0) dc.PushTransform(new TranslateTransform(pad, 0));
            foreach (MOp op in box.Ops) op.Draw(dc, box.A, brush, ppd);
            if (pad > 0) dc.Pop();
            if (strike != null) dc.DrawRectangle(strike, null, new Rect(0, box.A - strikeAt - strikeWidth / 2, w, strikeWidth));
        }
    }

    internal static partial class TexSpans
    {
        // The formula in a match, typeset; null if it couldn't be.
        public static MathView Typeset(Match m, double textSize, Brush brush)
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
        private static readonly Typeface MathFace = new Typeface(new FontFamily("Cambria Math"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly FontFamily TextFamily = new FontFamily("Cambria");
        private static readonly Typeface TextFace = new Typeface(TextFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface BoldFace = new Typeface(TextFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface ItalicFace = new Typeface(TextFamily, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
        private static readonly Dictionary<string, Metrics> cache = new Dictionary<string, Metrics>();

        public static FormattedText Format(string text, double size, MFont font, Brush brush, double ppd)
        {
            return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(font),
                size, brush, null, TextFormattingMode.Ideal, ppd);
        }

        public static Metrics Measure(string text, double size, MFont font)
        {
            string key = text + "\u0001" + size.ToString("R", CultureInfo.InvariantCulture) + "\u0001" + (int)font;
            Metrics m;
            lock (cache)
            {
                if (cache.TryGetValue(key, out m)) return m;
            }
            FormattedText ft = Format(text, size, font, Brushes.Black, 1.0);
            m.Advance = ft.WidthIncludingTrailingWhitespace;
            Rect ink = ft.BuildGeometry(new Point(0, 0)).Bounds;
            if (ink.IsEmpty)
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

        private static Typeface Face(MFont font)
        {
            switch (font)
            {
                case MFont.Text: return TextFace;
                case MFont.TextBold: return BoldFace;
                case MFont.TextItalic: return ItalicFace;
                default: return MathFace;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Drawing the glyphs, rules and strokes a layout is made of
    // -----------------------------------------------------------------------
    internal abstract partial class MOp
    {
        public abstract void Draw(DrawingContext dc, double baseline, Brush brush, double ppd);
    }

    internal sealed partial class TextOp
    {
        private FormattedText formatted;
        private double formattedPpd;

        protected override MOp Copy()
        {
            var o = (TextOp)MemberwiseClone();
            o.formatted = null;
            return o;
        }

        public override void Draw(DrawingContext dc, double baseline, Brush brush, double ppd)
        {
            if (formatted == null || formattedPpd != ppd)
            {
                formatted = Fonts.Format(Text, Size, Font, brush, ppd);
                formattedPpd = ppd;
            }
            double y = baseline - Y;
            bool scaled = SX != 1 || SY != 1;
            if (scaled) dc.PushTransform(new ScaleTransform(SX, SY, X, y));
            if (Faint) dc.PushOpacity(0.6);
            dc.DrawText(formatted, new Point(X, y - formatted.Baseline));
            if (Faint) dc.Pop();
            if (scaled) dc.Pop();
        }
    }

    internal sealed partial class RuleOp
    {
        public override void Draw(DrawingContext dc, double baseline, Brush brush, double ppd)
        {
            if (W <= 0 || H <= 0) return;
            dc.DrawRectangle(brush, null, new Rect(X, baseline - Y - H, W, H));
        }
    }

    internal sealed partial class LineOp
    {
        public override void Draw(DrawingContext dc, double baseline, Brush brush, double ppd)
        {
            if (Points == null || Points.Length < 2) return;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext g = geometry.Open())
            {
                g.BeginFigure(new Point(X + Points[0].X, baseline - Y - Points[0].Y), false, false);
                for (int k = 1; k < Points.Length; k++)
                {
                    g.LineTo(new Point(X + Points[k].X, baseline - Y - Points[k].Y), true, true);
                }
            }
            geometry.Freeze();
            var pen = new Pen(brush, Thickness);
            pen.LineJoin = PenLineJoin.Round;
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            dc.DrawGeometry(null, pen, geometry);
        }
    }
}
