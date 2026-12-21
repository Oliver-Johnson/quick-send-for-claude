// ---------------------------------------------------------------------------
// The look shared by the box, the bubble and the panel: colours, fonts, the
// icons, smoked glass with a bright rim, small animations, and the glass
// buttons and switch. A port of the Windows version's Theme, Anim, GlassButton
// and ToggleSwitch, built in code like the rest (no XAML).
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    internal static class Look
    {
        // Inter comes with the app, so the text looks the same on every
        // distribution and the box's layout fits as designed.
        public static readonly FontFamily TextFont = new FontFamily("fonts:Inter#Inter");
        public static readonly FontFamily DisplayFont = TextFont;
        public static readonly FontFamily MonoFont = new FontFamily(
            "DejaVu Sans Mono, Noto Sans Mono, Liberation Mono, Ubuntu Mono, Cascadia Mono, Consolas, monospace");

        public static readonly Color AccentColor = Color.FromRgb(217, 119, 87);
        public static readonly Color AccentLight = Color.FromRgb(238, 150, 118);
        public static readonly Color AccentDeep = Color.FromRgb(196, 98, 68);

        public static readonly IBrush Fg = Solid(255, 255, 255, 255);
        public static readonly IBrush Fg2 = Solid(190, 255, 255, 255);
        public static readonly IBrush Fg3 = Solid(120, 255, 255, 255);
        public static readonly IBrush Accent = Solid(255, 217, 119, 87);
        public static readonly IBrush ErrorText = Solid(255, 255, 145, 135);
        public static readonly IBrush Bead = Solid(34, 255, 255, 255);
        public static readonly IBrush Well = Solid(85, 0, 0, 0);
        public static readonly IBrush Divider = Solid(34, 255, 255, 255);
        // Nearly opaque, so the page you're reading doesn't show through the text.
        public static readonly IBrush Smoked = Solid(240, 30, 30, 38);
        public static readonly IBrush Clear = Brushes.Transparent;

        public static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);
        public static readonly Cursor IBeam = new Cursor(StandardCursorType.Ibeam);

        public static IBrush Solid(byte a, byte r, byte g, byte b)
        {
            return new ImmutableSolidColorBrush(Color.FromArgb(a, r, g, b));
        }

        private static IBrush Gradient(double x0, double y0, double x1, double y1, params object[] stops)
        {
            var brush = new LinearGradientBrush();
            brush.StartPoint = new RelativePoint(x0, y0, RelativeUnit.Relative);
            brush.EndPoint = new RelativePoint(x1, y1, RelativeUnit.Relative);
            for (int i = 0; i + 1 < stops.Length; i += 2)
            {
                brush.GradientStops.Add(new GradientStop((Color)stops[i], (double)stops[i + 1]));
            }
            return brush.ToImmutable();
        }

        public static Color White(byte alpha)
        {
            return Color.FromArgb(alpha, 255, 255, 255);
        }

        // Outer rim: bright along the top where the light hits, fainter at the
        // sides, and a softer bounce of light along the bottom.
        public static IBrush OuterRim()
        {
            return Gradient(0.2, 0, 0.8, 1, White(235), 0.0, White(60), 0.35, White(30), 0.65, White(150), 1.0);
        }

        // Inner rim, one pixel in, gives the edge some thickness.
        public static IBrush InnerRim()
        {
            return Gradient(0, 0, 0, 1, White(70), 0.0, White(0), 0.3, White(0), 0.75, White(45), 1.0);
        }

        public static IBrush Sheen()
        {
            return Gradient(0, 0, 0, 1, White(62), 0.0, White(10), 0.45, White(0), 0.6, White(16), 1.0);
        }

        // A warm glow from the top-left corner, in the accent colour.
        public static IBrush Tint()
        {
            return Gradient(0, 0, 1, 1, Color.FromArgb(70, 217, 119, 87), 0.0, Color.FromArgb(0, 217, 119, 87), 0.65);
        }

        // The rim of a small glass bead (a button).
        public static IBrush BeadRim()
        {
            return Gradient(0, 0, 0, 1, White(150), 0.0, White(24), 0.55, White(70), 1.0);
        }

        public static IBrush AccentFill()
        {
            return Gradient(0, 0, 0, 1, Color.FromRgb(234, 140, 107), 0.0, Color.FromRgb(214, 114, 82), 0.5,
                Color.FromRgb(186, 88, 58), 1.0);
        }

        public static IBrush AccentRim()
        {
            return Gradient(0, 0, 0, 1, White(190), 0.0, White(40), 0.45, White(20), 0.7, White(90), 1.0);
        }

        // The glossy top half of a glass button, with a faint bounce of light
        // along the bottom.
        public static IBrush Gloss(byte strength)
        {
            return Gradient(0, 0, 0, 1, White(strength), 0.0, White((byte)(strength / 6)), 0.5, White(0), 0.62, White(18), 1.0);
        }

        public static BoxShadows Shadow(double offsetY, double blur, Color color, double opacity)
        {
            var s = new BoxShadow();
            s.OffsetY = offsetY;
            s.Blur = blur;
            s.Color = Color.FromArgb((byte)Math.Round(255 * Math.Max(0, Math.Min(1, opacity))), color.R, color.G, color.B);
            return new BoxShadows(s);
        }

        public static TextBlock Label(string text, double size, FontWeight weight, IBrush brush)
        {
            var t = new TextBlock();
            t.Text = text;
            t.FontFamily = TextFont;
            t.FontSize = size;
            t.FontWeight = weight;
            t.Foreground = brush;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.TextWrapping = TextWrapping.NoWrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        public static Icon Glyph(string icon, double size, IBrush brush)
        {
            var i = new Icon(icon, size, brush);
            i.HorizontalAlignment = HorizontalAlignment.Center;
            i.VerticalAlignment = VerticalAlignment.Center;
            return i;
        }

        // An icon followed by a word, centred: the inside of a button.
        public static Control IconText(string icon, string text, IBrush iconBrush, IBrush textBrush, bool bold)
        {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.VerticalAlignment = VerticalAlignment.Center;
            Icon glyph = Glyph(icon, 14, iconBrush);
            glyph.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(glyph);
            TextBlock word = Label(text, 13, bold ? FontWeight.SemiBold : FontWeight.Normal, textBrush);
            word.Margin = new Thickness(0, 0, 0, 1);
            row.Children.Add(word);
            return row;
        }

        // Styles for the parts of Avalonia's controls that don't fit the
        // glass: a text box with no box of its own (the field draws it).
        public static Styles ControlStyles()
        {
            var styles = new Styles();
            foreach (string state in new[] { "", ":pointerover", ":focus", ":focus-within", ":disabled" })
            {
                string s = state;
                var style = new Style(x =>
                {
                    Selector textBox = x.OfType<TextBox>().Class("bare");
                    if (s.Length > 0) textBox = textBox.Class(s);
                    return textBox.Template().OfType<Border>().Name("PART_BorderElement");
                });
                style.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.Transparent));
                style.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(0)));
                style.Setters.Add(new Setter(Layoutable.MinHeightProperty, 0.0));
                styles.Add(style);
            }
            var tip = new Style(x => x.OfType<ToolTip>());
            tip.Setters.Add(new Setter(TemplatedControl.FontFamilyProperty, TextFont));
            tip.Setters.Add(new Setter(TemplatedControl.FontSizeProperty, 12.5));
            styles.Add(tip);
            return styles;
        }
    }

    // -----------------------------------------------------------------------
    // Icons, drawn as strokes on a 16-unit grid (Windows uses its Segoe Fluent
    // Icons font, which Linux doesn't have).
    // -----------------------------------------------------------------------
    internal static class Icons
    {
        public const string Folder = "M1.5,4.5 C1.5,3.7 2.1,3 2.9,3 L6,3 L7.6,4.6 L13.1,4.6 C13.9,4.6 14.5,5.2 14.5,6 L14.5,11.6 C14.5,12.4 13.9,13 13.1,13 L2.9,13 C2.1,13 1.5,12.4 1.5,11.6 Z M1.5,6.6 L14.5,6.6";
        public const string FolderOpen = "M1.5,11.6 L1.5,4.4 C1.5,3.6 2.1,3 2.9,3 L6,3 L7.6,4.6 L12,4.6 C12.8,4.6 13.4,5.2 13.4,6 L13.4,7.2 M1.6,12.2 L3.4,7.9 C3.6,7.4 4,7.2 4.5,7.2 L14.2,7.2 C14.8,7.2 15.1,7.7 14.9,8.2 L13.2,12.3 C13,12.8 12.6,13 12.1,13 L2.6,13 C1.9,13 1.4,12.8 1.6,12.2 Z";
        public const string Chevron = "M3.5,6 L8,10.5 L12.5,6";
        public const string Close = "M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5";
        public const string Send = "M2.2,2.6 L14.2,8 L2.2,13.4 L4.2,8 Z M4.2,8 L8.8,8";
        public const string Document = "M4,1.5 L9.6,1.5 L12.5,4.4 L12.5,13.8 C12.5,14.2 12.2,14.5 11.8,14.5 L4.2,14.5 C3.8,14.5 3.5,14.2 3.5,13.8 L3.5,2.2 C3.5,1.8 3.8,1.5 4.2,1.5 Z M9.5,1.6 L9.5,4.5 L12.4,4.5 M5.8,7.5 L10.2,7.5 M5.8,9.7 L10.2,9.7 M5.8,11.9 L8.6,11.9";
        public const string Chat = "M2.5,3.8 C2.5,3 3.1,2.5 3.8,2.5 L12.2,2.5 C12.9,2.5 13.5,3 13.5,3.8 L13.5,9.7 C13.5,10.4 12.9,11 12.2,11 L7.2,11 L4.3,13.5 L4.3,11 L3.8,11 C3.1,11 2.5,10.4 2.5,9.7 Z";
        public const string Reply = "M6,3.5 L2.5,7 L6,10.5 M2.5,7 L9.5,7 C12,7 13.5,8.6 13.5,11 L13.5,12.5";
        public const string Check = "M3,8.6 L6.4,12 L13,4.6";
        public const string Warning = "M8,2 L14.6,13.6 L1.4,13.6 Z M8,6.2 L8,9.6 M8,11.7 L8,11.8";
        public const string Edit = "M10.6,2.4 C11.1,1.9 11.9,1.9 12.4,2.4 L13.6,3.6 C14.1,4.1 14.1,4.9 13.6,5.4 L5.6,13.4 L2.2,13.8 L2.6,10.4 Z M9.4,3.6 L12.4,6.6";
        public const string Copy = "M5.5,5.5 L12.8,5.5 C13.2,5.5 13.5,5.8 13.5,6.2 L13.5,13.8 C13.5,14.2 13.2,14.5 12.8,14.5 L6.2,14.5 C5.8,14.5 5.5,14.2 5.5,13.8 Z M3.5,10.5 L3.2,10.5 C2.8,10.5 2.5,10.2 2.5,9.8 L2.5,2.2 C2.5,1.8 2.8,1.5 3.2,1.5 L9.8,1.5 C10.2,1.5 10.5,1.8 10.5,2.2 L10.5,3";
        public const string Forward = "M2.5,8 L13,8 M9,4 L13,8 L9,12";
        public const string List = "M5.8,4 L13.8,4 M5.8,8 L13.8,8 M5.8,12 L13.8,12 M2.4,4 L2.5,4 M2.4,8 L2.5,8 M2.4,12 L2.5,12";
        public const string Flag = "M3.5,14.5 L3.5,1.8 M3.5,2.5 L12.8,2.5 L10.6,5.8 L12.8,9.1 L3.5,9.1";
        public const string Read = "M8,4.3 C6.4,3 4.3,2.6 1.8,2.9 L1.8,12.5 C4.3,12.2 6.4,12.6 8,13.9 C9.6,12.6 11.7,12.2 14.2,12.5 L14.2,2.9 C11.7,2.6 9.6,3 8,4.3 Z M8,4.3 L8,13.9";
        public const string History = "M2.6,4.9 A5.7,5.7 0 1 1 2.3,8.6 M2.4,2.2 L2.6,4.9 L5.3,4.7 M8,4.9 L8,8.2 L10.4,9.6";
        public const string NewBox = "M9.2,2.5 L13.5,2.5 L13.5,6.8 M13.3,2.7 L7.6,8.4 M6.8,3.5 L3.7,3.5 C3,3.5 2.5,4 2.5,4.7 L2.5,12.3 C2.5,13 3,13.5 3.7,13.5 L11.3,13.5 C12,13.5 12.5,13 12.5,12.3 L12.5,9.2";
        public const string ChevronLeft = "M10,3.5 L5.5,8 L10,12.5";
        public const string ChevronRight = "M6,3.5 L10.5,8 L6,12.5";
        public const string Shield = "M8,1.5 L13.5,3.5 L13.5,7.5 C13.5,11.1 11.3,13.4 8,14.6 C4.7,13.4 2.5,11.1 2.5,7.5 L2.5,3.5 Z M5.6,8 L7.3,9.7 L10.5,6.2";

        private static readonly Dictionary<string, Geometry> parsed = new Dictionary<string, Geometry>();

        public static Geometry Get(string data)
        {
            Geometry g;
            if (!parsed.TryGetValue(data, out g))
            {
                g = Geometry.Parse(data);
                parsed[data] = g;
            }
            return g;
        }
    }

    internal sealed class Icon : Control
    {
        private readonly Geometry geometry;
        private IBrush brush;

        public Icon(string data, double size, IBrush brush)
        {
            geometry = Icons.Get(data);
            this.brush = brush;
            Width = size;
            Height = size;
            IsHitTestVisible = false;
        }

        public IBrush Brush
        {
            get { return brush; }
            set
            {
                brush = value;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext dc)
        {
            double s = Math.Min(Bounds.Width, Bounds.Height) / 16.0;
            if (s <= 0 || brush == null) return;
            // About a pixel and a half wide at the usual sizes, never under one.
            double width = Math.Max(1.5, 1.05 / s);
            var pen = new Pen(brush, width, null, PenLineCap.Round, PenLineJoin.Round);
            using (dc.PushTransform(Matrix.CreateScale(s, s)))
            {
                dc.DrawGeometry(null, pen, geometry);
            }
        }
    }

    // -----------------------------------------------------------------------
    // Small animations: a value eased from one number to another, about 60
    // times a second. Starting a new one on the same target and property
    // replaces the old one, as in WPF.
    // -----------------------------------------------------------------------
    internal static class Anim
    {
        private sealed class Tween
        {
            public Action<double> Set;
            public double From, To, Ms;
            public long Start;
            public Func<double, double> Ease;
            public Action Done;
            public bool Forever;   // back and forth until stopped
        }

        private static readonly Dictionary<Tuple<object, string>, Tween> running = new Dictionary<Tuple<object, string>, Tween>();
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static DispatcherTimer timer;

        public static void Run(object target, string property, double from, double to, int ms,
            Func<double, double> ease, Action<double> set, Action done)
        {
            var t = new Tween();
            t.Set = set;
            t.From = from;
            t.To = to;
            t.Ms = Math.Max(1, ms);
            t.Start = clock.ElapsedMilliseconds;
            t.Ease = ease ?? Linear;
            t.Done = done;
            running[Tuple.Create(target, property)] = t;
            set(from);
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Render);
                timer.Interval = TimeSpan.FromMilliseconds(15);
                timer.Tick += delegate { Tick(); };
            }
            if (!timer.IsEnabled) timer.Start();
        }

        public static void Stop(object target, string property)
        {
            running.Remove(Tuple.Create(target, property));
        }

        private static void Tick()
        {
            long now = clock.ElapsedMilliseconds;
            var finished = new List<KeyValuePair<Tuple<object, string>, Tween>>();
            foreach (KeyValuePair<Tuple<object, string>, Tween> pair in new List<KeyValuePair<Tuple<object, string>, Tween>>(running))
            {
                Tween t = pair.Value;
                double p = (now - t.Start) / t.Ms;
                try
                {
                    if (t.Forever)
                    {
                        double cycle = p % 2;
                        double e = t.Ease(cycle <= 1 ? cycle : 2 - cycle);
                        t.Set(t.From + (t.To - t.From) * e);
                    }
                    else if (p >= 1)
                    {
                        t.Set(t.To);
                        finished.Add(pair);
                    }
                    else
                    {
                        t.Set(t.From + (t.To - t.From) * t.Ease(p));
                    }
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    finished.Add(pair);
                }
            }
            foreach (KeyValuePair<Tuple<object, string>, Tween> pair in finished)
            {
                Tween current;
                if (running.TryGetValue(pair.Key, out current) && current == pair.Value) running.Remove(pair.Key);
            }
            foreach (KeyValuePair<Tuple<object, string>, Tween> pair in finished)
            {
                if (pair.Value.Done == null) continue;
                try
                {
                    pair.Value.Done();
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
            }
            if (running.Count == 0 && timer != null) timer.Stop();
        }

        // ---- the properties the windows animate ----------------------------

        public static void Opacity(Visual v, double from, double to, int ms, Func<double, double> ease, Action done)
        {
            Run(v, "opacity", from, to, ms, ease, x => v.Opacity = x, done);
        }

        public static void Opacity(Visual v, double to, int ms, Func<double, double> ease)
        {
            Opacity(v, v.Opacity, to, ms, ease, null);
        }

        public static void Scale(ScaleTransform s, double from, double to, int ms, Func<double, double> ease)
        {
            Run(s, "scale", from, to, ms, ease, x =>
            {
                s.ScaleX = x;
                s.ScaleY = x;
            }, null);
        }

        public static void Scale(ScaleTransform s, double to, int ms, Func<double, double> ease)
        {
            Scale(s, s.ScaleX, to, ms, ease);
        }

        public static void ShiftY(TranslateTransform t, double from, double to, int ms, Func<double, double> ease)
        {
            Run(t, "y", from, to, ms, ease, y => t.Y = y, null);
        }

        public static void ShiftX(TranslateTransform t, double to, int ms, Func<double, double> ease)
        {
            Run(t, "x", t.X, to, ms, ease, x => t.X = x, null);
        }

        public static void Width(Layoutable c, double to, int ms, Func<double, double> ease)
        {
            double from = double.IsNaN(c.Width) ? c.Bounds.Width : c.Width;
            Run(c, "width", from, to, ms, ease, w => c.Width = w, null);
        }

        public static void Tint(SolidColorBrush brush, Color to, int ms)
        {
            Color from = brush.Color;
            Run(brush, "color", 0, 1, ms, null, p => brush.Color = Mix(from, to, p), null);
        }

        // Fades the opacity down and back up until stopped.
        public static void Pulse(Visual v, double low, int ms)
        {
            Run(v, "opacity", 1, low, ms, SineOut, x => v.Opacity = x, null);
            running[Tuple.Create((object)v, "opacity")].Forever = true;
        }

        public static void StopPulse(Visual v)
        {
            Stop(v, "opacity");
            v.Opacity = 1;
        }

        public static Color Mix(Color a, Color b, double p)
        {
            return Color.FromArgb(Lerp(a.A, b.A, p), Lerp(a.R, b.R, p), Lerp(a.G, b.G, p), Lerp(a.B, b.B, p));
        }

        private static byte Lerp(byte a, byte b, double p)
        {
            return (byte)Math.Max(0, Math.Min(255, Math.Round(a + (b - a) * p)));
        }

        // ---- easing, as WPF's CubicEase, BackEase, ElasticEase and SineEase
        //      with EasingMode.EaseOut ----------------------------------------

        public static double Linear(double t)
        {
            return t;
        }

        public static double EaseOut(double t)
        {
            double u = 1 - t;
            return 1 - u * u * u;
        }

        public static Func<double, double> Back(double amplitude)
        {
            return t =>
            {
                double u = 1 - t;
                return 1 - (u * u * u - u * amplitude * Math.Sin(Math.PI * u));
            };
        }

        public static double Spring(double t)
        {
            const double oscillations = 2, springiness = 6;
            double u = 1 - t;
            double expo = (Math.Exp(springiness * u) - 1) / (Math.Exp(springiness) - 1);
            return 1 - expo * Math.Sin((2 * Math.PI * oscillations + Math.PI / 2) * u);
        }

        public static double SineOut(double t)
        {
            return Math.Sin(t * Math.PI / 2);
        }
    }

    // -----------------------------------------------------------------------
    // Controls
    // -----------------------------------------------------------------------
    internal enum ButtonLook
    {
        Plain,   // just a hover glow
        Bead,    // a small piece of glass with a rim
        Accent   // filled with the accent colour
    }

    // A pill-shaped glass button that squishes when pressed and springs back.
    internal sealed class GlassButton : Border
    {
        public event Action Click;

        private readonly ScaleTransform scale = new ScaleTransform(1, 1);
        private readonly SolidColorBrush glow = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        private readonly Border under; // accent buttons only: the glow underneath
        private readonly double pressScale;
        private double haloLevel;
        private bool pressed;

        // width may be double.NaN to stretch.
        public GlassButton(Control content, double width, double height, ButtonLook look)
        {
            if (!double.IsNaN(width)) Width = width;
            Height = height;
            var radius = new CornerRadius(height / 2);
            CornerRadius = radius;
            Background = Brushes.Transparent;
            Cursor = Look.Hand;
            Focusable = false;
            RenderTransformOrigin = RelativePoint.Center;
            RenderTransform = scale;
            // Wide buttons squish less, or the movement looks exaggerated.
            pressScale = double.IsNaN(width) || width > 140 ? 0.97 : (width > 60 ? 0.92 : 0.86);

            // From the bottom up: halo (accent only) -> fill -> gloss -> hover
            // glow -> rim -> content.
            var layers = new Grid();
            if (look == ButtonLook.Accent)
            {
                // A soft glow of the accent colour spilling out underneath.
                under = new Border();
                under.CornerRadius = radius;
                under.Margin = new Thickness(3, 2, 3, 0);
                under.Background = Look.Accent;
                under.IsHitTestVisible = false;
                SetHalo(0);
                layers.Children.Add(under);
            }
            if (look != ButtonLook.Plain)
            {
                var face = new Border();
                face.CornerRadius = radius;
                face.Background = look == ButtonLook.Accent ? Look.AccentFill() : Look.Bead;
                face.IsHitTestVisible = false;
                layers.Children.Add(face);
                var gloss = new Border();
                gloss.CornerRadius = radius;
                gloss.Background = Look.Gloss(look == ButtonLook.Accent ? (byte)95 : (byte)50);
                gloss.IsHitTestVisible = false;
                layers.Children.Add(gloss);
            }
            var hover = new Border();
            hover.CornerRadius = radius;
            hover.Background = glow;
            hover.IsHitTestVisible = false;
            layers.Children.Add(hover);
            if (look != ButtonLook.Plain)
            {
                var rim = new Border();
                rim.CornerRadius = radius;
                rim.BorderThickness = new Thickness(1);
                rim.BorderBrush = look == ButtonLook.Accent ? Look.AccentRim() : Look.BeadRim();
                rim.IsHitTestVisible = false;
                layers.Children.Add(rim);
            }
            content.IsHitTestVisible = false;
            layers.Children.Add(content);
            Child = layers;

            byte hoverAlpha = look == ButtonLook.Accent ? (byte)24 : (byte)30;
            PointerEntered += delegate
            {
                Anim.Tint(glow, Color.FromArgb(hoverAlpha, 255, 255, 255), 140);
                if (under != null) Anim.Run(under, "halo", haloLevel, 1, 180, Anim.EaseOut, SetHalo, null);
            };
            PointerExited += delegate
            {
                Anim.Tint(glow, Color.FromArgb(0, 255, 255, 255), 200);
                if (under != null) Anim.Run(under, "halo", haloLevel, 0, 240, Anim.EaseOut, SetHalo, null);
            };
            PointerPressed += OnDown;
            PointerReleased += OnUp;
            PointerCaptureLost += delegate
            {
                if (pressed)
                {
                    pressed = false;
                    Spring();
                }
            };
        }

        public string ToolTipText
        {
            set { ToolTip.SetTip(this, value); }
        }

        // 0 at rest, 1 under the mouse.
        private void SetHalo(double level)
        {
            haloLevel = level;
            under.BoxShadow = Look.Shadow(3, 16 + 6 * level, Look.AccentColor, 0.5 + 0.35 * level);
        }

        private void OnDown(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            pressed = true;
            e.Pointer.Capture(this);
            Anim.Scale(scale, pressScale, 90, Anim.EaseOut);
        }

        private void OnUp(object sender, PointerReleasedEventArgs e)
        {
            if (!pressed) return;
            e.Handled = true;
            pressed = false;
            e.Pointer.Capture(null);
            Spring();
            Point p = e.GetPosition(this);
            if (p.X >= 0 && p.Y >= 0 && p.X <= Bounds.Width && p.Y <= Bounds.Height && Click != null) Click();
        }

        private void Spring()
        {
            Anim.Scale(scale, 1, 520, Anim.Spring);
        }
    }

    // An on/off switch: a glass pill with a knob that slides across, and a label.
    internal sealed class ToggleSwitch : Border
    {
        private const double TrackW = 36, TrackH = 20, KnobSize = 14, Inset = 3;
        private const double Travel = TrackW - KnobSize - 2 * Inset;

        private readonly SolidColorBrush trackFill = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        private readonly SolidColorBrush trackEdge = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
        private readonly SolidColorBrush knobFill = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255));
        private readonly TranslateTransform knobMove = new TranslateTransform();
        private readonly Border knob;
        private readonly TextBlock label;
        private bool on, pressed;

        public ToggleSwitch(string text)
        {
            Background = Brushes.Transparent;
            Cursor = Look.Hand;
            Focusable = false;

            var track = new Grid();
            track.Width = TrackW;
            track.Height = TrackH;
            track.VerticalAlignment = VerticalAlignment.Center;
            var face = new Border();
            face.CornerRadius = new CornerRadius(TrackH / 2);
            face.Background = trackFill;
            face.BorderBrush = trackEdge;
            face.BorderThickness = new Thickness(1);
            track.Children.Add(face);

            knob = new Border();
            knob.Width = KnobSize;
            knob.Height = KnobSize;
            knob.CornerRadius = new CornerRadius(KnobSize / 2);
            knob.Background = knobFill;
            knob.HorizontalAlignment = HorizontalAlignment.Left;
            knob.VerticalAlignment = VerticalAlignment.Center;
            knob.Margin = new Thickness(Inset, 0, 0, 0);
            knob.RenderTransform = knobMove;
            track.Children.Add(knob);

            label = Look.Label(text, 13, FontWeight.Normal, Look.Fg2);
            label.Margin = new Thickness(9, 0, 0, 1);

            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.Children.Add(track);
            row.Children.Add(label);
            Child = row;

            PointerEntered += delegate { if (!on) Anim.Tint(trackEdge, Color.FromArgb(170, 255, 255, 255), 140); };
            PointerExited += delegate { if (!on) Anim.Tint(trackEdge, Color.FromArgb(110, 255, 255, 255), 200); };
            PointerPressed += (s, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                pressed = true;
                e.Pointer.Capture(this);
                // The knob stretches while pressed.
                Anim.Width(knob, KnobSize + 4, 120, Anim.EaseOut);
                if (on) Anim.ShiftX(knobMove, Travel - 4, 120, Anim.EaseOut);
            };
            PointerReleased += (s, e) =>
            {
                if (!pressed) return;
                e.Handled = true;
                pressed = false;
                e.Pointer.Capture(null);
                Point p = e.GetPosition(this);
                bool inside = p.X >= 0 && p.Y >= 0 && p.X <= Bounds.Width && p.Y <= Bounds.Height;
                if (inside) on = !on;
                Apply();
            };
            PointerCaptureLost += delegate
            {
                if (pressed)
                {
                    pressed = false;
                    Apply();
                }
            };
        }

        public bool IsOn
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Apply();
            }
        }

        private void Apply()
        {
            Anim.Width(knob, KnobSize, 160, Anim.EaseOut);
            Anim.ShiftX(knobMove, on ? Travel : 0, 260, Anim.Back(0.45));
            Anim.Tint(trackFill, on ? Look.AccentColor : Color.FromArgb(26, 255, 255, 255), 180);
            Anim.Tint(trackEdge, on ? Look.AccentLight : Color.FromArgb(110, 255, 255, 255), 180);
            Anim.Tint(knobFill, on ? Colors.White : Color.FromArgb(215, 255, 255, 255), 180);
            label.Foreground = on ? Look.Fg : Look.Fg2;
        }
    }

    // -----------------------------------------------------------------------
    // A sheet of glass: soft shadow, smoked fill, warm tint, top sheen and a
    // double rim, with room around it in the window for the shadow.
    // -----------------------------------------------------------------------
    internal sealed class GlassSheet
    {
        public const double PadSide = 30, PadTop = 18, PadBottom = 46;

        public readonly Grid Root = new Grid();
        public readonly Border Glass = new Border();      // takes clicks anywhere, for dragging
        public readonly ScaleTransform Scale = new ScaleTransform(1, 1);
        public readonly TranslateTransform Shift = new TranslateTransform();

        public GlassSheet(Control content, double width, double height, double radius)
        {
            var host = new Grid();
            host.Width = width;
            host.Height = height;
            host.HorizontalAlignment = HorizontalAlignment.Left;
            host.VerticalAlignment = VerticalAlignment.Top;
            host.Margin = new Thickness(PadSide, PadTop, 0, 0);
            host.RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative);
            var transforms = new TransformGroup();
            transforms.Children.Add(Scale);
            transforms.Children.Add(Shift);
            host.RenderTransform = transforms;

            var shadow = new Border();
            shadow.CornerRadius = new CornerRadius(radius);
            shadow.Margin = new Thickness(2);
            shadow.Background = Brushes.Black;
            shadow.IsHitTestVisible = false;
            shadow.BoxShadow = Look.Shadow(10, 34, Colors.Black, 0.45);

            Glass.CornerRadius = new CornerRadius(radius);
            Glass.ClipToBounds = true;
            Glass.Background = Look.Smoked;
            var layers = new Grid();
            layers.Children.Add(Layer(Look.Tint(), null, 0));
            layers.Children.Add(Layer(Look.Sheen(), null, 0));
            layers.Children.Add(content);
            Border inner = Layer(null, Look.InnerRim(), radius - 1);
            inner.Margin = new Thickness(1);
            layers.Children.Add(inner);
            layers.Children.Add(Layer(null, Look.OuterRim(), radius));
            Glass.Child = layers;

            host.Children.Add(shadow);
            host.Children.Add(Glass);
            Root.Children.Add(host);
        }

        private static Border Layer(IBrush fill, IBrush rim, double radius)
        {
            var b = new Border();
            b.IsHitTestVisible = false;
            b.Background = fill;
            if (rim != null)
            {
                b.BorderBrush = rim;
                b.BorderThickness = new Thickness(1);
                b.CornerRadius = new CornerRadius(radius);
            }
            return b;
        }

        // Fades and springs the sheet in.
        public void PlayShow(Visual window, double from)
        {
            Anim.Opacity(window, 0, 1, 140, null, null);
            Anim.Scale(Scale, from, 1, 340, Anim.Back(0.5));
            Anim.ShiftY(Shift, 10, 0, 300, Anim.EaseOut);
        }

        public void PlayHide(Visual window, int ms, Action done)
        {
            Anim.Opacity(window, window.Opacity, 0, ms, null, done);
            Anim.Scale(Scale, 0.97, ms, Anim.EaseOut);
        }
    }

    // Settings every floating window of ours shares.
    internal static class FloatingWindow
    {
        public static void Setup(Window w, bool activate)
        {
            w.WindowDecorations = WindowDecorations.None;
            w.CanResize = false;
            w.CanMinimize = false;
            w.CanMaximize = false;
            w.ShowInTaskbar = false;
            w.Topmost = true;
            w.ShowActivated = activate;
            w.Background = Brushes.Transparent;
            w.TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            // Without a compositor there's no see-through: show smoked glass
            // to the window's edge instead of black corners.
            w.TransparencyBackgroundFallback = Look.Smoked;
            w.SizeToContent = SizeToContent.Manual;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.FontFamily = Look.TextFont;
            w.Icon = TrayApp.AppIcon;
            Desk.Track(w);
        }

        public static int Px(double dips, double scale)
        {
            return (int)Math.Round(dips * scale);
        }
    }
}
