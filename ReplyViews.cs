// ---------------------------------------------------------------------------
// Showing Claude's replies, in the same glass as the box:
//
//   ReplyBubble  pops up when a run finishes, without taking the keyboard
//                from what you're reading: the headline, plus buttons that
//                suit the reply (before/after, changelog, answer, findings,
//                or the options of a question).
//   ReplyPanel   the whole reply: tabs for the reply itself and the before
//                and after of every edit (stacked, or as tracked changes).
//
// The data comes from Replies.cs; TrayApp (IReplyHost) does the rest.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace ClaudeQuickSend
{
    // What the bubble and the panel need from the rest of the app.
    internal interface IReplyHost
    {
        AppState State { get; }
        void ShowPanel(Reply reply);
        void ShowPanel(Reply reply, ReplyPanel replacing);
        void OpenLog(Reply reply);
        void SendFollowUp(Reply reply, string instruction);
        void AnswerInBox(Reply reply);
        void EditInBox(Reply reply);
        void AllowTools(List<string> rules);
        bool TryGetBoxRect(out Native.RECT rect);
    }

    // -----------------------------------------------------------------------
    // Colours and icons for replies
    // -----------------------------------------------------------------------
    internal static class Palette
    {
        public static readonly Color Green = Color.FromRgb(124, 214, 152);
        public static readonly Color Red = Color.FromRgb(255, 138, 128);
        public static readonly Color Amber = Color.FromRgb(240, 192, 96);
        public static readonly Color Blue = Color.FromRgb(128, 182, 255);

        public static readonly Brush AddedText = Theme.Solid(255, 200, 250, 216);
        public static readonly Brush AddedBack = Theme.Solid(64, 80, 200, 120);
        public static readonly Brush RemovedText = Theme.Solid(255, 255, 200, 192);
        public static readonly Brush RemovedBack = Theme.Solid(70, 235, 85, 75);
        public static readonly Brush Card = Theme.Solid(64, 0, 0, 0);
        public static readonly Brush CardEdge = Theme.Solid(24, 255, 255, 255);
        public static readonly Brush CodeBack = Theme.Solid(30, 255, 255, 255);
        public static readonly Brush RowFill = Theme.Solid(18, 255, 255, 255);

        public static SolidColorBrush Of(Color c, byte alpha)
        {
            return Theme.Solid(alpha, c.R, c.G, c.B);
        }

        public static Color ForStatus(Reply r)
        {
            if (r.Failed) return Red;
            if (r.Format == ReplyFormat.Question) return Theme.AccentLight;
            if (r.Status == ReplyStatus.Partial) return Amber;
            return Green;
        }

        public static Color ForLevel(string level)
        {
            if (level == "error") return Red;
            if (level == "warning") return Amber;
            return Blue;
        }

        public static Color ForGroup(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.StartsWith("add") || n.StartsWith("new")) return Green;
            if (n.StartsWith("fix")) return Blue;
            if (n.StartsWith("remov") || n.StartsWith("delet") || n.StartsWith("cut")) return Red;
            return Theme.AccentLight;
        }
    }

    internal static class Glyphs
    {
        public const string Check = "\uE73E";
        public const string Close = "\uE711";
        public const string Warning = "\uE7BA";
        public const string Edit = "\uE70F";
        public const string Copy = "\uE8C8";
        public const string Document = "\uE8A5";
        public const string Forward = "\uE72A";
        public const string List = "\uE8FD";
        public const string Flag = "\uE7C1";
        public const string Chat = "\uE8BD";
        public const string Reply = "\uE97A";
        public const string Read = "\uE736";
        public const string Send = "\uE725";
        public const string Shield = "\uE83D";
        public const string Pin = "\uE718";
        public const string Pinned = "\uE840";
        public const string ChevronLeft = "\uE76B";
        public const string ChevronRight = "\uE76C";
    }

    internal static class Win
    {
        public const long WS_EX_NOACTIVATE = 0x08000000;

        private static readonly uint OwnProcess = (uint)Process.GetCurrentProcess().Id;

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public static bool IsOurs(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid == OwnProcess;
        }

        // The display you're working on: the one with the window you're in,
        // or the mouse if that's the desktop or the taskbar.
        public static IntPtr ActiveMonitor()
        {
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground != IntPtr.Zero && !Native.IsShellWindow(foreground))
            {
                return Native.MonitorOfWindow(foreground);
            }
            Native.POINT p;
            Native.GetCursorPos(out p);
            return Native.MonitorAt(p.X, p.Y);
        }
    }

    // -----------------------------------------------------------------------
    // A floating sheet of glass: the window the bubble and the panel share.
    // -----------------------------------------------------------------------
    internal abstract class FloatingSheet : Window
    {
        protected const double PadSide = 30, PadTop = 18, PadBottom = 46, EdgeGap = 20;

        protected IntPtr Hwnd;
        protected IntPtr Monitor;
        protected double GlassW, GlassH;
        protected bool UserPlaced;

        private readonly ScaleTransform hostScale = new ScaleTransform(1, 1);
        private readonly TranslateTransform hostShift = new TranslateTransform();
        private readonly ShadowClickThrough clickThrough;
        private bool dragging, closing;
        private bool moving;               // in MoveGlass, to movedX, movedY
        private int movedX, movedY;

        protected FloatingSheet(bool noActivate)
        {
            clickThrough = new ShadowClickThrough(this, PadSide, PadTop, PadBottom, 0);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = !noActivate;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            FontFamily = Theme.TextFont;
            // Ideal, not Display (the box's mode): Display snaps letter widths
            // to whole pixels, so where a line wraps depends on the display's
            // scaling. The sheet's text is measured before the window exists
            // (to size it), and if that layout is reused on a display with
            // other scaling, each line is drawn past its end and the next
            // line repeats the overflow. Ideal wraps the same everywhere.
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            SourceInitialized += delegate
            {
                Hwnd = new WindowInteropHelper(this).Handle;
                Native.AddExStyle(Hwnd, Native.WS_EX_TOOLWINDOW | (noActivate ? Win.WS_EX_NOACTIVATE : 0));
            };
            // On a display with different scaling the window's size in pixels
            // changes; put it back where it belongs.
            DpiChanged += delegate
            {
                if (dragging || closing || !IsVisible || Monitor == IntPtr.Zero) return;
                if (!UserPlaced)
                {
                    Dispatcher.BeginInvoke(new Action(Place));
                }
                else if (moving)
                {
                    // Opening in another panel's place on that display.
                    int x = movedX, y = movedY;
                    Dispatcher.BeginInvoke(new Action(delegate { if (!closing) MoveGlass(x, y); }));
                }
            };
        }

        public bool IsClosing
        {
            get { return closing; }
        }

        protected abstract void Place();

        // Wraps content in the glass (shadow, smoked fill, warm tint, sheen,
        // double rim) and makes that the window's content.
        protected Grid SetGlass(UIElement content, double width, double height, double radius)
        {
            GlassW = width;
            GlassH = height;
            clickThrough.Radius = radius;
            Width = width + 2 * PadSide;
            Height = height + PadTop + PadBottom;

            var host = new Grid();
            host.Width = width;
            host.Height = height;
            host.HorizontalAlignment = HorizontalAlignment.Left;
            host.VerticalAlignment = VerticalAlignment.Top;
            host.Margin = new Thickness(PadSide, PadTop, 0, 0);
            host.RenderTransformOrigin = new Point(0.5, 1);
            var transforms = new TransformGroup();
            transforms.Children.Add(hostScale);
            transforms.Children.Add(hostShift);
            host.RenderTransform = transforms;

            var shadow = new Border();
            shadow.CornerRadius = new CornerRadius(radius);
            shadow.Margin = new Thickness(2);
            shadow.Background = Brushes.Black;
            shadow.IsHitTestVisible = false;
            var effect = new DropShadowEffect();
            effect.BlurRadius = 34;
            effect.ShadowDepth = 10;
            effect.Direction = 270;
            effect.Opacity = 0.45;
            effect.Color = Colors.Black;
            shadow.Effect = effect;

            var glass = new Grid();
            glass.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
            glass.Background = Theme.Smoked; // hit-testable everywhere, so any gap drags the sheet
            glass.MouseLeftButtonDown += OnGlassMouseDown;
            glass.Children.Add(Layer(Theme.Tint(), null, 0));
            glass.Children.Add(Layer(Theme.Sheen(), null, 0));
            glass.Children.Add(content);
            Border inner = Layer(null, Theme.InnerRim(), radius - 1);
            inner.Margin = new Thickness(1);
            glass.Children.Add(inner);
            glass.Children.Add(Layer(null, Theme.OuterRim(), radius));

            host.Children.Add(shadow);
            host.Children.Add(glass);
            var root = new Grid();
            root.Children.Add(host);
            Content = root;
            return glass;
        }

        private static Border Layer(Brush fill, Brush rim, double radius)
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

        private void OnGlassMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.Handled || e.ChangedButton != MouseButton.Left) return;
            dragging = true;
            try
            {
                DragMove();
                UserPlaced = true;
            }
            catch (InvalidOperationException)
            {
            }
            dragging = false;
            if (Hwnd != IntPtr.Zero) Monitor = Native.MonitorOfWindow(Hwnd);
        }

        // Shows the sheet off-screen first, so it knows the display's scaling
        // once it's moved there, then fades and springs it in.
        protected void Appear()
        {
            Opacity = 0;
            Show();
            Place();
            Anim.FromTo(this, OpacityProperty, 0, 1, 150, null);
            Anim.FromTo(hostScale, ScaleTransform.ScaleXProperty, 0.95, 1, 340, Anim.Back(0.5));
            Anim.FromTo(hostScale, ScaleTransform.ScaleYProperty, 0.95, 1, 340, Anim.Back(0.5));
            Anim.FromTo(hostShift, TranslateTransform.YProperty, 10, 0, 300, Anim.EaseOut());
        }

        public virtual void FadeAway()
        {
            if (closing) return;
            closing = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130));
            fade.Completed += delegate { Close(); };
            BeginAnimation(OpacityProperty, fade);
            Anim.To(hostScale, ScaleTransform.ScaleXProperty, 0.97, 130, Anim.EaseOut());
            Anim.To(hostScale, ScaleTransform.ScaleYProperty, 0.97, 130, Anim.EaseOut());
        }

        // The glass's top-left corner, in pixels, for the box's remembered
        // spot (say, bottom-right) on Monitor.
        protected void AnchorOnMonitor(AppState state, out int x, out int y)
        {
            double s = Native.MonitorScale(Monitor);
            Native.RECT work = Native.MonitorInfo(Monitor).rcWork;
            int gap = Px(EdgeGap, s);
            int freeX = Math.Max(0, work.Width - Px(GlassW, s) - 2 * gap);
            int freeY = Math.Max(0, work.Height - Px(GlassH, s) - 2 * gap);
            x = work.Left + gap + (int)Math.Round(state.PlaceX * freeX);
            y = work.Top + gap + (int)Math.Round(state.PlaceY * freeY);
        }

        // Moves a spot on Monitor clear of what's already there.
        protected void KeepClear(ref int x, ref int y, List<Area> taken)
        {
            double s = Native.MonitorScale(Monitor);
            Native.RECT work = Native.MonitorInfo(Monitor).rcWork;
            int edge = Px(EdgeGap, s);
            Placement.KeepClear(ref x, ref y, Px(GlassW, s), Px(GlassH, s), Px(12, s), taken,
                new Area(work.Left + edge, work.Top + edge, work.Right - edge, work.Bottom - edge));
        }

        protected void MoveGlass(int x, int y)
        {
            if (Hwnd == IntPtr.Zero || Monitor == IntPtr.Zero) return;
            double s = Native.MonitorScale(Monitor);
            movedX = x;
            movedY = y;
            moving = true;
            Native.SetWindowPos(Hwnd, IntPtr.Zero, x - Px(PadSide, s), y - Px(PadTop, s),
                Px(GlassW + 2 * PadSide, s), Px(GlassH + PadTop + PadBottom, s),
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            moving = false;
        }

        protected static int Px(double dips, double scale)
        {
            return (int)Math.Round(dips * scale);
        }
    }

    // A StackPanel that WPF never clips to the room it was given. The bubble's
    // glass is sized from a layout done before its window exists, without the
    // window's rounding to whole pixels, so in the window its content can need
    // a pixel or two more. WPF would then clip the content to its own box,
    // cutting square the left corners of the rows, which reach past that edge.
    // The extra pixel or two falls in the empty space at the bottom instead.
    internal sealed class UnclippedStack : StackPanel
    {
        protected override Geometry GetLayoutClip(Size layoutSlotSize)
        {
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // The bubble that appears when Claude finishes
    // -----------------------------------------------------------------------
    internal sealed class ReplyBubble : FloatingSheet
    {
        private const double W = 392, Radius = 20;
        private const int MaxOptions = 4, MaxTickOptions = 6;

        private readonly Reply reply;
        private readonly IReplyHost host;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private Action ticksChanged;      // updates the Send button

        public ReplyBubble(Reply reply, IReplyHost host) : base(true)
        {
            this.reply = reply;
            this.host = host;
            Title = "Claude's reply";

            FrameworkElement content = Build(CutsQuestionShort());
            content.Measure(new Size(W, double.PositiveInfinity));
            SetGlass(content, W, Math.Ceiling(content.DesiredSize.Height), Radius);

            bool waits = reply.Format == ReplyFormat.Question && reply.Options.Count > 0;
            timer.Interval = TimeSpan.FromSeconds(waits ? Settings.QuestionBubbleSeconds : Settings.BubbleSeconds);
            timer.Tick += delegate
            {
                timer.Stop();
                FadeAway();
            };
            // Stays while the mouse is over it.
            MouseEnter += delegate { timer.Stop(); };
            MouseLeave += delegate
            {
                // Waits for you once you've ticked something.
                if (IsClosing || Picks.Ready(reply).Count > 0) return;
                timer.Interval = TimeSpan.FromSeconds(Math.Min(timer.Interval.TotalSeconds, 6));
                timer.Start();
            };
        }

        public Reply Reply
        {
            get { return reply; }
        }

        public void Open()
        {
            Appear();
            timer.Start();
        }

        // The box opened or closed: move out of its way.
        public void Reposition()
        {
            if (IsVisible && !IsClosing && !UserPlaced) Place();
        }

        public override void FadeAway()
        {
            timer.Stop();
            base.FadeAway();
        }

        // Next to the box if it's open (above it when it sits low on the
        // display), otherwise at the box's spot on the display you're using.
        protected override void Place()
        {
            if (Hwnd == IntPtr.Zero) return;
            Native.RECT box;
            bool boxShown = host.TryGetBoxRect(out box);
            Monitor = boxShown ? Native.MonitorAt(box.Left + box.Width / 2, box.Top + box.Height / 2) : Win.ActiveMonitor();
            int x, y;
            if (!boxShown)
            {
                AnchorOnMonitor(host.State, out x, out y);
            }
            else
            {
                double s = Native.MonitorScale(Monitor);
                Native.RECT work = Native.MonitorInfo(Monitor).rcWork;
                int gw = Px(GlassW, s), gh = Px(GlassH, s), gap = Px(12, s);
                bool roomAbove = box.Top - gap - gh >= work.Top;
                bool roomBelow = box.Bottom + gap + gh <= work.Bottom;
                bool above = roomAbove && (host.State.PlaceY >= 0.5 || !roomBelow);
                x = box.Left + (int)Math.Round((box.Width - gw) * host.State.PlaceX);
                y = above ? box.Top - gap - gh : box.Bottom + gap;
                x = Math.Max(work.Left, Math.Min(x, work.Right - gw));
                y = Math.Max(work.Top, Math.Min(y, work.Bottom - gh));
            }
            List<Area> taken = ReplyPanel.PinnedAreas();
            if (taken.Count > 0 && boxShown) taken.Add(new Area(box.Left, box.Top, box.Right, box.Bottom));
            KeepClear(ref x, ref y, taken);
            MoveGlass(x, y);
        }

        // Whether the bubble has to cut a question short, so it needs a button
        // to the panel, which shows all of it. A copy of the bubble is laid
        // out to find out, so the bubble itself is built once, with the
        // button or without it.
        private bool CutsQuestionShort()
        {
            if (reply.RunFailed || reply.Format != ReplyFormat.Question) return false;
            if (reply.Options.Count > (reply.PickMany ? MaxTickOptions : MaxOptions)) return true;
            FrameworkElement trial = Build(false);
            trial.Measure(new Size(W, double.PositiveInfinity));
            trial.Arrange(new Rect(0, 0, W, trial.DesiredSize.Height));
            return Views.CutShort(trial);
        }

        private FrameworkElement Build(bool readMore)
        {
            var stack = new UnclippedStack();
            stack.Margin = new Thickness(16, 12, 10, 14);

            // Status, folder and time, and a close button.
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FrameworkElement badge = Views.StatusBadge(reply, 22);
            badge.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(badge);
            TextBlock meta = Theme.Label(Views.MetaLine(reply, false), 12, FontWeights.Normal, Theme.Fg3);
            meta.Margin = new Thickness(9, 0, 6, 1);
            Grid.SetColumn(meta, 1);
            top.Children.Add(meta);
            var close = new GlassButton(Theme.Glyph(Glyphs.Close, 9, Theme.Fg2), 26, 26, ButtonLook.Plain);
            close.ToolTip = "Dismiss";
            close.Click += FadeAway;
            Grid.SetColumn(close, 2);
            top.Children.Add(close);
            stack.Children.Add(top);

            TextBlock head = Views.Text(reply.Headline, 14.5, FontWeights.SemiBold, Theme.Fg);
            head.Margin = new Thickness(1, 7, 8, 0);
            Views.MaxLines(head, 3);
            stack.Children.Add(head);

            if (!reply.RunFailed && reply.Format == ReplyFormat.Question)
            {
                string question = Views.PlainText(reply.Details);
                if (question.Length > 0)
                {
                    TextBlock q = Views.Text(question, 13, FontWeights.Normal, Theme.Fg2);
                    q.Margin = new Thickness(1, 6, 8, 0);
                    Views.MaxLines(q, 4);
                    stack.Children.Add(q);
                }
                if (reply.PickMany) AddTickRows(stack);
                else AddRows(stack, reply.Options, MaxOptions, 2);
            }
            else if (!reply.RunFailed)
            {
                AddRows(stack, reply.Suggestions, 2, Views.AllLines);
            }

            var bar = new StackPanel();
            bar.Orientation = Orientation.Horizontal;
            bar.HorizontalAlignment = HorizontalAlignment.Right;
            bar.Margin = new Thickness(0, 12, 4, 0);
            AddButtons(bar, readMore);
            stack.Children.Add(bar);
            return stack;
        }

        private void AddRows(StackPanel stack, List<string> items, int max, int lines)
        {
            if (items.Count == 0) return;
            var list = new StackPanel();
            list.Margin = new Thickness(-6, 8, 2, 0);
            for (int i = 0; i < items.Count && i < max; i++)
            {
                string instruction = items[i];
                list.Children.Add(Views.ActionRow(Glyphs.Forward, instruction, lines, "Send this to Claude", delegate
                {
                    host.SendFollowUp(reply, instruction);
                    FadeAway();
                }));
            }
            stack.Children.Add(list);
        }

        // The options of a question that takes several: tick them, then Send.
        private void AddTickRows(StackPanel stack)
        {
            var list = new StackPanel();
            list.Margin = new Thickness(-6, 8, 2, 0);
            for (int i = 0; i < reply.Options.Count && i < MaxTickOptions; i++)
            {
                list.Children.Add(Views.TickRow(reply, reply.Options[i], 2, delegate { ticksChanged(); }));
            }
            stack.Children.Add(list);
        }

        private void AddButtons(Panel bar, bool readMore)
        {
            Action openLog = delegate
            {
                host.OpenLog(reply);
                FadeAway();
            };
            Action openPanel = delegate { host.ShowPanel(reply); };
            if (reply.Status == ReplyStatus.Failed)
            {
                bar.Children.Add(Views.Button(Glyphs.Document, "Read more", true, "Open the log", openLog));
                return;
            }
            switch (reply.Format)
            {
                case ReplyFormat.Question:
                    // With Send there isn't room for all four; the panel has the log too.
                    if (!reply.PickMany || !readMore)
                    {
                        bar.Children.Add(Views.Button(Glyphs.Document, "Log", false, "Open the log", openLog));
                    }
                    if (readMore)
                    {
                        bar.Children.Add(Views.Button(Glyphs.Read, "Read more", false, "See the whole question", openPanel));
                    }
                    bar.Children.Add(Views.Button(Glyphs.Reply, "Reply\u2026", !reply.PickMany, "Write your own answer in the box",
                        delegate
                        {
                            FadeAway();
                            host.AnswerInBox(reply);
                        }));
                    if (reply.PickMany)
                    {
                        bar.Children.Add(Views.SendTicked(reply, delegate
                        {
                            host.SendFollowUp(reply, Picks.Join(Picks.Ready(reply)));
                            FadeAway();
                        }, out ticksChanged));
                    }
                    break;
                case ReplyFormat.Brief:
                    bar.Children.Add(Views.Button(Glyphs.Document, "Read more", reply.Edits.Count == 0,
                        "Open the log: Claude's whole reply", openLog));
                    if (reply.Edits.Count > 0)
                    {
                        bar.Children.Add(Views.Button(Glyphs.Edit, "Before / after", true, "See exactly what changed", openPanel));
                    }
                    break;
                default:
                    bar.Children.Add(Views.Button(Glyphs.Document, "Log", false, "Open the log", openLog));
                    bar.Children.Add(Views.Button(PrimaryGlyph(), PrimaryLabel(), true, null, openPanel));
                    break;
            }
        }

        private string PrimaryLabel()
        {
            switch (reply.Format)
            {
                case ReplyFormat.Changes: return reply.Edits.Count > 0 ? "Before / after" : "Read more";
                case ReplyFormat.Changelog: return "Changelog";
                case ReplyFormat.Answer: return "Read answer";
                case ReplyFormat.Findings:
                    int n = reply.Findings.Count;
                    return n == 0 ? "Findings" : n == 1 ? "1 finding" : n + " findings";
                default: return "Read more";
            }
        }

        private string PrimaryGlyph()
        {
            switch (reply.Format)
            {
                case ReplyFormat.Changes: return Glyphs.Edit;
                case ReplyFormat.Changelog: return Glyphs.List;
                case ReplyFormat.Findings: return Glyphs.Flag;
                default: return Glyphs.Read;
            }
        }
    }

    // -----------------------------------------------------------------------
    // The whole reply
    // -----------------------------------------------------------------------
    internal sealed class ReplyPanel : FloatingSheet
    {
        private const double W = 580, Radius = 22, Side = 20;
        private const double BodyW = W - 2 * Side;
        private const double RowReach = 8;   // clickable rows start this far left of the text, so the words in them line up with it
        private const int MaxCards = 40;

        private readonly Reply reply;
        private readonly IReplyHost host;
        private readonly List<string> tabNames = new List<string>();
        private readonly List<FrameworkElement> tabViews = new List<FrameworkElement>();
        private int editsTab = -1;
        private Segmented tabs;
        private FrameworkElement viewToggle;
        private ScrollViewer scroller;
        private Border page;
        private Border thumb;
        private Grid body;
        private double dragFromY, dragFromOffset;
        private IntPtr previousWindow;
        private bool keepPreviousWindow;
        private Reply older, newer;            // the messages either side of it in History
        private bool pinned;                   // stays open when another reply opens
        private GlassButton pinButton, closeButton;
        private TextBlock pinIcon;
        private Border navHolder;
        private bool hasSpot;                  // open where the panel it replaces was
        private int spotX, spotY;
        private bool spotFits;                 // the panel it replaces was all on the display

        public ReplyPanel(Reply reply, IReplyHost host) : base(false)
        {
            this.reply = reply;
            this.host = host;
            Title = "Claude's reply";
            Monitor = Win.ActiveMonitor();
            FindNeighbours();

            DefineTabs();

            var layout = new Grid();
            layout.Margin = new Thickness(Side, 16, Side, 14);
            foreach (GridLength h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            {
                layout.RowDefinitions.Add(new RowDefinition { Height = h });
            }
            FrameworkElement header = BuildHeader();
            layout.Children.Add(header);
            FrameworkElement asked = BuildYouAsked();
            Grid.SetRow(asked, 1);
            layout.Children.Add(asked);
            FrameworkElement bar = BuildTabBar();
            Grid.SetRow(bar, 2);
            layout.Children.Add(bar);
            body = BuildBody();
            Grid.SetRow(body, 3);
            layout.Children.Add(body);
            FrameworkElement footer = BuildFooter();
            Grid.SetRow(footer, 4);
            layout.Children.Add(footer);

            // As tall as the first tab needs, with room for the others to be
            // read without much scrolling, up to most of the display.
            double chrome = 16 + 14;
            foreach (FrameworkElement part in new[] { header, asked, bar, footer })
            {
                part.Measure(new Size(BodyW, double.PositiveInfinity));
                chrome += part.DesiredSize.Height;
            }
            double content = 0;
            for (int i = 0; i < tabViews.Count; i++)
            {
                FrameworkElement view = i == editsTab ? BuildEdits(false) : tabViews[i];
                view.Measure(new Size(BodyW, double.PositiveInfinity));
                double needs = view.DesiredSize.Height;
                content = Math.Max(content, i == 0 ? needs : Math.Min(needs, 420));
            }
            double s = Native.MonitorScale(Monitor);
            double room = Native.MonitorInfo(Monitor).rcWork.Height / s - 2 * EdgeGap;
            double height = Math.Max(150, Math.Min(Math.Min(860, room), Math.Ceiling(chrome + content + 4)));
            SetGlass(layout, W, height, Radius);

            if (tabViews.Count > 0) ShowTab(0);
            PreviewKeyDown += OnKey;
            Closed += delegate { pinnedPanels.Remove(this); };
            SourceInitialized += delegate { HwndSource.FromHwnd(Hwnd).AddHook(NoteWindowBehind); };
        }

        public Reply Reply
        {
            get { return reply; }
        }

        public void Open()
        {
            IntPtr foreground = Native.GetForegroundWindow();
            if (!keepPreviousWindow) previousWindow = Behind(foreground);
            Appear();
            TakeKeyboard();
        }

        private void TakeKeyboard()
        {
            Activate();
            Native.SetForegroundWindow(Hwnd);
            Focus();
        }

        // Closing gives the keyboard back to what you were reading.
        public override void FadeAway()
        {
            if (IsClosing) return;
            GiveBackKeyboard();
            base.FadeAway();
        }

        private void GiveBackKeyboard()
        {
            if (IsActive && previousWindow != IntPtr.Zero && Native.IsWindow(previousWindow))
            {
                Native.SetForegroundWindow(previousWindow);
            }
        }

        // The window to give the keyboard back to, given the one in front:
        // that one, or if it's a pinned panel, the one you were in before it.
        public static IntPtr Behind(IntPtr foreground)
        {
            ReplyPanel panel = pinnedPanels.Find(delegate(ReplyPanel p) { return p.Hwnd == foreground; });
            if (panel != null) return panel.previousWindow;
            return Win.IsOurs(foreground) ? IntPtr.Zero : foreground;
        }

        // Before a click gives the panel the keyboard, notes which window had
        // it: a pinned panel is there while you move between others.
        private IntPtr NoteWindowBehind(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x21;
            if (msg == WM_MOUSEACTIVATE)
            {
                IntPtr foreground = Native.GetForegroundWindow();
                if (foreground != IntPtr.Zero && !Win.IsOurs(foreground)) previousWindow = foreground;
            }
            return IntPtr.Zero;
        }

        // ---- pinning -------------------------------------------------------

        // Every pinned panel, whichever box it came from: other windows open
        // clear of them.
        private static readonly List<ReplyPanel> pinnedPanels = new List<ReplyPanel>();

        public bool Pinned
        {
            get { return pinned; }
        }

        private void SetPinned(bool on)
        {
            if (on == pinned) return;
            pinned = on;
            pinnedPanels.Remove(this);
            if (on)
            {
                pinnedPanels.Add(this);
                UserPlaced = true; // it stays where it is from now on
            }
            ShowPinState();
        }

        private void ShowPinState()
        {
            pinIcon.Text = pinned ? Glyphs.Pinned : Glyphs.Pin;
            pinIcon.Foreground = pinned ? Theme.Accent : Theme.Fg2;
            pinButton.ToolTip = pinned
                ? "Unpin (Ctrl+P): close when another reply opens"
                : "Pin (Ctrl+P): stay open when another reply opens";
            closeButton.ToolTip = pinned ? "Close" : "Close (Esc)";
        }

        // Finished with the panel for now: closes it, or if it's pinned, just
        // gives the keyboard back.
        private void LetGo()
        {
            if (pinned) GiveBackKeyboard();
            else FadeAway();
        }

        // The pinned panel already showing this reply, if there is one.
        public static ReplyPanel PinnedFor(Reply reply)
        {
            return pinnedPanels.Find(delegate(ReplyPanel p)
            {
                return !p.IsClosing && (p.reply == reply ||
                    (reply.LogPath != null && string.Equals(p.reply.LogPath, reply.LogPath, StringComparison.OrdinalIgnoreCase)));
            });
        }

        public void ComeForward()
        {
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground != Hwnd) previousWindow = Behind(foreground);
            TakeKeyboard();
        }

        // Where the pinned panels are on screen, in pixels.
        public static List<Area> PinnedAreas()
        {
            var areas = new List<Area>();
            foreach (ReplyPanel p in pinnedPanels)
            {
                Native.RECT win;
                if (p.IsClosing || !p.IsVisible || !Native.GetWindowRect(p.Hwnd, out win)) continue;
                double s = Native.MonitorScale(Native.MonitorOfWindow(p.Hwnd));
                int left = win.Left + Px(PadSide, s), top = win.Top + Px(PadTop, s);
                areas.Add(new Area(left, top, left + Px(p.GlassW, s), top + Px(p.GlassH, s)));
            }
            return areas;
        }

        // A pinned panel is still there when newer messages arrive, so its
        // "3 of 12" and the arrows either side of it need bringing up to date.
        public static void RefreshPinned()
        {
            foreach (ReplyPanel p in pinnedPanels)
            {
                p.FindNeighbours();
                p.navHolder.Child = p.BuildNav();
            }
        }

        private void FindNeighbours()
        {
            older = History.Step(reply, -1);
            newer = History.Step(reply, +1);
        }

        protected override void Place()
        {
            if (Hwnd == IntPtr.Zero) return;
            if (hasSpot)
            {
                hasSpot = false;
                UserPlaced = true;
                // The one it replaces may have been shorter.
                if (spotFits)
                {
                    double s = Native.MonitorScale(Monitor);
                    Native.RECT work = Native.MonitorInfo(Monitor).rcWork;
                    spotY = Math.Max(work.Top, Math.Min(spotY, work.Bottom - Px(GlassH, s)));
                }
                MoveGlass(spotX, spotY);
                return;
            }
            if (UserPlaced) return;
            int x, y;
            AnchorOnMonitor(host.State, out x, out y);
            KeepClear(ref x, ref y, PinnedAreas());
            MoveGlass(x, y);
        }

        // Opens in place of another panel (stepping through History): where
        // you moved that one, and closing gives the keyboard back to what you
        // were reading before either.
        public void TakePlaceOf(ReplyPanel other)
        {
            previousWindow = other.previousWindow;
            keepPreviousWindow = true;
            if (other.Monitor != IntPtr.Zero) Monitor = other.Monitor;
            Native.RECT win;
            if (other.UserPlaced && other.Hwnd != IntPtr.Zero && Native.GetWindowRect(other.Hwnd, out win))
            {
                double s = Native.MonitorScale(Monitor);
                spotX = win.Left + Px(PadSide, s);
                spotY = win.Top + Px(PadTop, s);
                spotFits = spotY + Px(other.GlassH, s) <= Native.MonitorInfo(Monitor).rcWork.Bottom;
                hasSpot = true;
            }
            if (other.pinned) SetPinned(true);
        }

        // The next older (-1) or newer (+1) message from this folder.
        private void Step(int direction)
        {
            Reply to = direction < 0 ? older : newer;
            if (to != null) host.ShowPanel(to, this);
        }

        // ---- tabs ----------------------------------------------------------

        private void DefineTabs()
        {
            FrameworkElement main = BuildMain();
            string mainName = MainTabName();
            bool editsFirst = reply.Format == ReplyFormat.Changes || (reply.Format == ReplyFormat.Brief && main == null);
            if (main != null && !editsFirst) AddTab(mainName, main);
            if (reply.Edits.Count > 0)
            {
                editsTab = tabViews.Count;
                AddTab("Before / after", null);
            }
            if (main != null && editsFirst) AddTab(mainName, main);
        }

        private void AddTab(string name, FrameworkElement view)
        {
            tabNames.Add(name);
            tabViews.Add(view);
        }

        private string MainTabName()
        {
            switch (reply.Format)
            {
                case ReplyFormat.Answer: return "Answer";
                case ReplyFormat.Changelog: return "Changelog";
                case ReplyFormat.Findings: return reply.Findings.Count > 0 ? "Findings \u00B7 " + reply.Findings.Count : "Findings";
                case ReplyFormat.Question: return "Question";
                case ReplyFormat.Changes: return "Notes";
                default: return "Summary";
            }
        }

        private void ShowTab(int index)
        {
            if (index < 0 || index >= tabViews.Count) return;
            page.Child = index == editsTab ? BuildEdits(host.State.TrackChanges) : tabViews[index];
            scroller.ScrollToTop();
            if (viewToggle != null) viewToggle.Visibility = index == editsTab ? Visibility.Visible : Visibility.Hidden;
            if (tabs != null) tabs.Select(index);
        }

        private int CurrentTab
        {
            get { return tabs != null ? tabs.Selected : 0; }
        }

        // ---- header, tabs and footer --------------------------------------

        private FrameworkElement BuildHeader()
        {
            var g = new Grid();
            g.Margin = new Thickness(0, 0, -6, 12);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement badge = Views.StatusBadge(reply, 26);
            badge.Margin = new Thickness(0, 1, 12, 0);
            g.Children.Add(badge);

            var text = new StackPanel();
            TextBlock head = Views.Text(reply.Headline, 16, FontWeights.SemiBold, Theme.Fg);
            head.FontFamily = Theme.DisplayFont;
            text.Children.Add(head);
            TextBlock meta = Views.Text(Views.MetaLine(reply, true), 12, FontWeights.Normal, Theme.Fg3);
            meta.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(meta);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);

            var close = new GlassButton(Theme.Glyph(Glyphs.Close, 10, Theme.Fg2), 30, 30, ButtonLook.Plain);
            close.Click += FadeAway;
            closeButton = close;
            pinIcon = Theme.Glyph(Glyphs.Pin, 12, Theme.Fg2);
            pinButton = new GlassButton(pinIcon, 30, 30, ButtonLook.Plain);
            pinButton.Click += delegate { SetPinned(!pinned); };
            ShowPinState();
            var corner = new StackPanel();
            corner.Orientation = Orientation.Horizontal;
            corner.VerticalAlignment = VerticalAlignment.Top;
            corner.Margin = new Thickness(8, -4, 0, 0);
            corner.Children.Add(pinButton);
            corner.Children.Add(close);
            Grid.SetColumn(corner, 3);
            g.Children.Add(corner);

            navHolder = new Border();
            navHolder.Child = BuildNav();
            Grid.SetColumn(navHolder, 2);
            g.Children.Add(navHolder);
            return g;
        }

        // Older and newer messages from this folder, either side of where
        // this one is: "3 of 12". Null if it's the only one.
        private FrameworkElement BuildNav()
        {
            if (older == null && newer == null) return null;
            var nav = new StackPanel();
            nav.Orientation = Orientation.Horizontal;
            nav.VerticalAlignment = VerticalAlignment.Top;
            nav.Margin = new Thickness(8, -4, 0, 0);
            nav.Children.Add(NavButton(Glyphs.ChevronLeft, "Older message (\u2190)", older != null, -1));
            TextBlock where = Views.Text(History.Position(reply), 11.5, FontWeights.Normal, Theme.Fg3);
            where.TextWrapping = TextWrapping.NoWrap;
            where.VerticalAlignment = VerticalAlignment.Center;
            where.Margin = new Thickness(2, 0, 2, 1);
            nav.Children.Add(where);
            nav.Children.Add(NavButton(Glyphs.ChevronRight, "Newer message (\u2192)", newer != null, +1));
            return nav;
        }

        private GlassButton NavButton(string glyph, string tip, bool enabled, int direction)
        {
            var b = new GlassButton(Theme.Glyph(glyph, 10, Theme.Fg2), 26, 30, ButtonLook.Plain);
            b.ToolTip = tip;
            if (!enabled)
            {
                b.Opacity = 0.3;
                b.IsHitTestVisible = false;
            }
            b.Click += delegate { Step(direction); };
            return b;
        }

        // What you sent, under the headline: two lines, and the rest on a click.
        private FrameworkElement BuildYouAsked()
        {
            string sent = (reply.Instruction ?? "").Trim();
            var card = new Border();
            if (sent.Length == 0)
            {
                card.Visibility = Visibility.Collapsed;
                return card;
            }
            card.CornerRadius = new CornerRadius(11);
            card.Background = Theme.Solid(14, 255, 255, 255);
            card.Padding = new Thickness(RowReach + 2, 7, 12, 8);
            card.Margin = new Thickness(-RowReach, 0, 0, 12);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock you = Views.Text("You", 13, FontWeights.SemiBold, Theme.Fg3);
            you.Margin = new Thickness(0, 0, 8, 0);
            Views.MaxLines(you, 1);
            // Beside the first line: held to one line's height, it would
            // otherwise be centred against a longer instruction.
            you.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(you);
            TextBlock t = Views.Text(sent, 13, FontWeights.Normal, Theme.Fg2);
            Views.MaxLines(t, 2);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            card.Child = g;
            double twoLines = t.MaxHeight;
            bool expanded = false;
            card.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            card.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!expanded && !Views.CutShort(t)) return;
                expanded = !expanded;
                t.MaxHeight = expanded ? double.PositiveInfinity : twoLines;
                card.ToolTip = expanded ? "Show less" : "Show all of it";
            };
            card.Loaded += delegate
            {
                if (!Views.CutShort(t)) return;
                card.Cursor = Cursors.Hand;
                card.ToolTip = "Show all of it";
            };
            return card;
        }

        private FrameworkElement BuildTabBar()
        {
            var g = new Grid();
            bool many = tabNames.Count > 1;
            if (!many && editsTab < 0)
            {
                g.Visibility = Visibility.Collapsed;
                return g;
            }
            g.Margin = new Thickness(0, 0, 0, 12);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (many)
            {
                var names = new List<string>(tabNames);
                if (editsTab >= 0) names[editsTab] = "Before / after \u00B7 " + reply.Edits.Count;
                tabs = new Segmented(names.ToArray(), 0);
                tabs.HorizontalAlignment = HorizontalAlignment.Left;
                tabs.Changed += ShowTab;
                g.Children.Add(tabs);
            }
            if (editsTab >= 0)
            {
                var toggle = new Segmented(new[] { "Stacked", "Track changes" }, host.State.TrackChanges ? 1 : 0);
                toggle.ToolTip = "Stacked: the old text above the new.\nTrack changes: one text, with cuts struck through and additions highlighted.";
                toggle.Changed += delegate(int i)
                {
                    host.State.TrackChanges = i == 1;
                    host.State.Save();
                    if (CurrentTab == editsTab) ShowTab(editsTab);
                };
                Grid.SetColumn(toggle, 1);
                g.Children.Add(toggle);
                viewToggle = toggle;
            }
            return g;
        }

        private Grid BuildBody()
        {
            var g = new Grid();
            scroller = new ScrollViewer();
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroller.Focusable = false;
            scroller.CanContentScroll = false;
            scroller.ScrollChanged += delegate { UpdateThumb(); };
            // The scroller cuts off whatever is outside it, so it reaches as
            // far left as the rows do (or their rounded corners would be cut
            // square), and the page inside starts back where the text does.
            scroller.Margin = new Thickness(-RowReach, 0, 0, 0);
            page = new Border();
            page.Padding = new Thickness(RowReach, 0, 0, 0);
            scroller.Content = page;
            g.Children.Add(scroller);

            // Nothing beyond the headline: just the header and the buttons.
            if (tabViews.Count == 0) g.Visibility = Visibility.Collapsed;

            // A slim scroll thumb in the margin, in place of the standard scroll bar.
            thumb = new Border();
            thumb.Width = 12;
            thumb.Background = Brushes.Transparent;
            thumb.HorizontalAlignment = HorizontalAlignment.Right;
            thumb.VerticalAlignment = VerticalAlignment.Top;
            thumb.Cursor = Cursors.Hand;
            thumb.Visibility = Visibility.Collapsed;
            var bead = new Border();
            bead.Width = 4;
            bead.CornerRadius = new CornerRadius(2);
            bead.HorizontalAlignment = HorizontalAlignment.Center;
            var beadFill = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
            bead.Background = beadFill;
            thumb.Child = bead;
            thumb.MouseEnter += delegate { Anim.Tint(beadFill, Color.FromArgb(140, 255, 255, 255), 120); };
            thumb.MouseLeave += delegate { if (!thumb.IsMouseCaptured) Anim.Tint(beadFill, Color.FromArgb(70, 255, 255, 255), 200); };
            thumb.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                dragFromY = e.GetPosition(body).Y;
                dragFromOffset = scroller.VerticalOffset;
                thumb.CaptureMouse();
            };
            thumb.MouseMove += (s, e) =>
            {
                if (!thumb.IsMouseCaptured) return;
                double track = scroller.ViewportHeight - thumb.Height;
                if (track <= 0) return;
                double dy = e.GetPosition(body).Y - dragFromY;
                scroller.ScrollToVerticalOffset(dragFromOffset + dy * (scroller.ExtentHeight - scroller.ViewportHeight) / track);
            };
            thumb.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                thumb.ReleaseMouseCapture();
                Anim.Tint(beadFill, Color.FromArgb(70, 255, 255, 255), 200);
            };
            g.Children.Add(thumb);
            return g;
        }

        private void UpdateThumb()
        {
            double extent = scroller.ExtentHeight, viewport = scroller.ViewportHeight;
            if (viewport <= 0 || extent <= viewport + 1)
            {
                thumb.Visibility = Visibility.Collapsed;
                return;
            }
            thumb.Visibility = Visibility.Visible;
            double h = Math.Max(30, viewport * viewport / extent);
            double top = (viewport - h) * scroller.VerticalOffset / (extent - viewport);
            thumb.Height = h;
            thumb.Margin = new Thickness(0, top, -16, 0);
        }

        private FrameworkElement BuildFooter()
        {
            var stack = new StackPanel();
            stack.Margin = new Thickness(0, 12, 0, 0);

            if (reply.Denied.Count > 0) AddRefusals(stack);

            if (reply.Suggestions.Count > 0 && !reply.RunFailed)
            {
                var list = new StackPanel();
                list.Margin = new Thickness(-RowReach, 0, 0, 8);
                foreach (string suggestion in reply.Suggestions) AddSendRow(list, suggestion);
                stack.Children.Add(list);
            }

            var bar = new StackPanel();
            bar.Orientation = Orientation.Horizontal;
            bar.HorizontalAlignment = HorizontalAlignment.Right;
            TextBlock copyWord;
            GlassButton copy = Views.Button(Glyphs.Copy, "Copy", false, "Copy the reply as text (Ctrl+C)", null, out copyWord);
            copy.Click += delegate
            {
                if (!CopyReply()) return;
                copyWord.Text = "Copied";
                var t = new DispatcherTimer();
                t.Interval = TimeSpan.FromSeconds(1.6);
                t.Tick += delegate
                {
                    t.Stop();
                    copyWord.Text = "Copy";
                };
                t.Start();
            };
            bar.Children.Add(copy);
            bar.Children.Add(Views.Button(Glyphs.Document, "Open log", false,
                "The whole run in Notepad: your instruction, Claude's reply and any errors",
                delegate { host.OpenLog(reply); }));
            if ((reply.Instruction ?? "").Trim().Length > 0)
            {
                bar.Children.Add(Views.Button(Glyphs.Edit, "Send again\u2026", false,
                    "Put this instruction back in the box, to change it and send it again", delegate
                    {
                        LetGo();
                        host.EditInBox(reply);
                    }));
            }
            bar.Children.Add(Views.Button(Glyphs.Send, "New message", true,
                "Write your next instruction (Ctrl+N)", NewMessage));
            stack.Children.Add(bar);
            return stack;
        }

        // What Claude tried but wasn't allowed to, with a button to allow it
        // from now on, and then one to try again.
        private void AddRefusals(StackPanel stack)
        {
            var texts = new List<string>();
            foreach (Denial d in reply.Denied) texts.Add(d.Text);
            List<string> rules = reply.RulesToAllow();

            var row = new Grid();
            row.Margin = new Thickness(0, 0, 0, 10);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock icon = Theme.Glyph(Glyphs.Warning, 13, Palette.Of(Palette.Amber, 255));
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(1, 2, 0, 0);
            row.Children.Add(icon);
            TextBlock what = Views.Text("Claude wasn't allowed to: " + string.Join("; ", texts.ToArray()),
                12.5, FontWeights.Normal, Theme.Fg2);
            Views.MaxLines(what, 2);
            what.VerticalAlignment = VerticalAlignment.Center;
            what.ToolTip = string.Join("\n", texts.ToArray());
            Grid.SetColumn(what, 1);
            row.Children.Add(what);
            stack.Children.Add(row);
            if (rules.Count == 0) return;

            string names = Permissions.Describe(rules);
            Border retry = null;
            retry = Views.ActionRow(Glyphs.Forward, "Try again now that " + names + (rules.Count == 1 ? " is" : " are") + " allowed",
                1, "Send this to Claude", delegate
                {
                    host.SendFollowUp(reply, "I've now allowed " + string.Join(", ", rules.ToArray()) + ". Please try again.");
                    retry.Visibility = Visibility.Collapsed;
                    LetGo();
                });
            retry.Margin = new Thickness(-RowReach, -4, 0, 8);
            retry.Visibility = Visibility.Collapsed;

            bool prefixes = rules.Exists(r => r.EndsWith(":*)"));
            string tip = "Let Claude use these from now on without asking:\n    " + string.Join("\n    ", rules.ToArray()) + "\n\n" +
                         (prefixes ? "A rule like Bash(python:*) allows any command that starts with that word.\n" : "") +
                         "They're kept in " + Permissions.FilePath + ".\n" +
                         "Delete a line there to take one back (tray menu: Allowed tools).";
            TextBlock word;
            GlassButton allow = Views.Button(Glyphs.Shield, "Allow " + names, false, tip, null, out word);
            allow.Margin = new Thickness(10, 0, 0, 0);
            allow.VerticalAlignment = VerticalAlignment.Center;
            allow.Click += delegate
            {
                host.AllowTools(rules);
                word.Text = "Allowed";
                allow.IsHitTestVisible = false;
                allow.Opacity = 0.6;
                retry.Visibility = Visibility.Visible;
            };
            Grid.SetColumn(allow, 2);
            row.Children.Add(allow);
            stack.Children.Add(retry);
        }

        // An option or next step to click, or, once it's been sent, a note of
        // when. A pinned panel is still there afterwards, so its row changes
        // from one to the other.
        private void AddSendRow(StackPanel list, string instruction)
        {
            DateTime sentAt;
            if (History.WasSent(reply, instruction, out sentAt))
            {
                list.Children.Add(Views.SentRow(instruction, sentAt, Views.AllLines));
                return;
            }
            Border row = null;
            row = Views.ActionRow(Glyphs.Forward, instruction, Views.AllLines, "Send this to Claude", delegate
            {
                host.SendFollowUp(reply, instruction);
                DateTime when;
                int at = list.Children.IndexOf(row);
                if (pinned && at >= 0 && History.WasSent(reply, instruction, out when))
                {
                    list.Children.RemoveAt(at);
                    list.Children.Insert(at, Views.SentRow(instruction, when, Views.AllLines));
                }
                LetGo();
            });
            list.Children.Add(row);
        }

        // Opens the box in this reply's folder, closing the panel unless it's
        // pinned.
        private void NewMessage()
        {
            LetGo();
            host.AnswerInBox(reply);
        }

        private bool CopyReply()
        {
            try
            {
                Clipboard.SetText(ReplyText.Render(reply));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            switch (e.Key)
            {
                case Key.Escape: LetGo(); break;
                case Key.Left: Step(-1); break;
                case Key.Right: Step(+1); break;
                case Key.C:
                    if (!ctrl) return;
                    CopyReply();
                    break;
                case Key.N:
                    if (!ctrl) return;
                    NewMessage();
                    break;
                case Key.P:
                    if (!ctrl) return;
                    SetPinned(!pinned);
                    break;
                case Key.Tab:
                    if (tabs == null) return;
                    bool back = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                    ShowTab((CurrentTab + (back ? tabNames.Count - 1 : 1)) % tabNames.Count);
                    break;
                case Key.Down: scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 48); break;
                case Key.Up: scroller.ScrollToVerticalOffset(scroller.VerticalOffset - 48); break;
                case Key.PageDown:
                case Key.Space: scroller.PageDown(); break;
                case Key.PageUp: scroller.PageUp(); break;
                case Key.Home: scroller.ScrollToTop(); break;
                case Key.End: scroller.ScrollToBottom(); break;
                default: return;
            }
            e.Handled = true;
        }

        // ---- the reply itself ----------------------------------------------

        // The first tab: the reply in its own format. Null if there's nothing
        // to show beyond the headline.
        private FrameworkElement BuildMain()
        {
            var stack = new StackPanel();
            string details = reply.Details.Length > 0 ? reply.Details
                           : reply.Format == ReplyFormat.Changes ? "" : reply.Text;
            if (details.Length > 0)
            {
                FrameworkElement text = Markdown.Render(details, 13.5);
                text.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(text);
            }
            switch (reply.Format)
            {
                case ReplyFormat.Changelog: AddChangelog(stack); break;
                case ReplyFormat.Findings: AddFindings(stack); break;
                case ReplyFormat.Question: AddQuestion(stack); break;
            }
            return stack.Children.Count > 0 ? stack : null;
        }

        private void AddChangelog(StackPanel stack)
        {
            bool first = stack.Children.Count == 0;
            foreach (ChangeGroup group in reply.Changelog)
            {
                FrameworkElement pill = Views.Pill(group.Name.ToUpperInvariant(), Palette.ForGroup(group.Name));
                pill.Margin = new Thickness(0, first ? 0 : 12, 0, 7);
                first = false;
                stack.Children.Add(pill);
                foreach (string item in group.Items)
                {
                    stack.Children.Add(Views.Bullet("\u2022", Views.TextWithAside(item, 13.5), 0));
                }
            }
            if (reply.Edits.Count > 0)
            {
                TextBlock caption = Views.Caption("FILES");
                caption.Margin = new Thickness(0, 16, 0, 6);
                stack.Children.Add(caption);
                stack.Children.Add(Views.DiffStat(reply.Edits));
            }
        }

        private void AddFindings(StackPanel stack)
        {
            if (reply.Findings.Count == 0) return;
            int errors = 0, warnings = 0, notes = 0;
            foreach (Finding f in reply.Findings)
            {
                if (f.Level == "error") errors++;
                else if (f.Level == "warning") warnings++;
                else notes++;
            }
            var counts = new TextBlock();
            counts.FontSize = 12;
            counts.Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 6, 0, 10);
            AddCount(counts, errors, "error", Palette.Red);
            AddCount(counts, warnings, "warning", Palette.Amber);
            AddCount(counts, notes, "note", Palette.Blue);
            stack.Children.Add(counts);

            foreach (Finding f in reply.Findings)
            {
                var row = new Grid();
                row.Margin = new Thickness(0, 0, 0, 12);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                FrameworkElement pill = Views.Pill(f.Level.ToUpperInvariant(), Palette.ForLevel(f.Level));
                pill.VerticalAlignment = VerticalAlignment.Top;
                pill.Margin = new Thickness(0, 2, 0, 0);
                row.Children.Add(pill);
                var text = new StackPanel();
                if (f.Where.Length > 0)
                {
                    TextBlock where = Views.Text(f.Where, 12, FontWeights.SemiBold, Theme.Fg3);
                    where.Margin = new Thickness(0, 1, 0, 2);
                    text.Children.Add(where);
                }
                text.Children.Add(Markdown.Inline(f.Text, 13.5, Theme.Fg));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                stack.Children.Add(row);
            }
        }

        private static void AddCount(TextBlock into, int n, string word, Color color)
        {
            if (n == 0) return;
            if (into.Inlines.Count > 0)
            {
                var dot = new Run("  \u00B7  ");
                dot.Foreground = Theme.Fg3;
                into.Inlines.Add(dot);
            }
            var r = new Run(n + " " + word + (n == 1 ? "" : "s"));
            r.Foreground = Palette.Of(color, 255);
            into.Inlines.Add(r);
        }

        private void AddQuestion(StackPanel stack)
        {
            var list = new StackPanel();
            list.Margin = new Thickness(-RowReach, 8, 0, 0);
            FillQuestion(list);
            stack.Children.Add(list);
        }

        private void FillQuestion(StackPanel list)
        {
            list.Children.Clear();
            Action ticksChanged = null;
            bool anyLeft = false;
            foreach (string option in reply.Options)
            {
                DateTime when;
                if (!reply.PickMany || History.WasSent(reply, option, out when))
                {
                    AddSendRow(list, option);
                    continue;
                }
                anyLeft = true;
                list.Children.Add(Views.TickRow(reply, option, Views.AllLines, delegate { ticksChanged(); }));
            }
            list.Children.Add(Views.ActionRow(Glyphs.Reply, "Something else\u2026", 1, "Write your own answer in the box", delegate
            {
                LetGo();
                host.AnswerInBox(reply);
            }));
            if (!anyLeft) return;
            GlassButton send = Views.SendTicked(reply, delegate
            {
                host.SendFollowUp(reply, Picks.Join(Picks.Ready(reply)));
                // A pinned panel stays, with what was sent greyed out.
                if (pinned) FillQuestion(list);
                LetGo();
            }, out ticksChanged);
            send.HorizontalAlignment = HorizontalAlignment.Right;
            send.Margin = new Thickness(0, 6, 0, 8);
            list.Children.Add(send);
        }

        // ---- before and after -------------------------------------------------

        private FrameworkElement BuildEdits(bool tracked)
        {
            var stack = new StackPanel();

            var summary = new TextBlock();
            summary.FontSize = 12;
            summary.Foreground = Theme.Fg3;
            summary.Margin = new Thickness(0, 0, 0, 10);
            summary.Inlines.Add(new Run(reply.EditSummary() + "  \u00B7  "));
            int added = 0, removed = 0;
            foreach (FileEdit e in reply.Edits)
            {
                added += e.WordsAdded;
                removed += e.WordsRemoved;
            }
            Views.AddWordStat(summary, added, removed, " words");
            stack.Children.Add(summary);

            for (int i = 0; i < reply.Edits.Count && i < MaxCards; i++)
            {
                stack.Children.Add(EditCard(reply.Edits[i], tracked));
            }
            if (reply.Edits.Count > MaxCards)
            {
                TextBlock more = Views.Text((reply.Edits.Count - MaxCards) + " more edits are in the log.", 12.5, FontWeights.Normal, Theme.Fg3);
                more.Margin = new Thickness(2, 0, 0, 4);
                stack.Children.Add(more);
            }
            return stack;
        }

        private static FrameworkElement EditCard(FileEdit e, bool tracked)
        {
            var card = new Border();
            card.CornerRadius = new CornerRadius(12);
            card.Background = Palette.Card;
            card.BorderBrush = Palette.CardEdge;
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(14, 10, 14, 12);
            card.Margin = new Thickness(0, 0, 0, 10);
            var stack = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var where = new TextBlock();
            where.TextWrapping = TextWrapping.Wrap;
            where.FontSize = 12.5;
            var file = new Run(e.ShortPath);
            file.FontWeight = FontWeights.SemiBold;
            file.Foreground = Theme.Fg;
            where.Inlines.Add(file);
            string location = e.Kind == EditKind.NewFile ? "new file"
                            : e.Kind == EditKind.WholeFile ? "whole file rewritten"
                            : e.Location;
            if (location.Length > 0)
            {
                var loc = new Run("   " + location);
                loc.Foreground = Theme.Fg3;
                where.Inlines.Add(loc);
            }
            head.Children.Add(where);
            var stat = new TextBlock();
            stat.FontSize = 12;
            stat.Margin = new Thickness(10, 0, 0, 0);
            stat.VerticalAlignment = VerticalAlignment.Top;
            Views.AddWordStat(stat, e.WordsAdded, e.WordsRemoved, "");
            Grid.SetColumn(stat, 1);
            head.Children.Add(stat);
            stack.Children.Add(head);

            bool prose = Prose.IsProse(e.FullPath);
            if (e.Kind != EditKind.Edit)
            {
                stack.Children.Add(Views.Strip(Palette.Green, Views.Preview(e.After, 16)));
            }
            else if (tracked)
            {
                FrameworkElement text = Views.DiffText(e.Diff, true, true, true, prose);
                text.Margin = new Thickness(0, 8, 0, 0);
                stack.Children.Add(text);
            }
            else
            {
                stack.Children.Add(Views.Strip(Palette.Red, Views.DiffText(e.Diff, true, false, false, prose)));
                stack.Children.Add(Views.Strip(Palette.Green, Views.DiffText(e.Diff, false, true, false, prose)));
            }
            card.Child = stack;
            return card;
        }
    }

    // -----------------------------------------------------------------------
    // Small pieces both windows use
    // -----------------------------------------------------------------------
    internal static class Views
    {
        public static TextBlock Text(string text, double size, FontWeight weight, Brush brush)
        {
            var t = new TextBlock();
            t.Text = text ?? "";
            t.FontFamily = Theme.TextFont;
            t.FontSize = size;
            t.FontWeight = weight;
            t.Foreground = brush;
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }

        // For MaxLines: the same line spacing, but never cut short.
        public const int AllLines = int.MaxValue;

        public static void MaxLines(TextBlock t, int lines)
        {
            t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            t.LineHeight = Math.Round(t.FontSize * 1.36);
            t.MaxHeight = t.LineHeight * lines + 1;
            t.TextTrimming = TextTrimming.WordEllipsis;
        }

        // Whether MaxLines cut any text in root short. Call it once root has
        // been measured and arranged, so each text knows its width.
        public static bool CutShort(UIElement root)
        {
            var t = root as TextBlock;
            if (t != null)
            {
                if (double.IsPositiveInfinity(t.MaxHeight) || t.ActualWidth <= 0) return false;
                var whole = new TextBlock();
                whole.Text = t.Text;
                whole.FontFamily = t.FontFamily;
                whole.FontSize = t.FontSize;
                whole.FontWeight = t.FontWeight;
                whole.LineStackingStrategy = t.LineStackingStrategy;
                whole.LineHeight = t.LineHeight;
                whole.TextWrapping = t.TextWrapping;
                whole.Measure(new Size(t.ActualWidth, double.PositiveInfinity));
                return whole.DesiredSize.Height > t.MaxHeight;
            }
            var panel = root as Panel;
            if (panel != null)
            {
                foreach (UIElement child in panel.Children)
                {
                    if (CutShort(child)) return true;
                }
                return false;
            }
            var decorator = root as Decorator;
            return decorator != null && decorator.Child != null && CutShort(decorator.Child);
        }

        public static TextBlock Caption(string text)
        {
            TextBlock t = Text(text, 10.5, FontWeights.SemiBold, Theme.Fg3);
            return t;
        }

        // "Thesis - 3 edits - 14:32", with more detail for the panel.
        public static string MetaLine(Reply r, bool full)
        {
            var parts = new List<string>();
            parts.Add(Paths.FolderName(r.Folder));
            if (r.Status == ReplyStatus.Failed) parts.Add("didn't finish");
            else if (r.Format == ReplyFormat.Question) parts.Add(History.QuestionState(r));
            else if (r.Status == ReplyStatus.Blocked) parts.Add("blocked");
            else if (r.Status == ReplyStatus.Partial) parts.Add("partly done");
            string edits = r.EditSummary();
            if (edits.Length > 0) parts.Add(edits);
            else if (full && !r.Failed) parts.Add("no edits");
            if (full && r.DurationMs > 0) parts.Add("took " + Duration(r.DurationMs));
            parts.Add(History.TimeLabel(r.Finished));
            return string.Join("  \u00B7  ", parts.ToArray());
        }

        private static string Duration(double ms)
        {
            int seconds = (int)Math.Round(ms / 1000);
            if (seconds < 60) return seconds + " s";
            return (seconds / 60) + " min " + (seconds % 60) + " s";
        }

        // A coloured disc: a tick when done, ! when partly done, ? for a
        // question, a cross when blocked or failed.
        public static FrameworkElement StatusBadge(Reply r, double size)
        {
            Color c = Palette.ForStatus(r);
            var badge = new Border();
            badge.Width = size;
            badge.Height = size;
            badge.CornerRadius = new CornerRadius(size / 2);
            badge.Background = Palette.Of(c, 46);
            badge.BorderBrush = Palette.Of(c, 150);
            badge.BorderThickness = new Thickness(1);
            badge.VerticalAlignment = VerticalAlignment.Top;
            string mark = r.Failed ? null
                        : r.Format == ReplyFormat.Question ? "?"
                        : r.Status == ReplyStatus.Partial ? "!"
                        : null;
            if (mark != null)
            {
                TextBlock t = Theme.Label(mark, Math.Round(size * 0.6), FontWeights.Bold, Palette.Of(c, 255));
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 0, 0, 1);
                badge.Child = t;
            }
            else
            {
                badge.Child = Theme.Glyph(r.Failed ? Glyphs.Close : Glyphs.Check, Math.Round(size * 0.45), Palette.Of(c, 255));
            }
            return badge;
        }

        public static GlassButton Button(string glyph, string text, bool accent, string tip, Action click)
        {
            TextBlock word;
            return Button(glyph, text, accent, tip, click, out word);
        }

        public static GlassButton Button(string glyph, string text, bool accent, string tip, Action click, out TextBlock word)
        {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.VerticalAlignment = VerticalAlignment.Center;
            row.Margin = new Thickness(14, 0, 15, 0);
            TextBlock icon = Theme.Glyph(glyph, 12.5, accent ? Theme.Fg : Theme.Fg2);
            icon.Margin = new Thickness(0, 1, 8, 0);
            row.Children.Add(icon);
            word = Theme.Label(text, 13, accent ? FontWeights.SemiBold : FontWeights.Normal, Theme.Fg);
            word.Margin = new Thickness(0, 0, 0, 1);
            row.Children.Add(word);
            var b = new GlassButton(row, double.NaN, 32, accent ? ButtonLook.Accent : ButtonLook.Bead);
            b.Margin = new Thickness(8, 0, 0, 0);
            if (tip != null) b.ToolTip = tip;
            if (click != null) b.Click += click;
            return b;
        }

        // A clickable row: an instruction to send, or "Something else...".
        public static Border ActionRow(string glyph, string text, int maxLines, string tip, Action click)
        {
            var fill = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = fill;
            row.Padding = new Thickness(10, 7, 12, 8);
            row.Margin = new Thickness(0, 0, 0, 4);
            row.Cursor = Cursors.Hand;
            row.ToolTip = tip;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock icon = Theme.Glyph(glyph, 11.5, Theme.Accent);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(2, 3, 0, 0);
            g.Children.Add(icon);
            TextBlock t = Text(text, 13, FontWeights.Normal, Theme.Fg);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            row.Child = g;

            row.MouseEnter += delegate { Anim.Tint(fill, Color.FromArgb(44, 255, 255, 255), 120); };
            row.MouseLeave += delegate { Anim.Tint(fill, Color.FromArgb(18, 255, 255, 255), 180); };
            row.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (click != null) click();
            };
            return row;
        }

        // An option to tick, where several can be sent together. What's ticked
        // is kept in the reply, so the bubble and the panel agree.
        public static Border TickRow(Reply reply, string option, int maxLines, Action changed)
        {
            var fill = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = fill;
            row.Padding = new Thickness(10, 7, 12, 8);
            row.Margin = new Thickness(0, 0, 0, 4);
            row.Cursor = Cursors.Hand;
            row.ToolTip = "Tick to send this with any others you tick";

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var square = new Border();
            square.Width = 16;
            square.Height = 16;
            square.CornerRadius = new CornerRadius(5);
            square.BorderThickness = new Thickness(1);
            square.HorizontalAlignment = HorizontalAlignment.Left;
            square.VerticalAlignment = VerticalAlignment.Top;
            square.Margin = new Thickness(0, 1, 0, 0);
            TextBlock check = Theme.Glyph(Glyphs.Check, 10, Theme.Fg);
            check.HorizontalAlignment = HorizontalAlignment.Center;
            check.VerticalAlignment = VerticalAlignment.Center;
            square.Child = check;
            g.Children.Add(square);
            TextBlock t = Text(option, 13, FontWeights.Normal, Theme.Fg);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            row.Child = g;

            Action show = delegate
            {
                bool on = reply.Picked.Contains(option);
                square.Background = on ? Theme.Accent : Theme.Bead;
                square.BorderBrush = on ? Theme.Accent : Theme.Fg3;
                check.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            };
            show();

            row.MouseEnter += delegate { Anim.Tint(fill, Color.FromArgb(44, 255, 255, 255), 120); };
            row.MouseLeave += delegate { Anim.Tint(fill, Color.FromArgb(18, 255, 255, 255), 180); };
            row.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!reply.Picked.Remove(option)) reply.Picked.Add(option);
                show();
                changed();
            };
            return row;
        }

        // Sends the ticked options: "Send 2", or a faint "Send" while nothing
        // is ticked. Call changed after each tick.
        public static GlassButton SendTicked(Reply reply, Action click, out Action changed)
        {
            TextBlock word;
            GlassButton b = Button(Glyphs.Send, "Send", true, "Send the ticked options to Claude together", click, out word);
            changed = delegate
            {
                int n = Picks.Ready(reply).Count;
                word.Text = n > 0 ? "Send " + n : "Send";
                b.Opacity = n > 0 ? 1 : 0.45;
                b.IsHitTestVisible = n > 0;
            };
            changed();
            return b;
        }

        // An option or next step that has been sent already: greyed, with when.
        public static Border SentRow(string text, DateTime when, int maxLines)
        {
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = Theme.Solid(8, 255, 255, 255);
            row.Padding = new Thickness(10, 7, 12, 8);
            row.Margin = new Thickness(0, 0, 0, 4);
            row.ToolTip = "Sent to Claude " + (when.Date == DateTime.Today ? "at " : "") + History.TimeLabel(when);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock icon = Theme.Glyph(Glyphs.Check, 11.5, Theme.Fg3);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(2, 3, 0, 0);
            g.Children.Add(icon);
            TextBlock t = Text(text, 13, FontWeights.Normal, Theme.Fg3);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            TextBlock sent = Text("Sent " + History.TimeLabel(when), 11.5, FontWeights.Normal, Theme.Fg3);
            sent.TextWrapping = TextWrapping.NoWrap;
            sent.VerticalAlignment = VerticalAlignment.Top;
            sent.Margin = new Thickness(10, 1, 0, 0);
            Grid.SetColumn(sent, 2);
            g.Children.Add(sent);
            row.Child = g;
            return row;
        }

        public static FrameworkElement Pill(string text, Color color)
        {
            var pill = new Border();
            pill.CornerRadius = new CornerRadius(6);
            pill.Background = Palette.Of(color, 40);
            pill.BorderBrush = Palette.Of(color, 110);
            pill.BorderThickness = new Thickness(1);
            pill.Padding = new Thickness(7, 1, 7, 2);
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            TextBlock t = Theme.Label(text, 10.5, FontWeights.SemiBold, Palette.Of(color, 255));
            pill.Child = t;
            return pill;
        }

        public static FrameworkElement Bullet(string mark, TextBlock text, double indent)
        {
            var g = new Grid();
            g.Margin = new Thickness(indent, 0, 0, 5);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(mark.Length > 1 ? 24 : 16) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock m = Text(mark, text.FontSize, FontWeights.Normal, Theme.Fg3);
            m.LineHeight = text.LineHeight;
            g.Children.Add(m);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            return g;
        }

        // A changelog line, with a trailing "(intro.tex)" dimmed.
        public static TextBlock TextWithAside(string text, double size)
        {
            Match aside = Regex.Match(text, @"\s*\(([^()]*)\)\s*$");
            TextBlock t = Markdown.Inline(aside.Success ? text.Substring(0, aside.Index) : text, size, Theme.Fg);
            if (aside.Success)
            {
                var r = new Run("  " + aside.Groups[1].Value);
                r.Foreground = Theme.Fg3;
                r.FontSize = size - 1;
                t.Inlines.Add(r);
            }
            return t;
        }

        // "+12 -8", green and red, like a diffstat. A zero is left out unless
        // a unit is given ("+12 -0 words").
        public static void AddWordStat(TextBlock into, int added, int removed, string unit)
        {
            if (added == 0 && removed == 0)
            {
                var none = new Run(unit.Length > 0 ? "no words changed" : "");
                none.Foreground = Theme.Fg3;
                into.Inlines.Add(none);
                return;
            }
            bool both = unit.Length > 0;
            if (added > 0 || both)
            {
                var plus = new Run("+" + added);
                plus.Foreground = Palette.Of(Palette.Green, 255);
                into.Inlines.Add(plus);
            }
            if ((added > 0 || both) && (removed > 0 || both)) into.Inlines.Add(new Run(" "));
            if (removed > 0 || both)
            {
                var minus = new Run("\u2212" + removed);
                minus.Foreground = Palette.Of(Palette.Red, 255);
                into.Inlines.Add(minus);
            }
            if (unit.Length > 0)
            {
                var u = new Run(unit);
                u.Foreground = Theme.Fg3;
                into.Inlines.Add(u);
            }
        }

        // Each file's edits and words added and cut, with a git-style bar.
        public static FrameworkElement DiffStat(List<FileEdit> edits)
        {
            var files = new List<string>();
            var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var added = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var removed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (FileEdit e in edits)
            {
                if (!count.ContainsKey(e.ShortPath))
                {
                    files.Add(e.ShortPath);
                    count[e.ShortPath] = 0;
                    added[e.ShortPath] = 0;
                    removed[e.ShortPath] = 0;
                }
                count[e.ShortPath]++;
                added[e.ShortPath] += e.WordsAdded;
                removed[e.ShortPath] += e.WordsRemoved;
            }
            var stack = new StackPanel();
            foreach (string f in files)
            {
                var row = new Grid();
                row.Margin = new Thickness(0, 0, 0, 5);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                TextBlock name = Theme.Label(f, 13, FontWeights.Normal, Theme.Fg);
                row.Children.Add(name);
                TextBlock n = Theme.Label(count[f] + (count[f] == 1 ? " edit" : " edits"), 12, FontWeights.Normal, Theme.Fg3);
                n.Margin = new Thickness(10, 0, 12, 0);
                Grid.SetColumn(n, 1);
                row.Children.Add(n);
                var stat = new TextBlock();
                stat.FontSize = 12;
                stat.TextAlignment = TextAlignment.Right;
                stat.VerticalAlignment = VerticalAlignment.Center;
                AddWordStat(stat, added[f], removed[f], "");
                Grid.SetColumn(stat, 2);
                row.Children.Add(stat);
                FrameworkElement bar = Blocks(added[f], removed[f]);
                bar.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(bar, 3);
                row.Children.Add(bar);
                stack.Children.Add(row);
            }
            return stack;
        }

        private static FrameworkElement Blocks(int added, int removed)
        {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.VerticalAlignment = VerticalAlignment.Center;
            int total = added + removed;
            int green = total == 0 ? 0 : (int)Math.Round(5.0 * added / total);
            if (total > 0 && added > 0 && green == 0) green = 1;
            if (total > 0 && removed > 0 && green == 5) green = 4;
            int red = total == 0 ? 0 : 5 - green;
            for (int i = 0; i < 5; i++)
            {
                var b = new Border();
                b.Width = 8;
                b.Height = 8;
                b.CornerRadius = new CornerRadius(2);
                b.Margin = new Thickness(0, 0, 2, 0);
                b.Background = i < green ? Palette.Of(Palette.Green, 220)
                             : i < green + red ? Palette.Of(Palette.Red, 220)
                             : Theme.Solid(40, 255, 255, 255);
                row.Children.Add(b);
            }
            return row;
        }

        // A block of text with a coloured bar down its left side.
        public static FrameworkElement Strip(Color color, FrameworkElement content)
        {
            var g = new Grid();
            g.Margin = new Thickness(0, 9, 0, 0);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Border();
            bar.CornerRadius = new CornerRadius(1.5);
            bar.Background = Palette.Of(color, 150);
            g.Children.Add(bar);
            content.Margin = new Thickness(11, 0, 0, 0);
            Grid.SetColumn(content, 1);
            g.Children.Add(content);
            return g;
        }

        // The text of an edit, with what changed picked out: removed words in
        // red, added words in green. Long unchanged stretches are cut short.
        // In LaTeX and Markdown files the maths is typeset.
        public static TextBlock DiffText(List<DiffPiece> pieces, bool showRemoved, bool showAdded, bool strike, bool maths)
        {
            var t = new TextBlock();
            t.TextWrapping = TextWrapping.Wrap;
            t.FontFamily = Theme.TextFont;
            t.FontSize = 13.5;
            t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            t.LineHeight = 20;
            t.Foreground = Theme.Fg2;
            bool any = false, tall = false;
            foreach (DiffPiece p in WordDiff.Shorten(pieces, 110))
            {
                if (p.Kind == DiffKind.Same)
                {
                    tall |= AddDiffText(t, p.Text, Theme.Fg2, null, false, maths);
                    if (p.Text.Trim().Length > 0) any = true;
                }
                else if (p.Kind == DiffKind.Removed && showRemoved)
                {
                    tall |= AddDiffText(t, p.Text, Palette.RemovedText, Palette.RemovedBack, strike, maths);
                    any = true;
                }
                else if (p.Kind == DiffKind.Added && showAdded)
                {
                    tall |= AddDiffText(t, p.Text, Palette.AddedText, Palette.AddedBack, false, maths);
                    any = true;
                }
            }
            if (!any)
            {
                t.Inlines.Clear();
                var none = new Run(showAdded ? "(cut)" : "(nothing here before)");
                none.FontStyle = FontStyles.Italic;
                none.Foreground = Theme.Fg3;
                t.Inlines.Add(none);
            }
            // A line holding a tall formula (a fraction, say) grows to fit it.
            if (tall) t.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            return t;
        }

        // Adds one piece of a diff, with its formulas typeset if 'maths' is
        // set. True if a formula is too tall for an ordinary line.
        private static bool AddDiffText(TextBlock t, string text, Brush fg, Brush bg, bool strike, bool maths)
        {
            bool tall = false;
            int at = 0;
            if (maths && (text.IndexOf('$') >= 0 || text.IndexOf('\\') >= 0))
            {
                double size = t.FontSize;
                double above = t.FontFamily.Baseline * size;
                double below = (t.FontFamily.LineSpacing - t.FontFamily.Baseline) * size;
                foreach (Match m in TexSpans.Rx.Matches(text))
                {
                    if (!TexSpans.IsMaths(m)) continue;
                    MathView formula = TexSpans.Typeset(m, size, fg);
                    if (formula == null) continue; // shown as written
                    AddLines(t, Unescape(text.Substring(at, m.Index - at)), fg, bg, strike);
                    if (bg != null || strike) formula.Mark(bg, strike ? fg : null, above, below, size);
                    FrameworkElement shown = formula;
                    if (m.Groups["display"].Success)
                    {
                        // Display maths on a line of its own, scaled down if
                        // it's wider than the card.
                        shown = Fit(formula, 470);
                        shown.Margin = new Thickness(6, 4, 0, 4);
                    }
                    var holder = new InlineUIContainer(shown);
                    holder.BaselineAlignment = BaselineAlignment.Baseline;
                    t.Inlines.Add(holder);
                    if (formula.Ascent > 0.9 * above + 1 || formula.Descent > below + 1 || m.Groups["display"].Success) tall = true;
                    at = m.Index + m.Length;
                }
            }
            AddLines(t, maths ? Unescape(text.Substring(at)) : text.Substring(at), fg, bg, strike);
            return tall;
        }

        // \&, \%, \$, \_ and \# as the characters they stand for.
        private static string Unescape(string text)
        {
            return text.IndexOf('\\') < 0 ? text : Regex.Replace(text, @"(?<!\\)\\([&%$_#])", "$1");
        }

        private static FrameworkElement Fit(MathView formula, double width)
        {
            formula.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = formula.DesiredSize.Width;
            if (w <= width) return formula;
            double scale = width / w;
            formula.LayoutTransform = new ScaleTransform(scale, scale);
            TextBlock.SetBaselineOffset(formula, formula.Ascent * scale);
            return formula;
        }

        private static void AddLines(TextBlock t, string text, Brush fg, Brush bg, bool strike)
        {
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) t.Inlines.Add(new LineBreak());
                if (lines[i].Length == 0) continue;
                var r = new Run(lines[i]);
                if (fg != null) r.Foreground = fg;
                if (bg != null) r.Background = bg;
                if (strike) r.TextDecorations = TextDecorations.Strikethrough;
                t.Inlines.Add(r);
            }
        }

        // The start of a new or rewritten file.
        public static TextBlock Preview(string text, int maxLines)
        {
            string[] lines = (text ?? "").TrimEnd('\n').Split('\n');
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Length && i < maxLines; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i]);
            }
            TextBlock t = Text(sb.ToString(), 12.5, FontWeights.Normal, Palette.AddedText);
            t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            if (lines.Length > maxLines)
            {
                var more = new Run("\n\u2026 " + (lines.Length - maxLines) + " more lines");
                more.Foreground = Theme.Fg3;
                more.FontFamily = Theme.TextFont;
                t.Inlines.Add(more);
            }
            return t;
        }

        // Markdown reduced to plain text, for the bubble.
        public static string PlainText(string markdown)
        {
            var sb = new StringBuilder();
            foreach (string raw in MarkdownTable.Flatten(markdown).Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("```")) continue;
                line = Regex.Replace(line, @"^(#+|[-*\u2022]|\d+[.)])\s+", "");
                line = line.Replace("**", "").Replace("__", "").Replace("`", "");
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(line);
            }
            return sb.ToString();
        }
    }

    // A row of pill-shaped choices, one of them picked: the panel's tabs and
    // its Stacked / Track changes switch.
    internal sealed class Segmented : Border
    {
        public event Action<int> Changed;

        private readonly List<Border> items = new List<Border>();
        private readonly List<TextBlock> words = new List<TextBlock>();
        private int selected = -1;

        public Segmented(string[] labels, int initial)
        {
            CornerRadius = new CornerRadius(15);
            Background = Theme.Well;
            BorderBrush = Theme.Divider;
            BorderThickness = new Thickness(1);
            Padding = new Thickness(3);
            VerticalAlignment = VerticalAlignment.Center;

            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var item = new Border();
                item.CornerRadius = new CornerRadius(12);
                item.Padding = new Thickness(12, 4, 12, 5);
                item.Cursor = Cursors.Hand;
                item.Background = Brushes.Transparent;
                item.BorderThickness = new Thickness(1);
                item.BorderBrush = Brushes.Transparent;
                TextBlock word = Theme.Label(labels[i], 12.5, FontWeights.SemiBold, Theme.Fg2);
                item.Child = word;
                item.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                item.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (index == selected) return;
                    Select(index);
                    Action<int> handler = Changed;
                    if (handler != null) handler(index);
                };
                items.Add(item);
                words.Add(word);
                row.Children.Add(item);
            }
            Child = row;
            Select(initial);
        }

        public int Selected
        {
            get { return selected; }
        }

        public void Select(int index)
        {
            if (index == selected || index < 0 || index >= items.Count) return;
            selected = index;
            for (int i = 0; i < items.Count; i++)
            {
                bool on = i == index;
                items[i].Background = on ? Theme.Solid(40, 255, 255, 255) : Brushes.Transparent;
                items[i].BorderBrush = on ? Theme.BeadRim() : Brushes.Transparent;
                words[i].Foreground = on ? Theme.Fg : Theme.Fg2;
            }
        }
    }

    // -----------------------------------------------------------------------
    // Enough Markdown for Claude's replies: paragraphs, headings, lists,
    // quotes, tables, code blocks, **bold**, *italic*, `code` and [links](...).
    // -----------------------------------------------------------------------
    internal static class Markdown
    {
        private static readonly Regex HeadingRx = new Regex(@"^(#{1,6})\s+(.*)$");
        private static readonly Regex BulletRx = new Regex(@"^(\s*)[-*\u2022]\s+(.*)$");
        private static readonly Regex NumberedRx = new Regex(@"^(\s*)(\d+)[.)]\s+(.*)$");
        // Code first, so maths and emphasis inside `code` are left alone. A
        // single $ opens maths only before a non-space and closes only after
        // one, not before a digit, so "costs $5 and $10" stays text.
        private static readonly Regex InlineRx = new Regex(
            @"`(?<code>[^`]+)`" +
            @"|\$\$(?<display>.+?)\$\$|\\\[(?<display>.+?)\\\]" +
            @"|\\\((?<maths>.+?)\\\)" +
            @"|(?<![\\$])\$(?=[^\s$])(?<maths>(?:\\.|[^$\\])+?)(?<=[^\s\\])\$(?!\d)" +
            @"|\\(?<dollar>\$)" +
            // \ce{...}, \SI{..}{..} and friends written straight into the text
            @"|(?<bare>\\(?:ce|pu)\{(?:[^{}]|\{[^{}]*\})*\}" +
            @"|\\(?:SI|qty)(?:\[[^\]]*\])?\{[^{}]*\}\{(?:[^{}]|\{[^{}]*\})*\}" +
            @"|\\(?:si|unit|num|ang)(?:\[[^\]]*\])?\{(?:[^{}]|\{[^{}]*\})*\})" +
            @"|\*\*(?<bold>.+?)\*\*|__(?<bold>.+?)__" +
            @"|\[(?<link>[^\]]+)\]\((?<url>[^)\s]+)\)" +
            @"|(?<![\w*\\])\*(?![\s*])(?<italic>.+?)(?<![\s\\])\*(?![\w*])" +
            @"|(?<![\w_\\])_(?![\s_])(?<italic>.+?)(?<!\s)_(?![\w_])");
        // Display maths on lines of its own: $$...$$, \[...\] or an environment.
        private static readonly Regex DisplayEnvRx = new Regex(
            @"^\\begin\{(equation|align|gather|multline|eqnarray|displaymath|flalign|alignat)\*?\}");
        private static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");

        public static FrameworkElement Render(string text, double size)
        {
            var stack = new StackPanel();
            string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            var para = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                Match m;
                MarkdownTable table;
                string tex;
                int end;
                if (ReadDisplayMaths(lines, i, out tex, out end))
                {
                    Flush(stack, para, size);
                    stack.Children.Add(DisplayBlock(tex, size));
                    i = end;
                }
                else if (trimmed.StartsWith("```"))
                {
                    Flush(stack, para, size);
                    var code = new StringBuilder();
                    for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```"); i++)
                    {
                        if (code.Length > 0) code.Append('\n');
                        code.Append(lines[i]);
                    }
                    stack.Children.Add(CodeBlock(code.ToString()));
                }
                else if (trimmed.Length == 0)
                {
                    Flush(stack, para, size);
                }
                else if ((m = HeadingRx.Match(trimmed)).Success)
                {
                    Flush(stack, para, size);
                    TextBlock h = Inline(m.Groups[2].Value, size + 1, Theme.Fg);
                    h.FontWeight = FontWeights.SemiBold;
                    h.Margin = new Thickness(0, stack.Children.Count > 0 ? 6 : 0, 0, 6);
                    stack.Children.Add(h);
                }
                else if ((m = BulletRx.Match(line)).Success)
                {
                    Flush(stack, para, size);
                    stack.Children.Add(Views.Bullet("\u2022", Inline(m.Groups[2].Value, size, Theme.Fg), Indent(m.Groups[1].Value)));
                }
                else if ((m = NumberedRx.Match(line)).Success)
                {
                    Flush(stack, para, size);
                    stack.Children.Add(Views.Bullet(m.Groups[2].Value + ".", Inline(m.Groups[3].Value, size, Theme.Fg), Indent(m.Groups[1].Value)));
                }
                else if (trimmed.StartsWith(">"))
                {
                    Flush(stack, para, size);
                    TextBlock q = Inline(trimmed.TrimStart('>').Trim(), size, Theme.Fg2);
                    q.FontStyle = FontStyles.Italic;
                    FrameworkElement strip = Views.Strip(Theme.AccentLight, q);
                    strip.Margin = new Thickness(0, 0, 0, 8);
                    stack.Children.Add(strip);
                }
                else if ((table = MarkdownTable.Read(lines, i, out end)) != null)
                {
                    Flush(stack, para, size);
                    stack.Children.Add(TableBlock(table, size));
                    i = end;
                }
                else
                {
                    if (para.Length > 0) para.Append(' ');
                    para.Append(trimmed);
                }
            }
            Flush(stack, para, size);
            if (stack.Children.Count > 0)
            {
                var last = (FrameworkElement)stack.Children[stack.Children.Count - 1];
                Thickness t = last.Margin;
                last.Margin = new Thickness(t.Left, t.Top, t.Right, 0);
            }
            return stack;
        }

        // A formula on lines of its own, starting at line `from`: the maths
        // and the line it ends on. False if the line doesn't start one, or it
        // never closes.
        private static bool ReadDisplayMaths(string[] lines, int from, out string tex, out int end)
        {
            tex = null;
            end = from;
            string first = lines[from].Trim();
            string open, close;
            bool keepDelimiters = false;
            Match env = DisplayEnvRx.Match(first);
            if (first.StartsWith("$$"))
            {
                open = "$$";
                close = "$$";
            }
            else if (first.StartsWith("\\["))
            {
                open = "\\[";
                close = "\\]";
            }
            else if (env.Success)
            {
                open = "";
                close = "\\end{" + env.Groups[1].Value;
                keepDelimiters = true;
            }
            else
            {
                return false;
            }
            var sb = new StringBuilder();
            string rest = first.Substring(open.Length);
            for (int k = from; k < lines.Length; k++)
            {
                string text = k == from ? rest : lines[k];
                int at = text.IndexOf(close, StringComparison.Ordinal);
                if (keepDelimiters && k == from) at = text.IndexOf(close, 1, StringComparison.Ordinal);
                if (at >= 0)
                {
                    int after = at + close.Length;
                    if (keepDelimiters)
                    {
                        int closeEnd = text.IndexOf('}', at);
                        at = closeEnd >= 0 ? closeEnd + 1 : text.Length;
                        after = at;
                    }
                    // Text after the closing $$ on the same line: leave it to the
                    // paragraph, which shows the formula inline.
                    if (text.Substring(Math.Min(after, text.Length)).Trim().Length > 0) return false;
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(text.Substring(0, at));
                    tex = sb.ToString().Trim();
                    end = k;
                    return tex.Length > 0;
                }
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(text);
            }
            return false;
        }

        private static FrameworkElement DisplayBlock(string tex, double size)
        {
            FrameworkElement maths = TexMath.Display(tex, size, Theme.Fg);
            if (maths == null) return CodeBlock(tex);
            // Centred, and scaled down if it's wider than the panel.
            var fit = new Viewbox();
            fit.StretchDirection = StretchDirection.DownOnly;
            fit.Stretch = Stretch.Uniform;
            fit.HorizontalAlignment = HorizontalAlignment.Center;
            fit.Margin = new Thickness(0, 3, 0, 12);
            fit.Child = maths;
            return fit;
        }

        private static FrameworkElement TableBlock(MarkdownTable table, double size)
        {
            var box = new Border();
            box.CornerRadius = new CornerRadius(10);
            box.Background = Palette.Card;
            box.BorderBrush = Palette.CardEdge;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(2, 1, 2, 1);
            box.HorizontalAlignment = HorizontalAlignment.Left;
            box.Margin = new Thickness(0, 0, 0, 9);
            box.Child = new TableView(table, size - 0.5);
            return box;
        }

        private static double Indent(string spaces)
        {
            return Math.Min(3, spaces.Replace("\t", "  ").Length / 2) * 16;
        }

        private static void Flush(StackPanel stack, StringBuilder para, double size)
        {
            if (para.Length == 0) return;
            TextBlock t = Inline(para.ToString(), size, Theme.Fg);
            t.Margin = new Thickness(0, 0, 0, 9);
            stack.Children.Add(t);
            para.Clear();
        }

        // A block of code, with a button in its top right corner that shows
        // while the mouse is over the block and copies just this block.
        private static FrameworkElement CodeBlock(string code)
        {
            var box = new Border();
            box.CornerRadius = new CornerRadius(10);
            box.Background = Palette.Card;
            box.BorderBrush = Palette.CardEdge;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(12, 8, 12, 9);
            TextBlock t = Views.Text(code, 12.5, FontWeights.Normal, Theme.Fg);
            t.FontFamily = Mono;
            box.Child = t;

            TextBlock icon = Theme.Glyph(Glyphs.Copy, 12, Theme.Fg2);
            var copy = new GlassButton(icon, 28, 28, ButtonLook.Bead);
            copy.ToolTip = "Copy this block";
            // Nearly opaque behind the glass, so code under the button doesn't show through.
            var corner = new Border();
            corner.CornerRadius = new CornerRadius(14);
            corner.Background = Theme.Smoked;
            corner.HorizontalAlignment = HorizontalAlignment.Right;
            corner.VerticalAlignment = VerticalAlignment.Top;
            corner.Margin = new Thickness(0, 5, 5, 0);
            corner.Opacity = 0;
            corner.Child = copy;

            DispatcherTimer reset = null;
            copy.Click += delegate
            {
                try
                {
                    Clipboard.SetText(code.Replace("\n", "\r\n"));
                }
                catch (Exception)
                {
                    return;
                }
                icon.Text = Glyphs.Check;
                icon.Foreground = Palette.Of(Palette.Green, 255);
                if (reset != null) reset.Stop();
                reset = new DispatcherTimer();
                reset.Interval = TimeSpan.FromSeconds(1.6);
                reset.Tick += delegate
                {
                    reset.Stop();
                    icon.Text = Glyphs.Copy;
                    icon.Foreground = Theme.Fg2;
                };
                reset.Start();
            };

            var block = new Grid();
            block.Margin = new Thickness(0, 0, 0, 9);
            block.Children.Add(box);
            block.Children.Add(corner);
            block.MouseEnter += delegate { Anim.To(corner, UIElement.OpacityProperty, 1, 140, Anim.EaseOut()); };
            block.MouseLeave += delegate { Anim.To(corner, UIElement.OpacityProperty, 0, 220, Anim.EaseOut()); };
            return block;
        }

        public static TextBlock Inline(string text, double size, Brush brush)
        {
            TextBlock t = Views.Text("", size, FontWeights.Normal, brush);
            t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            t.LineHeight = Math.Round(size * 1.45);
            // A line holding a tall formula (a fraction, say) grows to fit it.
            if (AddInlines(t.Inlines, text ?? "", size, brush, false, false)) t.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            return t;
        }

        // Adds text with its formatting and maths; true if there was maths.
        private static bool AddInlines(InlineCollection into, string text, double size, Brush brush, bool bold, bool italic)
        {
            bool maths = false;
            int at = 0;
            foreach (Match m in InlineRx.Matches(text))
            {
                if (m.Index > at) into.Add(Plain(text.Substring(at, m.Index - at), bold, italic));
                if (m.Groups["code"].Success)
                {
                    var r = new Run(m.Groups["code"].Value);
                    r.FontFamily = Mono;
                    r.FontSize = size - 1;
                    r.Background = Palette.CodeBack;
                    into.Add(r);
                }
                else if (m.Groups["display"].Success || m.Groups["maths"].Success || m.Groups["bare"].Success)
                {
                    bool display = m.Groups["display"].Success;
                    string tex = display ? m.Groups["display"].Value
                               : m.Groups["maths"].Success ? m.Groups["maths"].Value : m.Groups["bare"].Value;
                    FrameworkElement formula = display ? TexMath.Display(tex, size, brush) : TexMath.Inline(tex, size, brush);
                    if (formula == null)
                    {
                        into.Add(Plain(m.Value, bold, italic)); // as written
                    }
                    else
                    {
                        var holder = new InlineUIContainer(formula);
                        holder.BaselineAlignment = BaselineAlignment.Baseline;
                        into.Add(holder);
                        maths = true;
                    }
                }
                else if (m.Groups["dollar"].Success)
                {
                    into.Add(Plain("$", bold, italic));
                }
                else if (m.Groups["bold"].Success)
                {
                    maths |= AddInlines(into, m.Groups["bold"].Value, size, brush, true, italic);
                }
                else if (m.Groups["link"].Success)
                {
                    Run r = Plain(m.Groups["link"].Value, bold, italic);
                    r.Foreground = Theme.Solid(255, 238, 150, 118);
                    r.TextDecorations = TextDecorations.Underline;
                    into.Add(r);
                }
                else
                {
                    maths |= AddInlines(into, m.Groups["italic"].Value, size, brush, bold, true);
                }
                at = m.Index + m.Length;
            }
            if (at < text.Length) into.Add(Plain(text.Substring(at), bold, italic));
            return maths;
        }

        private static Run Plain(string text, bool bold, bool italic)
        {
            var r = new Run(text);
            if (bold)
            {
                r.FontWeight = FontWeights.SemiBold;
                r.Foreground = Theme.Fg;
            }
            if (italic) r.FontStyle = FontStyles.Italic;
            return r;
        }
    }

    // A table in a reply. Columns are as wide as their text if it all fits;
    // otherwise the longer ones wrap. A table that can't fit even then is
    // scaled down, as a wide formula is.
    internal sealed class TableView : Panel
    {
        private const double PadX = 10, LongestWord = 150;

        private readonly int columns;
        private readonly double[] least, natural;
        private double[] widths, heights;
        private double scale = 1;

        public TableView(MarkdownTable table, double size)
        {
            columns = table.Aligns.Length;
            least = new double[columns];
            natural = new double[columns];
            for (int r = 0; r < table.Rows.Count; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    TextBlock t = Markdown.Inline(table.Rows[r][c], size, Theme.Fg);
                    if (r == 0) t.FontWeight = FontWeights.SemiBold;
                    t.TextAlignment = table.Aligns[c] == ColumnAlign.Right ? TextAlignment.Right
                                    : table.Aligns[c] == ColumnAlign.Centre ? TextAlignment.Center : TextAlignment.Left;
                    least[c] = Math.Max(least[c], LeastWidth(t) + 2 * PadX);
                    var cell = new Border();
                    cell.Padding = new Thickness(PadX, 5, PadX, 6);
                    cell.BorderBrush = r == 1 ? Theme.Solid(70, 255, 255, 255) : Palette.CardEdge;
                    cell.BorderThickness = new Thickness(0, r == 0 ? 0 : 1, 0, 0);
                    cell.Child = t;
                    Children.Add(cell);
                }
            }
        }

        // The widest thing in a cell that shouldn't be broken: a formula, or
        // a word (unless it's very long, such as a path).
        private static double LeastWidth(TextBlock t)
        {
            double widest = 0;
            foreach (Inline part in t.Inlines)
            {
                var holder = part as InlineUIContainer;
                var run = part as Run;
                if (holder != null)
                {
                    holder.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    widest = Math.Max(widest, holder.Child.DesiredSize.Width);
                }
                else if (run != null)
                {
                    foreach (string word in Regex.Split(run.Text ?? "", @"\s+"))
                    {
                        if (word.Length == 0) continue;
                        TextBlock w = Views.Text(word, run.FontSize, FontWeights.SemiBold, Theme.Fg);
                        w.FontFamily = run.FontFamily;
                        w.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        widest = Math.Max(widest, Math.Min(LongestWord, w.DesiredSize.Width));
                    }
                }
            }
            return Math.Ceiling(widest) + 1;
        }

        protected override Size MeasureOverride(Size available)
        {
            for (int c = 0; c < columns; c++) natural[c] = least[c];
            for (int i = 0; i < Children.Count; i++)
            {
                Children[i].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                natural[i % columns] = Math.Max(natural[i % columns], Math.Ceiling(Children[i].DesiredSize.Width) + 1);
            }
            widths = MarkdownTable.Fit(least, natural, available.Width);
            heights = new double[Children.Count / columns];
            double w = 0, h = 0;
            for (int c = 0; c < columns; c++)
            {
                widths[c] = Math.Floor(widths[c]);
                w += widths[c];
            }
            for (int i = 0; i < Children.Count; i++)
            {
                Children[i].Measure(new Size(widths[i % columns], double.PositiveInfinity));
                heights[i / columns] = Math.Max(heights[i / columns], Math.Ceiling(Children[i].DesiredSize.Height));
            }
            foreach (double row in heights) h += row;
            scale = w > available.Width ? available.Width / w : 1;
            return new Size(w * scale, h * scale);
        }

        protected override Size ArrangeOverride(Size final)
        {
            RenderTransform = scale < 1 ? new ScaleTransform(scale, scale) : null;
            double y = 0;
            for (int r = 0; r < heights.Length; r++)
            {
                double x = 0;
                for (int c = 0; c < columns; c++)
                {
                    Children[r * columns + c].Arrange(new Rect(x, y, widths[c], heights[r]));
                    x += widths[c];
                }
                y += heights[r];
            }
            return final;
        }
    }
}
