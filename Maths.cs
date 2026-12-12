// ---------------------------------------------------------------------------
// LaTeX maths in Claude's replies ($...$, \(...\), $$...$$, \[...\] and
// equation environments), typeset with Cambria Math, which Windows includes.
//
// A small TeX-style layout: superscripts and subscripts, fractions, roots,
// accents, stretchy brackets, big operators with limits, matrices, cases and
// aligned equations, plus \ce{...} for chemistry (like mhchem) and \SI{..}{..},
// \si{..}, \num{..} for units (like siunitx). A command it doesn't know is
// shown as written; a formula it can't read at all falls back to its source.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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

    // -----------------------------------------------------------------------
    // Maths as it appears in a LaTeX or Markdown file: what a diff keeps in
    // one piece and the changes view typesets.
    // -----------------------------------------------------------------------
    internal static class TexSpans
    {
        public const string Pattern =
            // Display maths: an equation environment (kept whole, since the
            // typesetter reads \begin...\end itself), $$...$$ or \[...\].
            @"(?<display>\\begin\{(?<env>equation|align|gather|multline|eqnarray|displaymath|flalign|alignat)(?<star>\*?)\}.*?\\end\{\k<env>\k<star>\})" +
            @"|\$\$(?<display>.+?)\$\$" +
            @"|\\\[(?<display>.+?)\\\]" +
            @"|\\\((?<inline>.+?)\\\)" +
            // \$, \%, \\ and the like, which never start maths.
            @"|(?<esc>\\[^A-Za-z\n])" +
            // $...$: opens before a non-space, closes after one and not before
            // a digit, and never runs across a blank line.
            @"|(?<!\$)\$(?=[^\s$])(?<inline>(?:\\.|[^$\\\n]|\n(?![ \t]*\n))+?)(?<=[^\s\\])\$(?!\d)" +
            // \ce{...}, \SI{..}{..} and friends written straight into the text
            @"|(?<bare>\\(?:ce|pu)\{(?:[^{}]|\{(?:[^{}]|\{[^{}]*\})*\})*\}" +
            @"|\\(?:SI|qty)(?:\[[^\]]*\])?\{[^{}]*\}(?:\[[^\]]*\])?\{(?:[^{}]|\{[^{}]*\})*\}" +
            @"|\\(?:si|unit|num|ang)(?:\[[^\]]*\])?\{(?:[^{}]|\{[^{}]*\})*\})";

        public static readonly Regex Rx = new Regex(Pattern, RegexOptions.Compiled | RegexOptions.Singleline);

        // True for a match that is maths rather than an escaped character.
        public static bool IsMaths(Match m)
        {
            return !m.Groups["esc"].Success;
        }

        // The formula in a match, typeset; null if it couldn't be.
        public static MathView Typeset(Match m, double textSize, Brush brush)
        {
            if (m.Groups["display"].Success) return TexMath.Build(m.Groups["display"].Value, textSize, brush, true);
            if (m.Groups["inline"].Success) return TexMath.Build(m.Groups["inline"].Value, textSize, brush, false);
            if (m.Groups["bare"].Success) return TexMath.Build(m.Groups["bare"].Value, textSize, brush, false);
            return null;
        }

        // Moves a cut that falls inside a formula to its start (or its end),
        // so a shortened text never shows half a formula.
        public static int OutsideMaths(string text, int cut, bool toStart)
        {
            foreach (Match m in Rx.Matches(text))
            {
                if (m.Index >= cut) break;
                if (IsMaths(m) && cut < m.Index + m.Length) return toStart ? m.Index : m.Index + m.Length;
            }
            return cut;
        }
    }

    // -----------------------------------------------------------------------
    // Fonts and glyph measurements
    // -----------------------------------------------------------------------
    internal enum MFont
    {
        Math, Text, TextBold, TextItalic
    }

    internal struct Metrics
    {
        public double Advance;    // how far the pen moves
        public double Up, Down;   // ink above and below the baseline (Down is negative if the ink starts above it)
        public double Left, Right;
    }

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
    // What gets drawn: glyphs, rules and strokes, placed relative to a box's
    // left edge and baseline (Y measured upwards).
    // -----------------------------------------------------------------------
    internal abstract class MOp
    {
        public double X, Y;

        public MOp Moved(double dx, double dy)
        {
            MOp copy = Copy();
            copy.X += dx;
            copy.Y += dy;
            return copy;
        }

        protected abstract MOp Copy();

        public abstract void Draw(DrawingContext dc, double baseline, Brush brush, double ppd);
    }

    internal sealed class TextOp : MOp
    {
        public string Text;
        public double Size;
        public MFont Font;
        public double SX = 1, SY = 1;   // stretched brackets and accents
        public bool Faint;               // a command shown as written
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

    internal sealed class RuleOp : MOp
    {
        public double W, H;   // Y is the rule's bottom edge

        protected override MOp Copy()
        {
            return (RuleOp)MemberwiseClone();
        }

        public override void Draw(DrawingContext dc, double baseline, Brush brush, double ppd)
        {
            if (W <= 0 || H <= 0) return;
            dc.DrawRectangle(brush, null, new Rect(X, baseline - Y - H, W, H));
        }
    }

    internal sealed class LineOp : MOp
    {
        public Point[] Points;   // relative to (X, Y), y upwards
        public double Thickness;

        protected override MOp Copy()
        {
            return (LineOp)MemberwiseClone();
        }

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

    // A laid-out piece of a formula.
    internal sealed class MBox
    {
        public double W, A, D;            // width, and height above and depth below the baseline
        public AtomKind Kind = AtomKind.Ord;
        public double Italic;             // room to leave before a superscript on a slanted letter
        public bool Simple;               // one glyph: scripts sit at fixed heights, not by its size
        public bool Limits, ForceLimits;  // scripts above and below (\sum in display style, \overbrace)
        public bool Integral;
        public readonly List<MOp> Ops = new List<MOp>();

        public void Add(MBox child, double x, double y)
        {
            foreach (MOp op in child.Ops) Ops.Add(op.Moved(x, y));
        }
    }

    // -----------------------------------------------------------------------
    // What a formula is made of
    // -----------------------------------------------------------------------
    // TeX's atom types, in the order of its spacing table.
    internal enum AtomKind
    {
        Ord, Op, Bin, Rel, Open, Close, Punct, Inner
    }

    internal abstract class MNode
    {
    }

    internal sealed class MRow : MNode
    {
        public readonly List<MNode> Items = new List<MNode>();
    }

    internal sealed class MAtom : MNode
    {
        public string Text = "";
        public AtomKind Kind = AtomKind.Ord;
        public MFont Font = MFont.Math;
        public bool Italic;      // a slanted letter
        public bool BigOp;       // \sum, \int ...: bigger in display style, centred on the axis
        public bool Integral;    // ... with its limits beside it
        public bool Limits;      // limits above and below in display style (\sum, \lim)
        public bool ForceLimits; // \limits
        public bool Faint;       // a command we don't know, shown as written
    }

    internal sealed class MScripts : MNode
    {
        public MNode Base, Sup, Sub;
    }

    internal sealed class MFrac : MNode
    {
        public MNode Num, Den;
        public bool Bar = true;
        public int Style = -1;   // \dfrac, \tfrac
        public string Left, Right;
    }

    internal sealed class MSqrt : MNode
    {
        public MNode Body, Index;
    }

    internal sealed class MAccent : MNode
    {
        public MNode Body;
        public string Mark;     // the accent's glyph
        public bool Under;      // \underline, \underbrace
        public bool Rule;       // \overline, \bar: a line rather than a glyph
        public bool Wide;       // \widehat, \overrightarrow: stretched to the body
        public bool Brace;      // \overbrace, \underbrace
        public double MarkSize = 1;
    }

    internal sealed class MFenced : MNode
    {
        public string Left = ".", Right = ".";
        public MNode Body;
    }

    internal sealed class MBigDelim : MNode
    {
        public string Delim;
        public double Factor;   // \big 1.2, \Big 1.8, \bigg 2.4, \Bigg 3
        public AtomKind Kind;
    }

    internal sealed class MSpace : MNode
    {
        public double Em;
    }

    internal sealed class MStack : MNode
    {
        public MNode Base, Over, Under;
        public string Arrow;    // \xrightarrow and friends: an arrow as long as its labels
    }

    internal sealed class MArray : MNode
    {
        public List<List<MNode>> Rows = new List<List<MNode>>();
        public string Align = "";   // per column: l, c or r
        public bool Pairs;          // aligned: columns in right/left pairs
        public double Gap = 1;      // between columns, in em
        public int CellStyle = -1;  // -1: the surrounding style
    }

    internal sealed class MBoxed : MNode
    {
        public MNode Body;
    }

    internal sealed class MPhantom : MNode
    {
        public MNode Body;
    }

    internal sealed class MStyle : MNode
    {
        public int Style;
    }

    internal enum Variant
    {
        Normal, Roman, Bold, BoldItalic, Italic, Blackboard, Script, Fraktur, Sans, Mono
    }

    // -----------------------------------------------------------------------
    // Reading LaTeX into nodes. Lenient: unknown commands are kept as written,
    // unbalanced braces are tolerated.
    // -----------------------------------------------------------------------
    internal sealed class TexParser
    {
        [Flags]
        private enum Ctx
        {
            None = 0, Group = 1, Cells = 2, Fence = 4
        }

        private enum Stop
        {
            Eof, Brace, Amp, NewRow, Right, End
        }

        [ThreadStatic]
        private static int nesting;

        private readonly string s;
        private int i;
        private Variant variant = Variant.Normal;

        public TexParser(string text)
        {
            s = text ?? "";
        }

        public MNode ParseFormula()
        {
            if (++nesting > 40)
            {
                nesting--;
                throw new InvalidOperationException("Formula nested too deeply");
            }
            try
            {
                List<List<MNode>> rows = ParseCells(Ctx.Cells);
                if (rows.Count == 1 && rows[0].Count == 1) return rows[0][0];
                // & and \\ outside an environment: lay it out like aligned.
                var array = new MArray();
                array.Rows = rows;
                array.Pairs = true;
                array.Gap = 1.5;
                return array;
            }
            finally
            {
                nesting--;
            }
        }

        private List<List<MNode>> ParseCells(Ctx ctx)
        {
            var rows = new List<List<MNode>>();
            var row = new List<MNode>();
            while (true)
            {
                Stop stop;
                MRow cell = ParseRow(ctx | Ctx.Cells, out stop);
                row.Add(cell);
                if (stop == Stop.Amp) continue;
                if (stop == Stop.NewRow)
                {
                    rows.Add(row);
                    row = new List<MNode>();
                    continue;
                }
                // "a \\ b \\" has no third row.
                bool emptyLast = rows.Count > 0 && row.Count == 1 && cell.Items.Count == 0;
                if (!emptyLast) rows.Add(row);
                if (rows.Count == 0) rows.Add(new List<MNode> { new MRow() });
                return rows;
            }
        }

        private MRow ParseRow(Ctx ctx, out Stop stop)
        {
            var row = new MRow();
            Variant saved = variant;
            try
            {
                while (true)
                {
                    if (i >= s.Length)
                    {
                        stop = Stop.Eof;
                        return row;
                    }
                    char c = s[i];
                    if (char.IsWhiteSpace(c))
                    {
                        i++;
                        continue;
                    }
                    if (c == '%')
                    {
                        while (i < s.Length && s[i] != '\n') i++;
                        continue;
                    }
                    if (c == '}')
                    {
                        i++;
                        if ((ctx & Ctx.Group) != 0)
                        {
                            stop = Stop.Brace;
                            return row;
                        }
                        continue;
                    }
                    if (c == '&')
                    {
                        i++;
                        if ((ctx & Ctx.Cells) != 0)
                        {
                            stop = Stop.Amp;
                            return row;
                        }
                        continue;
                    }
                    if (c == '\\' && i + 1 < s.Length && s[i + 1] == '\\')
                    {
                        i += 2;
                        SkipBracket();
                        if ((ctx & Ctx.Cells) != 0)
                        {
                            stop = Stop.NewRow;
                            return row;
                        }
                        continue;
                    }
                    if (c == '\\')
                    {
                        string name = PeekName();
                        if (name == "right")
                        {
                            i += 6;
                            if ((ctx & Ctx.Fence) != 0)
                            {
                                stop = Stop.Right;
                                return row;
                            }
                            ReadDelimiter();
                            continue;
                        }
                        if (name == "end")
                        {
                            i += 4;
                            ReadRaw();
                            if ((ctx & Ctx.Cells) != 0)
                            {
                                stop = Stop.End;
                                return row;
                            }
                            continue;
                        }
                    }
                    if (c == '^' || c == '_')
                    {
                        i++;
                        Attach(row, c == '^', ParseArgument());
                        continue;
                    }
                    if (c == '\'')
                    {
                        int n = 0;
                        while (i < s.Length && s[i] == '\'')
                        {
                            n++;
                            i++;
                        }
                        row.Items.Add(Atom(n == 1 ? "\u2032" : n == 2 ? "\u2033" : "\u2034", AtomKind.Ord));
                        continue;
                    }
                    MNode node = ParseAtom(row);
                    if (node != null) row.Items.Add(node);
                }
            }
            finally
            {
                variant = saved;
            }
        }

        private static void Attach(MRow row, bool sup, MNode arg)
        {
            MNode last = row.Items.Count > 0 ? row.Items[row.Items.Count - 1] : null;
            var scripts = last as MScripts;
            if (scripts == null || (sup ? scripts.Sup != null : scripts.Sub != null))
            {
                scripts = new MScripts();
                scripts.Base = last ?? new MRow();
                if (last != null) row.Items[row.Items.Count - 1] = scripts;
                else row.Items.Add(scripts);
            }
            if (sup) scripts.Sup = arg;
            else scripts.Sub = arg;
        }

        // One argument: a {group}, a command, or a single character.
        private MNode ParseArgument()
        {
            SkipSpace();
            if (i >= s.Length) return new MRow();
            char c = s[i];
            if (c == '{')
            {
                i++;
                Stop stop;
                return ParseRow(Ctx.Group, out stop);
            }
            if (c == '\\') return ParseCommand(null) ?? new MRow();
            if (char.IsHighSurrogate(c) && i + 1 < s.Length)
            {
                i += 2;
                return Atom(s.Substring(i - 2, 2), AtomKind.Ord);
            }
            i++;
            return CharAtom(c) ?? new MRow();
        }

        private MNode ParseAtom(MRow row)
        {
            char c = s[i];
            if (c == '{')
            {
                i++;
                Stop stop;
                return ParseRow(Ctx.Group, out stop);
            }
            if (c == '\\') return ParseCommand(row);
            if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                int start = i;
                while (i < s.Length && (char.IsDigit(s[i]) || (s[i] == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))) i++;
                return Number(s.Substring(start, i - start));
            }
            if (char.IsHighSurrogate(c) && i + 1 < s.Length)
            {
                i += 2;
                return Atom(s.Substring(i - 2, 2), AtomKind.Ord);
            }
            i++;
            return CharAtom(c);
        }

        private MNode CharAtom(char c)
        {
            if (c < 128 && char.IsLetter(c)) return Letter(c);
            if (char.IsDigit(c)) return Number(c.ToString());
            switch (c)
            {
                case '+': return Atom("+", AtomKind.Bin);
                case '-': return Atom("\u2212", AtomKind.Bin);
                case '*': return Atom("\u2217", AtomKind.Bin);
                case '=': return Atom("=", AtomKind.Rel);
                case '<': return Atom("<", AtomKind.Rel);
                case '>': return Atom(">", AtomKind.Rel);
                case ':': return Atom(":", AtomKind.Rel);
                case ',': return Atom(",", AtomKind.Punct);
                case ';': return Atom(";", AtomKind.Punct);
                case '(':
                case '[': return Atom(c.ToString(), AtomKind.Open);
                case ')':
                case ']': return Atom(c.ToString(), AtomKind.Close);
                case '~': return Space(0.33);
                case '$':
                case '{':
                case '}':
                case '#': return null;
            }
            string t = c.ToString();
            if ((c >= '\u03B1' && c <= '\u03C9') || (c >= '\u0391' && c <= '\u03A9')) return Greek(c);
            AtomKind kind;
            if (Tables.UnicodeKinds.TryGetValue(c, out kind)) return Atom(t, kind);
            return Atom(t, AtomKind.Ord);
        }

        private MAtom Letter(char c)
        {
            var a = new MAtom();
            a.Text = MathChars.Latin(c, variant);
            a.Italic = variant == Variant.Normal || variant == Variant.Italic || variant == Variant.BoldItalic;
            return a;
        }

        private MAtom Greek(char c)
        {
            var a = new MAtom();
            a.Text = MathChars.Greek(c, variant);
            a.Italic = c >= '\u03B1' && (variant == Variant.Normal || variant == Variant.Italic || variant == Variant.BoldItalic);
            return a;
        }

        private MAtom Number(string digits)
        {
            var a = new MAtom();
            a.Text = MathChars.Digits(digits, variant);
            return a;
        }

        private static MAtom Atom(string text, AtomKind kind)
        {
            var a = new MAtom();
            a.Text = text;
            a.Kind = kind;
            return a;
        }

        private static MSpace Space(double em)
        {
            var sp = new MSpace();
            sp.Em = em;
            return sp;
        }

        private static MAtom Faint(string text)
        {
            var a = new MAtom();
            a.Text = text;
            a.Font = MFont.Text;
            a.Faint = true;
            return a;
        }

        // ---- commands ------------------------------------------------------

        private MNode ParseCommand(MRow row)
        {
            i++; // the backslash
            if (i >= s.Length) return null;
            string name;
            if (char.IsLetter(s[i]))
            {
                int start = i;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                name = s.Substring(start, i - start);
            }
            else
            {
                name = s[i].ToString();
                i++;
            }

            KeyValuePair<string, AtomKind> sym;
            if (Tables.Symbols.TryGetValue(name, out sym)) return Atom(sym.Key, sym.Value);
            char greek;
            if (Tables.Greek.TryGetValue(name, out greek)) return Greek(greek);
            if (name.StartsWith("up") && Tables.Greek.TryGetValue(name.Substring(2), out greek))
            {
                return Atom(greek.ToString(), AtomKind.Ord);
            }
            MAtom big;
            if (Tables.BigOps.TryGetValue(name, out big)) return CloneAtom(big);
            bool limits;
            if (Tables.OperatorNames.TryGetValue(name, out limits))
            {
                MAtom op = Atom(name == "liminf" ? "lim inf" : name == "limsup" ? "lim sup" : name, AtomKind.Op);
                op.Limits = limits;
                return op;
            }

            switch (name)
            {
                // Spacing
                case ",": return Space(3 / 18.0);
                case ":":
                case ">": return Space(4 / 18.0);
                case ";": return Space(5 / 18.0);
                case "!": return Space(-3 / 18.0);
                case " ": return Space(0.33);
                case "thinspace": return Space(3 / 18.0);
                case "medspace": return Space(4 / 18.0);
                case "thickspace": return Space(5 / 18.0);
                case "negthinspace": return Space(-3 / 18.0);
                case "enspace": return Space(0.5);
                case "quad": return Space(1);
                case "qquad": return Space(2);
                case "hspace":
                case "mspace":
                    if (i < s.Length && s[i] == '*') i++;
                    return Space(Length(ReadRaw()));
                case "kern":
                case "mkern":
                case "hskip":
                case "mskip":
                    return Space(Length(ReadLengthWord()));

                // Escaped characters
                case "{": return Atom("{", AtomKind.Open);
                case "}": return Atom("}", AtomKind.Close);
                case "|": return Atom("\u2016", AtomKind.Ord);
                case "%":
                case "$":
                case "#":
                case "&":
                case "_": return Atom(name, AtomKind.Ord);

                // Fractions and roots
                case "frac":
                case "cfrac":
                    return Frac(-1);
                case "dfrac": return Frac(MathLayout.D);
                case "tfrac": return Frac(MathLayout.T);
                case "binom":
                case "dbinom":
                case "tbinom":
                {
                    MFrac b = Frac(name == "dbinom" ? MathLayout.D : name == "tbinom" ? MathLayout.T : -1);
                    b.Bar = false;
                    b.Left = "(";
                    b.Right = ")";
                    return b;
                }
                case "sqrt":
                {
                    var q = new MSqrt();
                    string index = ReadBracket();
                    if (index != null) q.Index = new TexParser(index).ParseFormula();
                    q.Body = ParseArgument();
                    return q;
                }

                // Brackets
                case "left":
                {
                    var f = new MFenced();
                    f.Left = ReadDelimiter();
                    Stop stop;
                    f.Body = ParseRow(Ctx.Fence, out stop);
                    f.Right = stop == Stop.Right ? ReadDelimiter() : ".";
                    return f;
                }
                case "middle": return Atom(ReadDelimiter(), AtomKind.Rel);
                case "big":
                case "Big":
                case "bigg":
                case "Bigg":
                case "bigl":
                case "Bigl":
                case "biggl":
                case "Biggl":
                case "bigr":
                case "Bigr":
                case "biggr":
                case "Biggr":
                case "bigm":
                case "Bigm":
                case "biggm":
                case "Biggm":
                {
                    var d = new MBigDelim();
                    string size = name.TrimEnd('l', 'r', 'm');
                    d.Factor = size == "big" ? 1.2 : size == "Big" ? 1.8 : size == "bigg" ? 2.4 : 3.0;
                    d.Kind = name.EndsWith("l") ? AtomKind.Open : name.EndsWith("r") ? AtomKind.Close
                           : name.EndsWith("m") ? AtomKind.Rel : AtomKind.Ord;
                    d.Delim = ReadDelimiter();
                    return d;
                }

                // Text and fonts
                case "text":
                case "textrm":
                case "textnormal":
                case "textup":
                case "mbox":
                case "hbox":
                case "textsf":
                case "texttt":
                    return TextNode(ReadRaw(), MFont.Text);
                case "textbf": return TextNode(ReadRaw(), MFont.TextBold);
                case "textit":
                case "emph":
                case "textsl": return TextNode(ReadRaw(), MFont.TextItalic);
                case "mathrm":
                case "mathup":
                    return WithVariant(Variant.Roman);
                case "mathnormal": return WithVariant(Variant.Normal);
                case "mathbf": return WithVariant(Variant.Bold);
                case "boldsymbol":
                case "bm":
                case "pmb": return WithVariant(Variant.BoldItalic);
                case "mathit": return WithVariant(Variant.Italic);
                case "mathbb": return WithVariant(Variant.Blackboard);
                case "mathcal":
                case "mathscr": return WithVariant(Variant.Script);
                case "mathfrak": return WithVariant(Variant.Fraktur);
                case "mathsf": return WithVariant(Variant.Sans);
                case "mathtt": return WithVariant(Variant.Mono);
                case "rm":
                    variant = Variant.Roman;
                    return null;
                case "bf":
                    variant = Variant.Bold;
                    return null;
                case "it":
                    variant = Variant.Italic;
                    return null;
                case "cal":
                    variant = Variant.Script;
                    return null;
                case "operatorname":
                {
                    bool star = i < s.Length && s[i] == '*';
                    if (star) i++;
                    MAtom op = Atom(ReadRaw().Trim(), AtomKind.Op);
                    op.Limits = star;
                    return op;
                }

                // Accents
                case "hat": return Accent("\u02C6", false);
                case "widehat": return Accent("\u02C6", true);
                case "check": return Accent("\u02C7", false);
                case "breve": return Accent("\u02D8", false);
                case "acute": return Accent("\u00B4", false);
                case "grave": return Accent("`", false);
                case "tilde": return Accent("\u02DC", false);
                case "widetilde": return Accent("\u02DC", true);
                case "dot": return Accent("\u02D9", false);
                case "ddot": return Accent("\u00A8", false);
                case "dddot": return Accent("\u20DB", false);
                case "mathring": return Accent("\u02DA", false);
                case "vec":
                {
                    MAccent v = Accent("\u2192", false);
                    v.MarkSize = 0.7;
                    return v;
                }
                case "overrightarrow": return Accent("\u2192", true);
                case "overleftarrow": return Accent("\u2190", true);
                case "bar":
                case "overline":
                {
                    MAccent a = Accent(null, false);
                    a.Rule = true;
                    return a;
                }
                case "underline":
                {
                    MAccent a = Accent(null, false);
                    a.Rule = true;
                    a.Under = true;
                    return a;
                }
                case "overbrace":
                case "underbrace":
                {
                    MAccent a = Accent(null, true);
                    a.Brace = true;
                    a.Under = name == "underbrace";
                    return a;
                }

                // Stacking
                case "overset":
                case "stackrel":
                {
                    var st = new MStack();
                    st.Over = ParseArgument();
                    st.Base = ParseArgument();
                    return st;
                }
                case "underset":
                {
                    var st = new MStack();
                    st.Under = ParseArgument();
                    st.Base = ParseArgument();
                    return st;
                }
                case "xrightarrow":
                case "xleftarrow":
                case "xRightarrow":
                case "xLeftarrow":
                case "xleftrightarrow":
                case "xrightleftharpoons":
                case "xleftrightharpoons":
                {
                    var st = new MStack();
                    st.Arrow = name == "xrightarrow" ? "\u2192" : name == "xleftarrow" ? "\u2190"
                             : name == "xRightarrow" ? "\u21D2" : name == "xLeftarrow" ? "\u21D0"
                             : name == "xleftrightarrow" ? "\u2194" : name == "xrightleftharpoons" ? "\u21CC" : "\u21CB";
                    string below = ReadBracket();
                    if (below != null) st.Under = new TexParser(below).ParseFormula();
                    st.Over = ParseArgument();
                    return st;
                }
                case "substack":
                {
                    var a = new MArray();
                    a.Rows = new TexParser(ReadRaw()).ParseCellsOnly();
                    a.Align = "c";
                    a.CellStyle = MathLayout.S;
                    a.Gap = 0;
                    return a;
                }

                case "not":
                {
                    MNode next = ParseArgument();
                    var atom = next as MAtom;
                    if (atom == null) return next;
                    string negated;
                    atom.Text = Tables.Negations.TryGetValue(atom.Text, out negated) ? negated : atom.Text + "\u0338";
                    return atom;
                }
                case "pmod":
                {
                    var r = new MRow();
                    r.Items.Add(Space(0.6));
                    r.Items.Add(Atom("(", AtomKind.Open));
                    r.Items.Add(Atom("mod", AtomKind.Ord));
                    r.Items.Add(Space(0.33));
                    r.Items.Add(ParseArgument());
                    r.Items.Add(Atom(")", AtomKind.Close));
                    return r;
                }
                case "bmod":
                case "mod":
                    return Atom("mod", AtomKind.Bin);

                case "begin": return ParseEnvironment();

                case "displaystyle": return Style(MathLayout.D);
                case "textstyle": return Style(MathLayout.T);
                case "scriptstyle": return Style(MathLayout.S);
                case "scriptscriptstyle": return Style(MathLayout.SS);
                case "limits":
                case "nolimits":
                {
                    MAtom last = row != null && row.Items.Count > 0 ? row.Items[row.Items.Count - 1] as MAtom : null;
                    if (last != null)
                    {
                        last.Limits = name == "limits";
                        last.ForceLimits = name == "limits";
                    }
                    return null;
                }

                case "boxed":
                {
                    var b = new MBoxed();
                    b.Body = ParseArgument();
                    return b;
                }
                case "fbox":
                {
                    var b = new MBoxed();
                    b.Body = TextNode(ReadRaw(), MFont.Text);
                    return b;
                }
                case "phantom":
                case "hphantom":
                case "vphantom":
                {
                    var p = new MPhantom();
                    p.Body = ParseArgument();
                    return p;
                }
                case "mathstrut":
                case "strut":
                {
                    var p = new MPhantom();
                    p.Body = Atom("(", AtomKind.Ord);
                    return p;
                }
                case "color":
                    ReadRaw();
                    return null;
                case "textcolor":
                case "colorbox":
                    ReadRaw();
                    return name == "colorbox" ? TextNode(ReadRaw(), MFont.Text) : ParseArgument();
                case "mathclap":
                case "mathllap":
                case "mathrlap":
                case "clap":
                case "llap":
                case "rlap":
                case "ensuremath":
                case "mathord":
                case "mathop":
                case "mathbin":
                case "mathrel":
                    return ParseArgument();

                case "label":
                case "tag":
                    ReadRaw();
                    return null;
                case "nonumber":
                case "notag":
                case "nolinebreak":
                case "allowbreak":
                case "displaybreak":
                    return null;
                case "eqref":
                    return Faint("(" + ReadRaw() + ")");
                case "ref":
                    return Faint(ReadRaw());

                // Chemistry and units
                case "ce":
                case "cee":
                    return new TexParser(Chem.ToTex(ReadRaw())).ParseFormula();
                case "pu":
                    return new TexParser(Units.Literal(ReadRaw())).ParseFormula();
                case "SI":
                case "qty":
                {
                    ReadBracket();
                    string value = ReadRaw();
                    ReadBracket();
                    return new TexParser(Units.Quantity(value, ReadRaw())).ParseFormula();
                }
                case "si":
                case "unit":
                    ReadBracket();
                    return new TexParser(Units.Unit(ReadRaw())).ParseFormula();
                case "num":
                    ReadBracket();
                    return new TexParser(Units.Number(ReadRaw())).ParseFormula();
                case "ang":
                    ReadBracket();
                    return new TexParser(Units.Angle(ReadRaw())).ParseFormula();
            }
            return Faint("\\" + name);
        }

        private static MAtom CloneAtom(MAtom a)
        {
            var b = new MAtom();
            b.Text = a.Text;
            b.Kind = a.Kind;
            b.BigOp = a.BigOp;
            b.Integral = a.Integral;
            b.Limits = a.Limits;
            return b;
        }

        private MFrac Frac(int style)
        {
            var f = new MFrac();
            f.Style = style;
            f.Num = ParseArgument();
            f.Den = ParseArgument();
            return f;
        }

        private MAccent Accent(string mark, bool wide)
        {
            var a = new MAccent();
            a.Mark = mark;
            a.Wide = wide;
            a.Body = ParseArgument();
            return a;
        }

        private static MStyle Style(int style)
        {
            var st = new MStyle();
            st.Style = style;
            return st;
        }

        private MNode WithVariant(Variant v)
        {
            Variant saved = variant;
            variant = v;
            MNode n = ParseArgument();
            variant = saved;
            return n;
        }

        // \text{...}, which may hold $...$ maths of its own.
        private static MNode TextNode(string raw, MFont font)
        {
            var row = new MRow();
            int at = 0;
            while (at < raw.Length)
            {
                int d = raw.IndexOf('$', at);
                while (d > 0 && raw[d - 1] == '\\') d = raw.IndexOf('$', d + 1);
                string t = d < 0 ? raw.Substring(at) : raw.Substring(at, d - at);
                if (t.Length > 0)
                {
                    var a = new MAtom();
                    a.Text = TextChars(t);
                    a.Font = font;
                    row.Items.Add(a);
                }
                if (d < 0) break;
                int e = raw.IndexOf('$', d + 1);
                if (e < 0) e = raw.Length;
                row.Items.Add(new TexParser(raw.Substring(d + 1, e - d - 1)).ParseFormula());
                at = e + 1;
            }
            return row.Items.Count == 1 ? row.Items[0] : row;
        }

        private static string TextChars(string t)
        {
            t = t.Replace("\\%", "%").Replace("\\&", "&").Replace("\\_", "_").Replace("\\$", "$").Replace("\\#", "#")
                 .Replace("\\ ", " ").Replace("~", "\u00A0").Replace("---", "\u2014").Replace("--", "\u2013")
                 .Replace("``", "\u201C").Replace("''", "\u201D");
            return Regex.Replace(t, @"\\(AA|textdegree|textmu|degree|ldots|dots)\b\s?", delegate(Match m)
            {
                switch (m.Groups[1].Value)
                {
                    case "AA": return "\u00C5";
                    case "textdegree":
                    case "degree": return "\u00B0";
                    case "textmu": return "\u03BC";
                    default: return "\u2026";
                }
            });
        }

        private MNode ParseEnvironment()
        {
            string env = ReadRaw().Trim();
            string name = env.TrimEnd('*');
            var a = new MArray();
            string left = null, right = null;
            switch (name)
            {
                case "matrix":
                case "pmatrix":
                case "bmatrix":
                case "Bmatrix":
                case "vmatrix":
                case "Vmatrix":
                case "smallmatrix":
                    a.CellStyle = name == "smallmatrix" ? MathLayout.S : MathLayout.T;
                    a.Gap = name == "smallmatrix" ? 0.5 : 1;
                    if (name == "pmatrix") { left = "("; right = ")"; }
                    else if (name == "bmatrix") { left = "["; right = "]"; }
                    else if (name == "Bmatrix") { left = "{"; right = "}"; }
                    else if (name == "vmatrix") { left = "|"; right = "|"; }
                    else if (name == "Vmatrix") { left = "\u2016"; right = "\u2016"; }
                    break;
                case "cases":
                case "dcases":
                case "rcases":
                    a.Align = "ll";
                    a.CellStyle = name == "dcases" ? MathLayout.D : MathLayout.T;
                    if (name == "rcases") right = "}";
                    else left = "{";
                    break;
                case "aligned":
                case "align":
                case "alignat":
                case "alignedat":
                case "flalign":
                case "split":
                    if (name.StartsWith("alignat") || name == "alignedat") ReadRaw();
                    a.Pairs = true;
                    a.Gap = 1.5;
                    break;
                case "eqnarray":
                    a.Align = "rcl";
                    a.Gap = 0.3;
                    break;
                case "array":
                case "subarray":
                {
                    string spec = ReadRaw();
                    var cols = new StringBuilder();
                    foreach (char c in spec)
                    {
                        if (c == 'l' || c == 'c' || c == 'r') cols.Append(c);
                    }
                    a.Align = cols.ToString();
                    a.Gap = name == "subarray" ? 0 : 1;
                    if (name == "subarray") a.CellStyle = MathLayout.S;
                    break;
                }
                default: // equation, gather, multline, displaymath and anything else
                    a.Align = "c";
                    break;
            }
            a.Rows = ParseCells(Ctx.Cells);
            MNode result = a;
            if (a.Rows.Count == 1 && a.Rows[0].Count == 1 && left == null && right == null && !a.Pairs) result = a.Rows[0][0];
            if (left != null || right != null)
            {
                var f = new MFenced();
                f.Left = left ?? ".";
                f.Right = right ?? ".";
                f.Body = a;
                result = f;
            }
            return result;
        }

        // For \substack: rows split by \\ in a formula of its own.
        public List<List<MNode>> ParseCellsOnly()
        {
            return ParseCells(Ctx.Cells);
        }

        // ---- reading -------------------------------------------------------

        private void SkipSpace()
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private string PeekName()
        {
            int j = i + 1;
            int start = j;
            while (j < s.Length && char.IsLetter(s[j])) j++;
            return s.Substring(start, j - start);
        }

        // The raw text of the next {group}, or the next character or command.
        private string ReadRaw()
        {
            SkipSpace();
            if (i >= s.Length) return "";
            if (s[i] == '{')
            {
                int depth = 1;
                int start = ++i;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == '\\' && i + 1 < s.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (c == '{') depth++;
                    else if (c == '}' && --depth == 0) break;
                    i++;
                }
                string inside = s.Substring(start, Math.Min(i, s.Length) - start);
                if (i < s.Length) i++;
                return inside;
            }
            if (s[i] == '\\')
            {
                int start = i++;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                if (i == start + 1 && i < s.Length) i++;
                return s.Substring(start, i - start);
            }
            return s[i++].ToString();
        }

        // An optional [argument], or null.
        private string ReadBracket()
        {
            int save = i;
            SkipSpace();
            if (i >= s.Length || s[i] != '[')
            {
                i = save;
                return null;
            }
            int depth = 0;
            int start = i + 1;
            for (; i < s.Length; i++)
            {
                if (s[i] == '{') depth++;
                else if (s[i] == '}') depth--;
                else if (s[i] == ']' && depth == 0) break;
            }
            string inside = s.Substring(start, Math.Min(i, s.Length) - start);
            if (i < s.Length) i++;
            return inside;
        }

        private void SkipBracket()
        {
            ReadBracket();
        }

        private string ReadLengthWord()
        {
            SkipSpace();
            int start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.' || s[i] == '-')) i++;
            return s.Substring(start, i - start);
        }

        // A TeX length in em, roughly.
        private static double Length(string text)
        {
            Match m = Regex.Match(text ?? "", @"(-?[\d.]+)\s*(em|ex|pt|mm|cm|in|mu|px)?");
            double v;
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
            switch (m.Groups[2].Value)
            {
                case "ex": return v * 0.45;
                case "pt": return v / 10;
                case "px": return v / 13;
                case "mm": return v / 3.5;
                case "cm": return v * 2.85;
                case "in": return v * 7.2;
                case "mu": return v / 18;
                default: return v;
            }
        }

        private string ReadDelimiter()
        {
            SkipSpace();
            if (i >= s.Length) return ".";
            char c = s[i];
            if (c == '\\')
            {
                i++;
                if (i < s.Length && !char.IsLetter(s[i]))
                {
                    char e = s[i++];
                    return e == '|' ? "\u2016" : e.ToString();
                }
                int start = i;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                switch (s.Substring(start, i - start))
                {
                    case "langle": return "\u27E8";
                    case "rangle": return "\u27E9";
                    case "lbrace": return "{";
                    case "rbrace": return "}";
                    case "lbrack": return "[";
                    case "rbrack": return "]";
                    case "lfloor": return "\u230A";
                    case "rfloor": return "\u230B";
                    case "lceil": return "\u2308";
                    case "rceil": return "\u2309";
                    case "vert":
                    case "lvert":
                    case "rvert": return "|";
                    case "Vert":
                    case "lVert":
                    case "rVert": return "\u2016";
                    case "uparrow": return "\u2191";
                    case "downarrow": return "\u2193";
                    case "updownarrow": return "\u2195";
                    case "backslash": return "\u2216";
                    case "lgroup": return "\u27EE";
                    case "rgroup": return "\u27EF";
                    default: return ".";
                }
            }
            i++;
            if (c == '<') return "\u27E8";
            if (c == '>') return "\u27E9";
            return c.ToString();
        }
    }

    // -----------------------------------------------------------------------
    // Letters in the Unicode maths alphabets (italic, bold, blackboard ...)
    // -----------------------------------------------------------------------
    internal static class MathChars
    {
        public static string Latin(char c, Variant v)
        {
            bool upper = c >= 'A' && c <= 'Z';
            int n = upper ? c - 'A' : c - 'a';
            switch (v)
            {
                case Variant.Roman: return c.ToString();
                case Variant.Bold: return Code((upper ? 0x1D400 : 0x1D41A) + n);
                case Variant.BoldItalic: return Code((upper ? 0x1D468 : 0x1D482) + n);
                case Variant.Blackboard:
                    if (upper)
                    {
                        switch (c)
                        {
                            case 'C': return "\u2102";
                            case 'H': return "\u210D";
                            case 'N': return "\u2115";
                            case 'P': return "\u2119";
                            case 'Q': return "\u211A";
                            case 'R': return "\u211D";
                            case 'Z': return "\u2124";
                        }
                        return Code(0x1D538 + n);
                    }
                    return Code(0x1D552 + n);
                case Variant.Script:
                    if (upper)
                    {
                        switch (c)
                        {
                            case 'B': return "\u212C";
                            case 'E': return "\u2130";
                            case 'F': return "\u2131";
                            case 'H': return "\u210B";
                            case 'I': return "\u2110";
                            case 'L': return "\u2112";
                            case 'M': return "\u2133";
                            case 'R': return "\u211B";
                        }
                        return Code(0x1D49C + n);
                    }
                    if (c == 'e') return "\u212F";
                    if (c == 'g') return "\u210A";
                    if (c == 'o') return "\u2134";
                    return Code(0x1D4B6 + n);
                case Variant.Fraktur:
                    if (upper)
                    {
                        switch (c)
                        {
                            case 'C': return "\u212D";
                            case 'H': return "\u210C";
                            case 'I': return "\u2111";
                            case 'R': return "\u211C";
                            case 'Z': return "\u2128";
                        }
                        return Code(0x1D504 + n);
                    }
                    return Code(0x1D51E + n);
                case Variant.Sans: return Code((upper ? 0x1D5A0 : 0x1D5BA) + n);
                case Variant.Mono: return Code((upper ? 0x1D670 : 0x1D68A) + n);
                default: // italic
                    if (c == 'h') return "\u210E";
                    return Code((upper ? 0x1D434 : 0x1D44E) + n);
            }
        }

        public static string Greek(char c, Variant v)
        {
            bool lower = c >= '\u03B1' && c <= '\u03C9';
            bool upper = c >= '\u0391' && c <= '\u03A9';
            int symbol = SymbolIndex(c);    // epsilon, theta, kappa, phi, rho and pi variants
            if (v == Variant.Roman || v == Variant.Sans || v == Variant.Mono) return c.ToString();
            if (lower || symbol >= 0)
            {
                int n = symbol >= 0 ? 26 + symbol : c - '\u03B1';
                switch (v)
                {
                    case Variant.Bold: return Code(0x1D6C2 + n);
                    case Variant.BoldItalic: return Code(0x1D736 + n);
                    default: return Code(0x1D6FC + n);
                }
            }
            if (upper)
            {
                int n = c - '\u0391';
                switch (v)
                {
                    case Variant.Bold: return Code(0x1D6A8 + n);
                    case Variant.BoldItalic: return Code(0x1D71C + n);
                    case Variant.Italic: return Code(0x1D6E2 + n);
                    default: return c.ToString(); // capitals are upright in TeX
                }
            }
            return c.ToString();
        }

        // Position after omega in the maths Greek blocks: epsilon (lunate),
        // theta, kappa, phi, rho, pi symbols.
        private static int SymbolIndex(char c)
        {
            switch (c)
            {
                case '\u03F5': return 0;
                case '\u03D1': return 1;
                case '\u03F0': return 2;
                case '\u03D5': return 3;
                case '\u03F1': return 4;
                case '\u03D6': return 5;
                default: return -1;
            }
        }

        public static string Digits(string digits, Variant v)
        {
            int start;
            switch (v)
            {
                case Variant.Bold:
                case Variant.BoldItalic: start = 0x1D7CE; break;
                case Variant.Blackboard: start = 0x1D7D8; break;
                case Variant.Sans: start = 0x1D7E2; break;
                case Variant.Mono: start = 0x1D7F6; break;
                default: return digits;
            }
            var sb = new StringBuilder();
            foreach (char c in digits) sb.Append(char.IsDigit(c) ? Code(start + (c - '0')) : c.ToString());
            return sb.ToString();
        }

        private static string Code(int codePoint)
        {
            return char.ConvertFromUtf32(codePoint);
        }
    }

    // -----------------------------------------------------------------------
    // Symbol tables
    // -----------------------------------------------------------------------
    internal static class Tables
    {
        public static readonly Dictionary<string, KeyValuePair<string, AtomKind>> Symbols =
            new Dictionary<string, KeyValuePair<string, AtomKind>>();
        public static readonly Dictionary<string, char> Greek = new Dictionary<string, char>();
        public static readonly Dictionary<string, MAtom> BigOps = new Dictionary<string, MAtom>();
        public static readonly Dictionary<string, bool> OperatorNames = new Dictionary<string, bool>();
        public static readonly Dictionary<char, AtomKind> UnicodeKinds = new Dictionary<char, AtomKind>();
        public static readonly Dictionary<string, string> Negations = new Dictionary<string, string>();

        static Tables()
        {
            string[] lowerNames =
            {
                "alpha", "beta", "gamma", "delta", "varepsilon", "zeta", "eta", "theta", "iota", "kappa", "lambda",
                "mu", "nu", "xi", "omicron", "pi", "rho", "varsigma", "sigma", "tau", "upsilon", "varphi", "chi", "psi", "omega"
            };
            for (int n = 0; n < lowerNames.Length; n++) Greek[lowerNames[n]] = (char)('\u03B1' + n);
            Greek["epsilon"] = '\u03F5';
            Greek["vartheta"] = '\u03D1';
            Greek["varkappa"] = '\u03F0';
            Greek["phi"] = '\u03D5';
            Greek["varrho"] = '\u03F1';
            Greek["varpi"] = '\u03D6';
            string[] upperNames = { "Gamma", "Delta", "Theta", "Lambda", "Xi", "Pi", "Sigma", "Upsilon", "Phi", "Psi", "Omega" };
            char[] upperChars = { '\u0393', '\u0394', '\u0398', '\u039B', '\u039E', '\u03A0', '\u03A3', '\u03A5', '\u03A6', '\u03A8', '\u03A9' };
            for (int n = 0; n < upperNames.Length; n++) Greek[upperNames[n]] = upperChars[n];

            Sym(AtomKind.Rel, "\u2264", "le", "leq", "leqq");
            Sym(AtomKind.Rel, "\u2265", "ge", "geq", "geqq");
            Sym(AtomKind.Rel, "\u2A7D", "leqslant");
            Sym(AtomKind.Rel, "\u2A7E", "geqslant");
            Sym(AtomKind.Rel, "\u2260", "ne", "neq");
            Sym(AtomKind.Rel, "\u2248", "approx");
            Sym(AtomKind.Rel, "\u224A", "approxeq");
            Sym(AtomKind.Rel, "\u223C", "sim");
            Sym(AtomKind.Rel, "\u2243", "simeq");
            Sym(AtomKind.Rel, "\u2245", "cong");
            Sym(AtomKind.Rel, "\u2261", "equiv");
            Sym(AtomKind.Rel, "\u221D", "propto", "varpropto");
            Sym(AtomKind.Rel, "\u226A", "ll");
            Sym(AtomKind.Rel, "\u226B", "gg");
            Sym(AtomKind.Rel, "\u2272", "lesssim");
            Sym(AtomKind.Rel, "\u2273", "gtrsim");
            Sym(AtomKind.Rel, "\u224D", "asymp");
            Sym(AtomKind.Rel, "\u2250", "doteq");
            Sym(AtomKind.Rel, "\u225C", "triangleq");
            Sym(AtomKind.Rel, "\u2254", "coloneqq", "coloneq");
            Sym(AtomKind.Rel, "\u2208", "in");
            Sym(AtomKind.Rel, "\u2209", "notin");
            Sym(AtomKind.Rel, "\u220B", "ni", "owns");
            Sym(AtomKind.Rel, "\u2282", "subset");
            Sym(AtomKind.Rel, "\u2283", "supset");
            Sym(AtomKind.Rel, "\u2286", "subseteq");
            Sym(AtomKind.Rel, "\u2287", "supseteq");
            Sym(AtomKind.Rel, "\u227A", "prec");
            Sym(AtomKind.Rel, "\u227B", "succ");
            Sym(AtomKind.Rel, "\u2192", "to", "rightarrow");
            Sym(AtomKind.Rel, "\u2190", "leftarrow", "gets");
            Sym(AtomKind.Rel, "\u2194", "leftrightarrow");
            Sym(AtomKind.Rel, "\u21D2", "Rightarrow");
            Sym(AtomKind.Rel, "\u21D0", "Leftarrow");
            Sym(AtomKind.Rel, "\u21D4", "Leftrightarrow");
            Sym(AtomKind.Rel, "\u27F6", "longrightarrow");
            Sym(AtomKind.Rel, "\u27F5", "longleftarrow");
            Sym(AtomKind.Rel, "\u27F7", "longleftrightarrow");
            Sym(AtomKind.Rel, "\u27F9", "Longrightarrow", "implies");
            Sym(AtomKind.Rel, "\u27F8", "Longleftarrow", "impliedby");
            Sym(AtomKind.Rel, "\u27FA", "Longleftrightarrow", "iff");
            Sym(AtomKind.Rel, "\u21A6", "mapsto");
            Sym(AtomKind.Rel, "\u21CC", "rightleftharpoons", "equilibrium");
            Sym(AtomKind.Rel, "\u21CB", "leftrightharpoons");
            Sym(AtomKind.Rel, "\u21C0", "rightharpoonup");
            Sym(AtomKind.Rel, "\u21BD", "leftharpoondown");
            Sym(AtomKind.Rel, "\u2191", "uparrow");
            Sym(AtomKind.Rel, "\u2193", "downarrow");
            Sym(AtomKind.Rel, "\u21C4", "rightleftarrows");
            Sym(AtomKind.Rel, "\u22A5", "perp");
            Sym(AtomKind.Rel, "\u2225", "parallel");
            Sym(AtomKind.Rel, "\u2223", "mid");
            Sym(AtomKind.Rel, "\u22A2", "vdash");
            Sym(AtomKind.Rel, "\u22A8", "models");

            Sym(AtomKind.Bin, "\u00B1", "pm");
            Sym(AtomKind.Bin, "\u2213", "mp");
            Sym(AtomKind.Bin, "\u00D7", "times");
            Sym(AtomKind.Bin, "\u00F7", "div");
            Sym(AtomKind.Bin, "\u22C5", "cdot");
            Sym(AtomKind.Bin, "\u2217", "ast");
            Sym(AtomKind.Bin, "\u22C6", "star");
            Sym(AtomKind.Bin, "\u2218", "circ");
            Sym(AtomKind.Bin, "\u2219", "bullet");
            Sym(AtomKind.Bin, "\u222A", "cup");
            Sym(AtomKind.Bin, "\u2229", "cap");
            Sym(AtomKind.Bin, "\u2227", "wedge", "land");
            Sym(AtomKind.Bin, "\u2228", "vee", "lor");
            Sym(AtomKind.Bin, "\u2295", "oplus");
            Sym(AtomKind.Bin, "\u2296", "ominus");
            Sym(AtomKind.Bin, "\u2297", "otimes");
            Sym(AtomKind.Bin, "\u2299", "odot");
            Sym(AtomKind.Bin, "\u2216", "setminus");
            Sym(AtomKind.Bin, "\u2020", "dagger");
            Sym(AtomKind.Bin, "\u2021", "ddagger");

            Sym(AtomKind.Ord, "\u221E", "infty");
            Sym(AtomKind.Ord, "\u2202", "partial");
            Sym(AtomKind.Ord, "\u2207", "nabla");
            Sym(AtomKind.Ord, "\u210F", "hbar", "hslash");
            Sym(AtomKind.Ord, "\u2113", "ell");
            Sym(AtomKind.Ord, "\u2200", "forall");
            Sym(AtomKind.Ord, "\u2203", "exists");
            Sym(AtomKind.Ord, "\u2204", "nexists");
            Sym(AtomKind.Ord, "\u2205", "emptyset", "varnothing");
            Sym(AtomKind.Ord, "\u00AC", "neg", "lnot");
            Sym(AtomKind.Ord, "\u2220", "angle");
            Sym(AtomKind.Ord, "\u25B3", "triangle");
            Sym(AtomKind.Ord, "\u00B0", "degree", "textdegree");
            Sym(AtomKind.Ord, "\u2032", "prime");
            Sym(AtomKind.Ord, "\u00C5", "AA", "angstrom");
            Sym(AtomKind.Ord, "\u00E5", "aa");
            Sym(AtomKind.Ord, "\u2026", "ldots", "dots", "dotsc", "dotso", "mathellipsis");
            Sym(AtomKind.Ord, "\u22EF", "cdots", "dotsb", "dotsm", "dotsi");
            Sym(AtomKind.Ord, "\u22EE", "vdots");
            Sym(AtomKind.Ord, "\u22F1", "ddots");
            Sym(AtomKind.Ord, "\u211C", "Re");
            Sym(AtomKind.Ord, "\u2111", "Im");
            Sym(AtomKind.Ord, "\u2135", "aleph");
            Sym(AtomKind.Ord, "\u2118", "wp");
            Sym(AtomKind.Ord, "\u22A4", "top");
            Sym(AtomKind.Ord, "\u22A5", "bot");
            Sym(AtomKind.Ord, "\u2713", "checkmark");
            Sym(AtomKind.Ord, "\u00A7", "S");
            Sym(AtomKind.Ord, "\u00B6", "P");
            Sym(AtomKind.Ord, "\u221A", "surd");
            Sym(AtomKind.Ord, "\u2216", "backslash");
            Sym(AtomKind.Ord, "|", "vert");
            Sym(AtomKind.Ord, "\u2016", "Vert");
            Sym(AtomKind.Ord, "\u2605", "bigstar");
            Sym(AtomKind.Ord, "\u03BC", "textmu", "micro");
            Sym(AtomKind.Ord, "\u2034", "tprime");
            Sym(AtomKind.Punct, "\u22C5", "cdotp");
            Sym(AtomKind.Punct, ":", "colon");
            Sym(AtomKind.Open, "(", "lparen");
            Sym(AtomKind.Close, ")", "rparen");
            Sym(AtomKind.Open, "[", "lbrack");
            Sym(AtomKind.Close, "]", "rbrack");
            Sym(AtomKind.Open, "{", "lbrace");
            Sym(AtomKind.Close, "}", "rbrace");
            Sym(AtomKind.Open, "\u27E8", "langle");
            Sym(AtomKind.Close, "\u27E9", "rangle");
            Sym(AtomKind.Open, "\u230A", "lfloor");
            Sym(AtomKind.Close, "\u230B", "rfloor");
            Sym(AtomKind.Open, "\u2308", "lceil");
            Sym(AtomKind.Close, "\u2309", "rceil");
            Sym(AtomKind.Open, "|", "lvert");
            Sym(AtomKind.Close, "|", "rvert");
            Sym(AtomKind.Open, "\u2016", "lVert");
            Sym(AtomKind.Close, "\u2016", "rVert");

            Big("\u2211", false, "sum");
            Big("\u220F", false, "prod");
            Big("\u2210", false, "coprod");
            Big("\u22C3", false, "bigcup");
            Big("\u22C2", false, "bigcap");
            Big("\u2A01", false, "bigoplus");
            Big("\u2A02", false, "bigotimes");
            Big("\u2A00", false, "bigodot");
            Big("\u22C1", false, "bigvee");
            Big("\u22C0", false, "bigwedge");
            Big("\u2A04", false, "biguplus");
            Big("\u222B", true, "int");
            Big("\u222C", true, "iint");
            Big("\u222D", true, "iiint");
            Big("\u222E", true, "oint");
            Big("\u222F", true, "oiint");

            foreach (string n in new[]
            {
                "arccos", "arcsin", "arctan", "arg", "cos", "cosh", "cot", "coth", "csc", "deg", "dim", "exp", "hom",
                "ker", "lg", "ln", "log", "sec", "sin", "sinh", "tan", "tanh"
            })
            {
                OperatorNames[n] = false;
            }
            foreach (string n in new[] { "det", "gcd", "inf", "lim", "liminf", "limsup", "max", "min", "Pr", "sup", "argmax", "argmin" })
            {
                OperatorNames[n] = true;
            }

            foreach (char c in "=<>\u2264\u2265\u2260\u2248\u223C\u2243\u2245\u2261\u221D\u226A\u226B\u2208\u2209\u2282\u2283\u2286\u2287" +
                               "\u2192\u2190\u2194\u21D2\u21D0\u21D4\u21CC\u27F6\u2A7D\u2A7E")
            {
                UnicodeKinds[c] = AtomKind.Rel;
            }
            foreach (char c in "\u00B1\u2213\u00D7\u00F7\u22C5\u2218\u2219\u222A\u2229\u2295\u2297")
            {
                UnicodeKinds[c] = AtomKind.Bin;
            }
            UnicodeKinds['\u2212'] = AtomKind.Bin;
            UnicodeKinds['\u27E8'] = AtomKind.Open;
            UnicodeKinds['\u27E9'] = AtomKind.Close;

            Negations["="] = "\u2260";
            Negations["<"] = "\u226E";
            Negations[">"] = "\u226F";
            Negations["\u2264"] = "\u2270";
            Negations["\u2265"] = "\u2271";
            Negations["\u2208"] = "\u2209";
            Negations["\u2261"] = "\u2262";
            Negations["\u2282"] = "\u2284";
            Negations["\u2283"] = "\u2285";
            Negations["\u2286"] = "\u2288";
            Negations["\u2287"] = "\u2289";
            Negations["\u223C"] = "\u2241";
            Negations["\u2248"] = "\u2249";
            Negations["\u2243"] = "\u2244";
            Negations["\u2245"] = "\u2247";
            Negations["\u2223"] = "\u2224";
            Negations["\u2225"] = "\u2226";
        }

        private static void Sym(AtomKind kind, string text, params string[] names)
        {
            foreach (string n in names) Symbols[n] = new KeyValuePair<string, AtomKind>(text, kind);
        }

        private static void Big(string text, bool integral, params string[] names)
        {
            foreach (string n in names)
            {
                var a = new MAtom();
                a.Text = text;
                a.Kind = AtomKind.Op;
                a.BigOp = true;
                a.Integral = integral;
                a.Limits = !integral;
                BigOps[n] = a;
            }
        }
    }

    // -----------------------------------------------------------------------
    // \ce{...}: chemical formulas and equations, turned into ordinary maths.
    // 2H2O, SO4^2-, Fe^{3+}, NH4+, CuSO4*5H2O, H2O(l), A + B -> C, A <=> B,
    // ->[heat], ^{14}C.
    // -----------------------------------------------------------------------
    internal static class Chem
    {
        private static readonly Regex ArrowRx = new Regex(@"^(<-->|<->|<=>>|<<=>|<=>|->|<-|=)(?:\[([^\]]*)\])?(?:\[([^\]]*)\])?$");

        public static string ToTex(string ce)
        {
            var sb = new StringBuilder();
            bool lastWasFormula = false;
            foreach (string part in Split(ce ?? ""))
            {
                Match arrow = ArrowRx.Match(part);
                if (arrow.Success)
                {
                    string kind = arrow.Groups[1].Value;
                    if (kind == "=")
                    {
                        sb.Append(" = ");
                    }
                    else
                    {
                        string command = kind == "->" ? "\\xrightarrow" : kind == "<-" ? "\\xleftarrow"
                                       : kind == "<->" || kind == "<-->" ? "\\xleftrightarrow" : "\\xrightleftharpoons";
                        sb.Append(' ').Append(command);
                        if (arrow.Groups[3].Success && arrow.Groups[3].Length > 0)
                        {
                            sb.Append("[\\ce{").Append(arrow.Groups[3].Value).Append("}]");
                        }
                        sb.Append("{\\ce{").Append(arrow.Groups[2].Value).Append("}} ");
                    }
                    lastWasFormula = false;
                    continue;
                }
                if (part == "+")
                {
                    sb.Append(" + ");
                    lastWasFormula = false;
                    continue;
                }
                if (part == "^")
                {
                    sb.Append("\\uparrow ");
                    continue;
                }
                if (part == "v")
                {
                    sb.Append("\\downarrow ");
                    continue;
                }
                if (lastWasFormula) sb.Append("\\, ");
                sb.Append(Formula(part));
                lastWasFormula = true;
            }
            return sb.ToString();
        }

        // Splits on spaces, except inside {...}, [...] and $...$.
        private static List<string> Split(string text)
        {
            var parts = new List<string>();
            var current = new StringBuilder();
            int depth = 0;
            bool maths = false;
            foreach (char c in text)
            {
                if (c == '$') maths = !maths;
                else if (!maths && (c == '{' || c == '[')) depth++;
                else if (!maths && (c == '}' || c == ']')) depth--;
                if (char.IsWhiteSpace(c) && depth <= 0 && !maths)
                {
                    if (current.Length > 0) parts.Add(current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) parts.Add(current.ToString());
            return parts;
        }

        private static string Formula(string f)
        {
            var sb = new StringBuilder();
            int i = 0;
            bool expectCoefficient = true;
            while (i < f.Length)
            {
                char c = f[i];
                if (expectCoefficient)
                {
                    expectCoefficient = false;
                    Match coef = Regex.Match(f.Substring(i), @"^(\d+(?:\.\d+)?|\d+/\d+)(?=[A-Z(\[\\$])");
                    if (coef.Success)
                    {
                        string value = coef.Groups[1].Value;
                        int slash = value.IndexOf('/');
                        sb.Append(slash > 0 ? "\\tfrac{" + value.Substring(0, slash) + "}{" + value.Substring(slash + 1) + "}" : value);
                        i += coef.Length;
                        continue;
                    }
                }
                if (c == '$')
                {
                    int j = f.IndexOf('$', i + 1);
                    if (j < 0) j = f.Length;
                    sb.Append('{').Append(f.Substring(i + 1, j - i - 1)).Append('}');
                    i = j + 1;
                    continue;
                }
                if (c == '\\')
                {
                    int j = i + 1;
                    while (j < f.Length && char.IsLetter(f[j])) j++;
                    if (j == i + 1 && j < f.Length) j++;
                    sb.Append(f.Substring(i, j - i)).Append(' ');
                    i = j;
                    continue;
                }
                if (char.IsUpper(c))
                {
                    int j = i + 1;
                    while (j < f.Length && char.IsLower(f[j])) j++;
                    sb.Append("\\mathrm{").Append(f.Substring(i, j - i)).Append('}');
                    i = j;
                    continue;
                }
                if (char.IsDigit(c))
                {
                    int j = i;
                    while (j < f.Length && char.IsDigit(f[j])) j++;
                    sb.Append("_{").Append(f.Substring(i, j - i)).Append('}');
                    i = j;
                    continue;
                }
                if (c == '^' || c == '_')
                {
                    i++;
                    string script = ReadScript(f, ref i, c == '^');
                    sb.Append(c).Append('{').Append(c == '^' ? Charge(script) : script).Append('}');
                    continue;
                }
                if ((c == '+' || c == '-') && IsTrailingCharge(f, i))
                {
                    sb.Append("^{").Append(Charge(f.Substring(i))).Append('}');
                    i = f.Length;
                    continue;
                }
                if (c == '*' || c == '\u00B7' || (c == '.' && i + 1 < f.Length && !char.IsDigit(f[i + 1])))
                {
                    sb.Append("\\cdot ");
                    i++;
                    expectCoefficient = true;
                    continue;
                }
                if (c == '(' || c == '[')
                {
                    char close = c == '(' ? ')' : ']';
                    int j = f.IndexOf(close, i);
                    string inner = j > i ? f.Substring(i + 1, j - i - 1) : "";
                    if (Regex.IsMatch(inner, "^(aq|s|l|g|sol|cr|am|lc|sln|conc)$"))
                    {
                        sb.Append("\\mathrm{").Append(c).Append(inner).Append(close).Append('}');
                        i = j + 1;
                        continue;
                    }
                    sb.Append(c == '[' ? "[" : "(");
                    i++;
                    continue;
                }
                if (char.IsLower(c))
                {
                    sb.Append("\\mathrm{").Append(c).Append('}');
                    i++;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        // A run of + and - at the end of a formula, after its last element or
        // bracket: NH4+, Cl-, OH-.
        private static bool IsTrailingCharge(string f, int i)
        {
            for (int j = i; j < f.Length; j++)
            {
                if (f[j] != '+' && f[j] != '-') return false;
            }
            return i > 0;
        }

        private static string ReadScript(string f, ref int i, bool charge)
        {
            if (i < f.Length && f[i] == '{')
            {
                int depth = 1, start = ++i;
                while (i < f.Length && depth > 0)
                {
                    if (f[i] == '{') depth++;
                    else if (f[i] == '}') depth--;
                    i++;
                }
                return f.Substring(start, Math.Max(0, i - start - 1));
            }
            int begin = i;
            while (i < f.Length && (char.IsDigit(f[i]) || (charge && (f[i] == '+' || f[i] == '-')) || (!charge && char.IsLetter(f[i])))) i++;
            return f.Substring(begin, i - begin);
        }

        // "2-" with a proper minus, kept as one piece.
        private static string Charge(string text)
        {
            return text.Replace("-", "{-}").Replace("+", "{+}");
        }
    }

    // -----------------------------------------------------------------------
    // \SI{1.13}{\angstrom}, \si{\kilo\joule\per\mole}, \num{1e-3}: turned
    // into ordinary maths, like siunitx (with powers for \per).
    // -----------------------------------------------------------------------
    internal static class Units
    {
        private static readonly Dictionary<string, string> Prefixes = new Dictionary<string, string>
        {
            { "yocto", "y" }, { "zepto", "z" }, { "atto", "a" }, { "femto", "f" }, { "pico", "p" }, { "nano", "n" },
            { "micro", "\u03BC" }, { "milli", "m" }, { "centi", "c" }, { "deci", "d" }, { "deca", "da" }, { "deka", "da" },
            { "hecto", "h" }, { "kilo", "k" }, { "mega", "M" }, { "giga", "G" }, { "tera", "T" }, { "peta", "P" }
        };

        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>
        {
            { "metre", "m" }, { "meter", "m" }, { "gram", "g" }, { "second", "s" }, { "ampere", "A" }, { "kelvin", "K" },
            { "mole", "mol" }, { "mol", "mol" }, { "candela", "cd" }, { "hertz", "Hz" }, { "newton", "N" }, { "pascal", "Pa" },
            { "joule", "J" }, { "watt", "W" }, { "coulomb", "C" }, { "volt", "V" }, { "farad", "F" }, { "ohm", "\u03A9" },
            { "siemens", "S" }, { "weber", "Wb" }, { "tesla", "T" }, { "henry", "H" }, { "lumen", "lm" }, { "lux", "lx" },
            { "becquerel", "Bq" }, { "gray", "Gy" }, { "sievert", "Sv" }, { "katal", "kat" },
            { "degreeCelsius", "\u00B0C" }, { "celsius", "\u00B0C" }, { "litre", "L" }, { "liter", "L" },
            { "angstrom", "\u00C5" }, { "electronvolt", "eV" }, { "dalton", "Da" }, { "atomicmassunit", "u" },
            { "bar", "bar" }, { "atm", "atm" }, { "atmosphere", "atm" }, { "mmHg", "mmHg" }, { "torr", "Torr" },
            { "minute", "min" }, { "hour", "h" }, { "day", "d" }, { "degree", "\u00B0" }, { "arcminute", "\u2032" },
            { "arcsecond", "\u2033" }, { "percent", "\\%" }, { "hartree", "E_h" }, { "bohr", "a_0" }, { "calorie", "cal" },
            { "molar", "M" }, { "Molar", "M" }, { "debye", "D" }, { "wavenumber", "cm^{-1}" }, { "ppm", "ppm" },
            { "electronmass", "m_e" }, { "elementarycharge", "e" }, { "kilogram", "kg" }, { "kg", "kg" }, { "m", "m" },
            { "s", "s" }, { "g", "g" }, { "J", "J" }, { "K", "K" }, { "Hz", "Hz" }, { "L", "L" }, { "eV", "eV" }
        };

        public static string Quantity(string value, string unit)
        {
            string u = Unit(unit);
            bool tight = Regex.IsMatch(unit ?? "", @"^\s*(\\(degree|arcminute|arcsecond|percent)\s*|[\u00B0%])\s*$");
            return Number(value) + (tight ? "" : "\\,") + u;
        }

        public static string Number(string n)
        {
            n = (n ?? "").Trim();
            Match e = Regex.Match(n, @"^([+-]?[\d.,]*)\s*[eEdD]\s*([+-]?\d+)$");
            if (e.Success)
            {
                string mantissa = e.Groups[1].Value;
                string exponent = e.Groups[2].Value.TrimStart('+');
                return (mantissa.Length > 0 ? mantissa + "\\times " : "") + "10^{" + exponent + "}";
            }
            n = n.Replace("+-", "\\pm ");
            n = Regex.Replace(n, @"(?<=\d)\s*x\s*(?=\d)", "\\times ");
            return n;
        }

        public static string Angle(string text)
        {
            string[] parts = (text ?? "").Split(';');
            var sb = new StringBuilder();
            string[] marks = { "\u00B0", "\u2032", "\u2033" };
            for (int k = 0; k < parts.Length && k < 3; k++)
            {
                if (parts[k].Trim().Length == 0) continue;
                sb.Append(Number(parts[k])).Append(marks[k]);
            }
            return sb.ToString();
        }

        public static string Unit(string u)
        {
            u = (u ?? "").Trim();
            if (u.IndexOf('\\') < 0) return Literal(u);
            var units = new List<KeyValuePair<string, string>>();   // symbol, power
            string prefix = "";
            bool per = false;
            string nextPower = null;
            foreach (Match m in Regex.Matches(u, @"\\([A-Za-z]+)(?:\{([^}]*)\})?|([^\\\s]+)"))
            {
                if (m.Groups[3].Success)
                {
                    units.Add(new KeyValuePair<string, string>(Literal(m.Groups[3].Value), null));
                    continue;
                }
                string name = m.Groups[1].Value;
                string arg = m.Groups[2].Success ? m.Groups[2].Value : null;
                string symbol;
                if (Prefixes.TryGetValue(name, out symbol))
                {
                    prefix += symbol;
                }
                else if (Symbols.TryGetValue(name, out symbol) || name == "per" || name == "squared" || name == "cubed" ||
                         name == "square" || name == "cubic" || name == "tothe" || name == "raiseto")
                {
                    switch (name)
                    {
                        case "per": per = true; break;
                        case "square": nextPower = "2"; break;
                        case "cubic": nextPower = "3"; break;
                        case "raiseto": nextPower = arg; break;
                        case "squared":
                        case "cubed":
                        case "tothe":
                            if (units.Count > 0)
                            {
                                KeyValuePair<string, string> last = units[units.Count - 1];
                                string power = name == "squared" ? "2" : name == "cubed" ? "3" : arg;
                                bool negative = last.Value != null && last.Value.StartsWith("-");
                                units[units.Count - 1] = new KeyValuePair<string, string>(last.Key, (negative ? "-" : "") + power);
                            }
                            break;
                        default:
                            string p = nextPower;
                            if (per) p = "-" + (p ?? "1");
                            units.Add(new KeyValuePair<string, string>("\\mathrm{" + prefix + symbol + "}", p));
                            prefix = "";
                            per = false;
                            nextPower = null;
                            break;
                    }
                }
                else
                {
                    units.Add(new KeyValuePair<string, string>("\\mathrm{" + prefix + name + "}", per ? "-1" : null));
                    prefix = "";
                    per = false;
                }
            }
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> unit in units)
            {
                if (sb.Length > 0) sb.Append("\\,");
                sb.Append(unit.Key);
                if (unit.Value != null) sb.Append("^{").Append(unit.Value).Append('}');
            }
            return sb.ToString();
        }

        // Units written out: kJ mol^-1, kJ.mol^{-1}, m/s.
        public static string Literal(string u)
        {
            u = Regex.Replace(u ?? "", @"\^(-?\d+)", "^{$1}");
            u = Regex.Replace(u, @"(?<!\\)%", "\\%");
            u = Regex.Replace(u, @"[.~\s]+", "\\,");
            return "\\mathrm{" + u + "}";
        }
    }

    // -----------------------------------------------------------------------
    // Laying formulas out, after TeX: four styles (display, text, script,
    // scriptscript), its spacing between atoms, and its rules for scripts,
    // fractions and roots, with Cambria Math's proportions.
    // -----------------------------------------------------------------------
    internal sealed class MathLayout
    {
        public const int D = 0, T = 1, S = 2, SS = 3;

        // TeX's spacing between atoms, in eighteenths of an em: 3 thin,
        // 4 medium, 5 thick. Negative: only in display and text style.
        private static readonly int[,] Spacing =
        {
            //          Ord  Op  Bin  Rel  Open Close Punct Inner
            /* Ord   */ { 0,  3,  -4,  -5,  0,   0,    0,   -3 },
            /* Op    */ { 3,  3,   0,  -5,  0,   0,    0,   -3 },
            /* Bin   */ { -4, -4,  0,   0, -4,   0,    0,   -4 },
            /* Rel   */ { -5, -5,  0,   0, -5,   0,    0,   -5 },
            /* Open  */ { 0,  0,   0,   0,  0,   0,    0,    0 },
            /* Close */ { 0,  3,  -4,  -5,  0,   0,    0,   -3 },
            /* Punct */ { -3, -3,  0,  -3, -3,  -3,   -3,   -3 },
            /* Inner */ { -3, 3,  -4,  -5, -3,   0,   -3,   -3 }
        };

        private readonly double em;
        private readonly double axisRatio, xRatio;

        public MathLayout(double size)
        {
            em = size;
            Metrics plus = Fonts.Measure("+", 100, MFont.Math);
            axisRatio = (plus.Up - plus.Down) / 2 / 100;
            if (axisRatio < 0.15 || axisRatio > 0.4) axisRatio = 0.25;
            Metrics x = Fonts.Measure("x", 100, MFont.Math);
            xRatio = x.Up / 100;
            if (xRatio < 0.3 || xRatio > 0.7) xRatio = 0.46;
        }

        private double Size(int style)
        {
            return em * (style <= T ? 1 : style == S ? 0.71 : 0.55);
        }

        private static int ScriptOf(int style)
        {
            return style <= T ? S : SS;
        }

        private double Rule(int style)
        {
            return Math.Max(0.75, 0.066 * Size(style));
        }

        private double Axis(int style)
        {
            return axisRatio * Size(style);
        }

        private double XHeight(int style)
        {
            return xRatio * Size(style);
        }

        public MBox Layout(MNode node, int style)
        {
            if (node == null) return new MBox();
            var row = node as MRow;
            if (row != null) return Row(row, style);
            var atom = node as MAtom;
            if (atom != null) return Atom(atom, style);
            var scripts = node as MScripts;
            if (scripts != null) return Scripts(scripts, style);
            var frac = node as MFrac;
            if (frac != null) return Frac(frac, style);
            var sqrt = node as MSqrt;
            if (sqrt != null) return Sqrt(sqrt, style);
            var accent = node as MAccent;
            if (accent != null) return Accent(accent, style);
            var fenced = node as MFenced;
            if (fenced != null) return Fence(Layout(fenced.Body, style), fenced.Left, fenced.Right, style);
            var big = node as MBigDelim;
            if (big != null)
            {
                MBox d = Delimiter(big.Delim, big.Factor * Size(style), style) ?? new MBox();
                d.Kind = big.Kind;
                return d;
            }
            var space = node as MSpace;
            if (space != null)
            {
                var b = new MBox();
                b.W = space.Em * Size(style);
                return b;
            }
            var stack = node as MStack;
            if (stack != null) return Stack(stack, style);
            var array = node as MArray;
            if (array != null) return Array(array, style);
            var boxed = node as MBoxed;
            if (boxed != null) return Boxed(boxed, style);
            var phantom = node as MPhantom;
            if (phantom != null)
            {
                MBox inner = Layout(phantom.Body, style);
                var b = new MBox();
                b.W = inner.W;
                b.A = inner.A;
                b.D = inner.D;
                return b;
            }
            return new MBox();
        }

        private MBox Row(MRow row, int style)
        {
            var boxes = new List<MBox>();
            foreach (MNode item in row.Items)
            {
                var change = item as MStyle;
                if (change != null)
                {
                    style = change.Style;
                    continue;
                }
                boxes.Add(Layout(item, style));
            }
            // A + or - with nothing to its left, or after an operator or a
            // relation, is a sign rather than a binary operator.
            for (int k = 0; k < boxes.Count; k++)
            {
                if (boxes[k].Kind != AtomKind.Bin) continue;
                AtomKind before = k == 0 ? AtomKind.Bin : boxes[k - 1].Kind;
                AtomKind after = k + 1 < boxes.Count ? boxes[k + 1].Kind : AtomKind.Rel;
                if (before == AtomKind.Bin || before == AtomKind.Op || before == AtomKind.Rel || before == AtomKind.Open ||
                    before == AtomKind.Punct || after == AtomKind.Rel || after == AtomKind.Close || after == AtomKind.Punct)
                {
                    boxes[k].Kind = AtomKind.Ord;
                }
            }
            var box = new MBox();
            double x = 0;
            for (int k = 0; k < boxes.Count; k++)
            {
                if (k > 0) x += Gap(boxes[k - 1].Kind, boxes[k].Kind, style);
                box.Add(boxes[k], x, 0);
                x += boxes[k].W;
                box.A = Math.Max(box.A, boxes[k].A);
                box.D = Math.Max(box.D, boxes[k].D);
            }
            box.W = x;
            if (boxes.Count == 1)
            {
                // A group of one keeps what it holds for scripts (x^2 in {x^2}),
                // but counts as ordinary for spacing, as in TeX.
                box.Italic = boxes[0].Italic;
                box.Simple = boxes[0].Simple;
            }
            return box;
        }

        private double Gap(AtomKind a, AtomKind b, int style)
        {
            int v = Spacing[(int)a, (int)b];
            if (v < 0)
            {
                if (style >= S) return 0;
                v = -v;
            }
            return v / 18.0 * Size(style);
        }

        private MBox Atom(MAtom a, int style)
        {
            double size = Size(style);
            if (a.BigOp)
            {
                size *= style == D ? (a.Integral ? 1.75 : 1.5) : (a.Integral ? 1.25 : 1.1);
            }
            Metrics m = Fonts.Measure(a.Text, size, a.Font);
            var box = new MBox();
            box.W = m.Advance;
            box.A = Math.Max(0, m.Up);
            box.D = Math.Max(0, m.Down);
            box.Kind = a.Kind;
            box.Simple = !a.BigOp;
            box.Italic = a.Italic ? 0.07 * size : 0;
            box.Limits = a.Limits;
            box.ForceLimits = a.ForceLimits;
            box.Integral = a.Integral;
            double y = 0;
            if (a.BigOp)
            {
                // Centred on the maths axis, like the minus sign.
                y = Axis(style) - (m.Up - m.Down) / 2;
                box.A = m.Up + y;
                box.D = m.Down - y;
                if (a.Integral) box.Italic = 0.12 * size;
            }
            var op = new TextOp();
            op.Text = a.Text;
            op.Size = size;
            op.Font = a.Font;
            op.Y = y;
            op.Faint = a.Faint;
            box.Ops.Add(op);
            return box;
        }

        private MBox Scripts(MScripts n, int style)
        {
            MBox b = Layout(n.Base, style);
            int ss = ScriptOf(style);
            MBox sup = n.Sup != null ? Layout(n.Sup, ss) : null;
            MBox sub = n.Sub != null ? Layout(n.Sub, ss) : null;
            double size = Size(style);
            var box = new MBox();
            box.Kind = b.Kind;

            if ((b.Limits && style == D) || b.ForceLimits)
            {
                double w = Math.Max(b.W, Math.Max(sup != null ? sup.W : 0, sub != null ? sub.W : 0));
                double gap = 0.12 * size;
                box.Add(b, (w - b.W) / 2, 0);
                box.A = b.A;
                box.D = b.D;
                if (sup != null)
                {
                    double y = b.A + gap + sup.D;
                    box.Add(sup, (w - sup.W) / 2, y);
                    box.A = y + sup.A;
                }
                if (sub != null)
                {
                    double y = b.D + gap + sub.A;
                    box.Add(sub, (w - sub.W) / 2, -y);
                    box.D = y + sub.D;
                }
                box.W = w;
                return box;
            }

            box.Add(b, 0, 0);
            double xh = XHeight(style);
            double t = Rule(style);
            double supY = 0, subY = 0;
            if (sup != null)
            {
                double fromBase = b.Simple ? 0 : b.A - 0.38 * Size(ss);
                supY = Math.Max(Math.Max((style == D ? 0.42 : 0.37) * size, fromBase), sup.D + 0.25 * xh);
            }
            if (sub != null)
            {
                double fromBase = b.Simple ? 0 : b.D + 0.05 * Size(ss);
                subY = Math.Max(Math.Max((sup != null ? 0.26 : 0.16) * size, fromBase), sub.A - 0.8 * xh);
            }
            if (sup != null && sub != null)
            {
                double gap = (supY - sup.D) - (sub.A - subY);
                if (gap < 4 * t)
                {
                    subY += 4 * t - gap;
                    double lift = 0.8 * xh - (supY - sup.D);
                    if (lift > 0)
                    {
                        supY += lift;
                        subY -= lift;
                    }
                }
            }
            double x = b.W;
            double end = x;
            if (sup != null)
            {
                box.Add(sup, x + b.Italic, supY);
                end = Math.Max(end, x + b.Italic + sup.W);
            }
            if (sub != null)
            {
                double subX = b.Integral ? x - 0.3 * b.Italic : x;
                box.Add(sub, subX, -subY);
                end = Math.Max(end, subX + sub.W);
            }
            box.W = end + 0.05 * size;
            box.A = Math.Max(b.A, sup != null ? supY + sup.A : 0);
            box.D = Math.Max(b.D, sub != null ? subY + sub.D : 0);
            return box;
        }

        private MBox Frac(MFrac f, int outer)
        {
            int style = f.Style >= 0 ? f.Style : outer;
            int part = style == D ? T : style == T ? S : SS;
            MBox num = Layout(f.Num, part), den = Layout(f.Den, part);
            double size = Size(style);
            double t = f.Bar ? Rule(style) : 0;
            double axis = Axis(style);
            bool display = style == D;
            double clear = f.Bar ? (display ? 3 * Rule(style) : Math.Max(Rule(style), 0.09 * size))
                                 : (display ? 7 * Rule(style) : 3 * Rule(style));
            double numUp = Math.Max((display ? 0.68 : 0.40) * size, axis + t / 2 + clear + num.D);
            double denDown = Math.Max((display ? 0.69 : 0.35) * size, den.A + clear + t / 2 - axis);
            double pad = 0.1 * size;
            double w = Math.Max(num.W, den.W) + 2 * pad;
            var box = new MBox();
            box.Add(num, (w - num.W) / 2, numUp);
            box.Add(den, (w - den.W) / 2, -denDown);
            if (f.Bar)
            {
                var bar = new RuleOp();
                bar.X = pad * 0.6;
                bar.Y = axis - t / 2;
                bar.W = w - 1.2 * pad;
                bar.H = t;
                box.Ops.Add(bar);
            }
            box.W = w;
            box.A = numUp + num.A;
            box.D = denDown + den.D;
            box.Kind = AtomKind.Inner;
            if (f.Left != null || f.Right != null) return Fence(box, f.Left, f.Right, style);
            return box;
        }

        private MBox Sqrt(MSqrt q, int style)
        {
            MBox body = Layout(q.Body, style);
            double size = Size(style);
            double t = Rule(style);
            double clear = t + (style == D ? XHeight(style) : t) / 4;
            double top = Math.Max(body.A, XHeight(style)) + clear + t / 2;
            double bottom = Math.Max(body.D, 0.08 * size) + 0.04 * size;
            double h = top + bottom;
            double rw = 0.48 * size + 0.05 * h;
            var box = new MBox();
            MBox index = q.Index != null ? Layout(q.Index, SS) : null;
            double lead = index != null ? Math.Max(0, index.W - 0.5 * rw) : 0;
            double x0 = lead;

            box.Ops.Add(Line(t, x0, -bottom + 0.42 * h, x0 + 0.16 * rw, -bottom + 0.5 * h));
            box.Ops.Add(Line(1.9 * t, x0 + 0.16 * rw, -bottom + 0.5 * h, x0 + 0.45 * rw, -bottom));
            var rise = new LineOp();
            rise.Thickness = t;
            rise.Points = new[]
            {
                new Point(x0 + 0.45 * rw, -bottom), new Point(x0 + rw, top), new Point(x0 + rw + body.W + 0.12 * size, top)
            };
            box.Ops.Add(rise);
            box.Add(body, x0 + rw + 0.06 * size, 0);
            box.W = x0 + rw + body.W + 0.18 * size;
            box.A = top + t;
            box.D = bottom + t / 2;
            if (index != null)
            {
                double y = -bottom + 0.62 * h + index.D;
                box.Add(index, Math.Max(0, x0 + 0.42 * rw - index.W), y);
                box.A = Math.Max(box.A, y + index.A);
            }
            return box;
        }

        private static LineOp Line(double thickness, double x1, double y1, double x2, double y2)
        {
            var l = new LineOp();
            l.Thickness = thickness;
            l.Points = new[] { new Point(x1, y1), new Point(x2, y2) };
            return l;
        }

        private MBox Accent(MAccent a, int style)
        {
            MBox body = Layout(a.Body, style);
            double size = Size(style);
            double t = Rule(style);
            var box = new MBox();
            box.Add(body, 0, 0);
            box.W = body.W;
            box.A = body.A;
            box.D = body.D;
            box.Simple = body.Simple;
            double skew = body.Simple && body.Italic > 0 ? 0.09 * size : 0;

            if (a.Brace)
            {
                double hb = 0.28 * size;
                double w = Math.Max(body.W, 0.6 * size);
                var brace = new LineOp();
                brace.Thickness = t * 1.2;
                double sign = a.Under ? -1 : 1;
                double y0 = a.Under ? -(body.D + 0.12 * size) : body.A + 0.12 * size;
                brace.Points = new[]
                {
                    new Point(0, y0), new Point(hb * 0.45, y0 + sign * hb * 0.45), new Point(w / 2 - hb * 0.45, y0 + sign * hb * 0.45),
                    new Point(w / 2, y0 + sign * hb), new Point(w / 2 + hb * 0.45, y0 + sign * hb * 0.45),
                    new Point(w - hb * 0.45, y0 + sign * hb * 0.45), new Point(w, y0)
                };
                box.Ops.Add(brace);
                if (a.Under) box.D = -(y0 - hb) + t;
                else box.A = y0 + hb + t;
                box.W = Math.Max(box.W, w);
                box.ForceLimits = true;
                box.Limits = true;
                box.Simple = false;
                box.Kind = AtomKind.Op;
                return box;
            }

            if (a.Rule)
            {
                var rule = new RuleOp();
                rule.H = t;
                rule.W = body.W - (body.Simple ? 0.05 * size : 0);
                rule.X = body.Simple ? skew * 0.6 + 0.03 * size : 0;
                if (a.Under)
                {
                    rule.Y = -(body.D + 2.5 * t) - t;
                    box.D = -rule.Y + t;
                }
                else
                {
                    rule.Y = Math.Max(body.A, XHeight(style)) + 2.5 * t;
                    box.A = rule.Y + 2 * t;
                }
                box.Ops.Add(rule);
                return box;
            }

            double markSize = size * a.MarkSize;
            Metrics m = Fonts.Measure(a.Mark, markSize, MFont.Math);
            double inkW = m.Right - m.Left;
            double sx = 1;
            if (a.Wide && inkW > 0 && body.W > inkW * 1.3) sx = body.W * 0.95 / inkW;
            double gap = 0.05 * size;
            double baseTop = Math.Max(body.A, XHeight(style));
            double y = baseTop + gap + m.Down;   // the accent's ink starts just above the body
            var op = new TextOp();
            op.Text = a.Mark;
            op.Size = markSize;
            op.SX = sx;
            op.Y = y;
            op.X = body.W / 2 + skew - (m.Left + m.Right) / 2 * sx;
            box.Ops.Add(op);
            box.A = Math.Max(body.A, y + m.Up);
            return box;
        }

        private MBox Fence(MBox body, string left, string right, int style)
        {
            double axis = Axis(style);
            double height = 2 * Math.Max(body.A - axis, body.D + axis);
            var box = new MBox();
            double x = 0;
            MBox l = Delimiter(left, height, style);
            if (l != null)
            {
                box.Add(l, 0, 0);
                x += l.W;
            }
            else
            {
                x += 0.1 * Size(style);
            }
            box.Add(body, x, 0);
            x += body.W;
            MBox r = Delimiter(right, height, style);
            if (r != null)
            {
                box.Add(r, x, 0);
                x += r.W;
            }
            else
            {
                x += 0.1 * Size(style);
            }
            box.W = x;
            box.A = Math.Max(body.A, Math.Max(l != null ? l.A : 0, r != null ? r.A : 0));
            box.D = Math.Max(body.D, Math.Max(l != null ? l.D : 0, r != null ? r.D : 0));
            box.Kind = AtomKind.Inner;
            return box;
        }

        // A bracket at least as tall as height, centred on the axis.
        private MBox Delimiter(string d, double height, int style)
        {
            if (string.IsNullOrEmpty(d) || d == ".") return null;
            double size = Size(style);
            Metrics m = Fonts.Measure(d, size, MFont.Math);
            double ink = m.Up + m.Down;
            double sy = ink > 0 ? Math.Max(1, height * 1.06 / ink) : 1;
            double sx = Math.Min(1.5, 1 + (sy - 1) * 0.12);
            double y = sy > 1 ? Axis(style) - (m.Up - m.Down) / 2 * sy : 0;
            var op = new TextOp();
            op.Text = d;
            op.Size = size;
            op.SX = sx;
            op.SY = sy;
            op.Y = y;
            var box = new MBox();
            box.Ops.Add(op);
            box.W = m.Advance * sx;
            box.A = m.Up * sy + y;
            box.D = m.Down * sy - y;
            return box;
        }

        private MBox Stack(MStack n, int style)
        {
            int ss = ScriptOf(style);
            MBox over = n.Over != null ? Layout(n.Over, ss) : null;
            MBox under = n.Under != null ? Layout(n.Under, ss) : null;
            double size = Size(style);
            MBox b;
            if (n.Arrow != null)
            {
                double labels = Math.Max(over != null ? over.W : 0, under != null ? under.W : 0);
                b = Arrow(n.Arrow, Math.Max(1.6 * size, labels + 0.8 * size), style);
            }
            else
            {
                b = Layout(n.Base, style);
            }
            double w = Math.Max(b.W, Math.Max(over != null ? over.W : 0, under != null ? under.W : 0));
            double gap = 0.1 * size;
            var box = new MBox();
            box.Add(b, (w - b.W) / 2, 0);
            box.A = b.A;
            box.D = b.D;
            if (over != null)
            {
                double y = b.A + gap + over.D;
                box.Add(over, (w - over.W) / 2, y);
                box.A = y + over.A;
            }
            if (under != null)
            {
                double y = b.D + gap + under.A;
                box.Add(under, (w - under.W) / 2, -y);
                box.D = y + under.D;
            }
            box.W = w;
            box.Kind = n.Arrow != null ? AtomKind.Rel : b.Kind;
            return box;
        }

        // An arrow of the given width: a stretched glyph, or for plain arrows
        // a line with the glyph's head, so the head keeps its shape.
        private MBox Arrow(string glyph, double width, int style)
        {
            double size = Size(style);
            Metrics m = Fonts.Measure(glyph, size, MFont.Math);
            var box = new MBox();
            box.W = width;
            box.A = Math.Max(0, m.Up);
            box.D = Math.Max(0, m.Down);
            box.Kind = AtomKind.Rel;
            double inkW = m.Right - m.Left;
            bool plain = glyph == "\u2192" || glyph == "\u2190";
            if (plain && inkW > 0 && width > inkW)
            {
                var head = new TextOp();
                head.Text = glyph;
                head.Size = size;
                head.X = glyph == "\u2192" ? width - m.Right : -m.Left;
                box.Ops.Add(head);
                var shaft = new RuleOp();
                double t = Math.Max(0.75, 0.06 * size);
                shaft.H = t;
                shaft.Y = Axis(style) - t / 2;
                shaft.X = glyph == "\u2192" ? 0 : inkW * 0.5;
                shaft.W = width - inkW * 0.5;
                box.Ops.Add(shaft);
                return box;
            }
            var op = new TextOp();
            op.Text = glyph;
            op.Size = size;
            op.SX = inkW > 0 ? width / inkW : 1;
            op.X = -m.Left * op.SX;
            box.Ops.Add(op);
            return box;
        }

        private MBox Array(MArray a, int style)
        {
            int cellStyle = a.CellStyle >= 0 ? a.CellStyle : style;
            int rows = a.Rows.Count;
            int cols = 0;
            foreach (List<MNode> r in a.Rows) cols = Math.Max(cols, r.Count);
            var cells = new MBox[rows, cols];
            var colW = new double[cols];
            var rowA = new double[rows];
            var rowD = new double[rows];
            double size = Size(cellStyle);
            for (int r = 0; r < rows; r++)
            {
                rowA[r] = 0.72 * size;
                rowD[r] = 0.28 * size;
                for (int c = 0; c < a.Rows[r].Count; c++)
                {
                    MNode cell = a.Rows[r][c];
                    if (a.Pairs && c % 2 == 1)
                    {
                        // aligned: "&= b" spaces the = as if something stood before it.
                        var withEmpty = new MRow();
                        withEmpty.Items.Add(new MRow());
                        var inner = cell as MRow;
                        if (inner != null) withEmpty.Items.AddRange(inner.Items);
                        else withEmpty.Items.Add(cell);
                        cell = withEmpty;
                    }
                    MBox b = Layout(cell, cellStyle);
                    cells[r, c] = b;
                    colW[c] = Math.Max(colW[c], b.W);
                    rowA[r] = Math.Max(rowA[r], b.A);
                    rowD[r] = Math.Max(rowD[r], b.D);
                }
            }
            double rowGap = (a.Pairs ? 0.28 : 0.18) * size;
            double total = 0;
            for (int r = 0; r < rows; r++) total += rowA[r] + rowD[r] + (r > 0 ? rowGap : 0);
            var colX = new double[cols];
            double x = 0;
            for (int c = 0; c < cols; c++)
            {
                colX[c] = x;
                x += colW[c];
                if (c < cols - 1) x += a.Pairs && c % 2 == 0 ? 0 : a.Gap * size;
            }
            double axis = Axis(style);
            var box = new MBox();
            box.W = x;
            box.A = axis + total / 2;
            box.D = total / 2 - axis;
            double top = box.A;
            for (int r = 0; r < rows; r++)
            {
                if (r > 0) top -= rowGap;
                double baseline = top - rowA[r];
                for (int c = 0; c < cols; c++)
                {
                    MBox b = cells[r, c];
                    if (b == null) continue;
                    char align = c < a.Align.Length ? a.Align[c]
                               : a.Pairs ? (c % 2 == 0 ? 'r' : 'l')
                               : a.Align.Length > 0 ? a.Align[a.Align.Length - 1] : 'c';
                    double dx = align == 'r' ? colW[c] - b.W : align == 'l' ? 0 : (colW[c] - b.W) / 2;
                    box.Add(b, colX[c] + dx, baseline);
                }
                top = baseline - rowD[r];
            }
            box.Kind = AtomKind.Inner;
            return box;
        }

        private MBox Boxed(MBoxed b, int style)
        {
            MBox body = Layout(b.Body, style);
            double size = Size(style);
            double t = Rule(style);
            double pad = 0.22 * size;
            var box = new MBox();
            box.Add(body, pad + t, 0);
            box.W = body.W + 2 * (pad + t);
            box.A = body.A + pad + t;
            box.D = body.D + pad + t;
            box.Ops.Add(Rect(0, box.A - t, box.W, t));
            box.Ops.Add(Rect(0, -box.D, box.W, t));
            box.Ops.Add(Rect(0, -box.D, t, box.A + box.D));
            box.Ops.Add(Rect(box.W - t, -box.D, t, box.A + box.D));
            return box;
        }

        private static RuleOp Rect(double x, double y, double w, double h)
        {
            var r = new RuleOp();
            r.X = x;
            r.Y = y;
            r.W = w;
            r.H = h;
            return r;
        }
    }
}
