// ---------------------------------------------------------------------------
// Showing Claude's replies, in the same glass as the box:
//
//   ReplyBubble  pops up when a run finishes, without taking the keyboard
//                from what you're reading: the headline, plus buttons that
//                suit the reply (before/after, changelog, answer, findings,
//                or the options of a question).
//   ReplyPanel   the whole reply: tabs for the reply itself and the before
//                and after of every edit (stacked, or as tracked changes).
//   MessageSheet a short message with a button or two (confirming Exit, or
//                setting up the keyboard shortcut).
//
// A port of the Windows ReplyViews.cs. The data comes from Replies.cs;
// TrayApp (IReplyHost) does the rest.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    // What the bubble and the panel need from the rest of the app.
    internal interface IReplyHost
    {
        AppState State { get; }
        QuickSendWindow Box { get; }
        void ShowPanel(Reply reply);
        void ShowPanel(Reply reply, ReplyPanel replacing);
        void OpenLog(Reply reply);
        void SendFollowUp(Reply reply, string instruction);
        void AnswerInBox(Reply reply);
        void EditInBox(Reply reply);
        void AllowTools(List<string> rules);
        bool TryGetBoxRect(out PixelRect rect);
    }

    // -----------------------------------------------------------------------
    // Colours for replies
    // -----------------------------------------------------------------------
    internal static class Palette
    {
        public static readonly Color Green = Color.FromRgb(124, 214, 152);
        public static readonly Color Red = Color.FromRgb(255, 138, 128);
        public static readonly Color Amber = Color.FromRgb(240, 192, 96);
        public static readonly Color Blue = Color.FromRgb(128, 182, 255);

        public static readonly IBrush AddedText = Look.Solid(255, 200, 250, 216);
        public static readonly IBrush AddedBack = Look.Solid(64, 80, 200, 120);
        public static readonly IBrush RemovedText = Look.Solid(255, 255, 200, 192);
        public static readonly IBrush RemovedBack = Look.Solid(70, 235, 85, 75);
        public static readonly IBrush Card = Look.Solid(64, 0, 0, 0);
        public static readonly IBrush CardEdge = Look.Solid(24, 255, 255, 255);
        public static readonly IBrush CodeBack = Look.Solid(30, 255, 255, 255);
        public static readonly IBrush Link = Look.Solid(255, 238, 150, 118);

        public static IBrush Of(Color c, byte alpha)
        {
            return Look.Solid(alpha, c.R, c.G, c.B);
        }

        public static Color ForStatus(Reply r)
        {
            if (r.Failed) return Red;
            if (r.Format == ReplyFormat.Question) return Look.AccentLight;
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
            return Look.AccentLight;
        }
    }

    // -----------------------------------------------------------------------
    // A floating sheet of glass: the window the bubble and the panel share.
    // -----------------------------------------------------------------------
    internal abstract class FloatingSheet : Window
    {
        protected const double PadSide = GlassSheet.PadSide, PadTop = GlassSheet.PadTop, PadBottom = GlassSheet.PadBottom;
        protected const double EdgeGap = 20;

        protected readonly IReplyHost Host;
        protected Screen Monitor;
        protected double GlassW, GlassH;
        protected bool UserPlaced;

        private GlassSheet sheet;
        private bool dragging, closing;

        protected FloatingSheet(bool noActivate, IReplyHost host)
        {
            Host = host;
            FloatingWindow.Setup(this, !noActivate);
            PointerMoved += (s, e) => EndDrag(e);
            PointerEntered += (s, e) => EndDrag(e);
        }

        public bool IsClosing
        {
            get { return closing; }
        }

        protected abstract void Place();

        // Wraps content in the glass and makes that the window's content.
        protected Border SetGlass(Control content, double width, double height, double radius)
        {
            GlassW = width;
            GlassH = height;
            Width = width + 2 * PadSide;
            Height = height + PadTop + PadBottom;
            sheet = new GlassSheet(content, width, height, radius);
            sheet.Glass.PointerPressed += OnGlassPointerPressed;
            Content = sheet.Root;
            return sheet.Glass;
        }

        private void OnGlassPointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragging = true;
            UserPlaced = true;
            BeginMoveDrag(e);
        }

        private void EndDrag(PointerEventArgs e)
        {
            if (!dragging || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragging = false;
            if (Screens != null) Monitor = Screens.ScreenFromWindow(this) ?? Monitor;
        }

        // Puts the sheet in place, then fades and springs it in.
        protected void Appear()
        {
            Opacity = 0;
            Place();
            Show();
            Place();
            sheet.PlayShow(this, 0.95);
        }

        public virtual void FadeAway()
        {
            if (closing) return;
            closing = true;
            sheet.PlayHide(this, 130, Close);
        }

        // The display you're working on: the box's, if it's open.
        protected Screen WorkingScreen()
        {
            PixelRect box;
            if (Host.TryGetBoxRect(out box) && Screens != null)
            {
                Screen s = Screens.ScreenFromPoint(box.Center);
                if (s != null) return s;
            }
            return Desk.ActiveScreen(this, Host.Box.PlacedScreen ?? Monitor);
        }

        // The glass's top-left corner, in pixels, for the box's remembered
        // spot (say, bottom-right) on Monitor.
        protected void AnchorOnMonitor(AppState state, out int x, out int y)
        {
            double s = Monitor.Scaling;
            PixelRect work = Monitor.WorkingArea;
            int gap = Px(EdgeGap, s);
            int freeX = Math.Max(0, work.Width - Px(GlassW, s) - 2 * gap);
            int freeY = Math.Max(0, work.Height - Px(GlassH, s) - 2 * gap);
            x = work.X + gap + (int)Math.Round(state.PlaceX * freeX);
            y = work.Y + gap + (int)Math.Round(state.PlaceY * freeY);
        }

        // Moves a spot on Monitor clear of what's already there.
        protected void KeepClear(ref int x, ref int y, List<Area> taken)
        {
            double s = Monitor.Scaling;
            PixelRect work = Monitor.WorkingArea;
            int edge = Px(EdgeGap, s);
            Placement.KeepClear(ref x, ref y, Px(GlassW, s), Px(GlassH, s), Px(12, s), taken,
                new Area(work.X + edge, work.Y + edge, work.Right - edge, work.Bottom - edge));
        }

        protected void MoveGlass(int x, int y)
        {
            if (Monitor == null) return;
            double s = Monitor.Scaling;
            Position = new PixelPoint(x - Px(PadSide, s), y - Px(PadTop, s));
        }

        protected static int Px(double dips, double scale)
        {
            return FloatingWindow.Px(dips, scale);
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
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private Action ticksChanged;      // updates the Send button

        public ReplyBubble(Reply reply, IReplyHost host) : base(true, host)
        {
            this.reply = reply;
            Title = "Claude's reply";

            Control content = Build(CutsQuestionShort());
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
            PointerEntered += delegate { timer.Stop(); };
            PointerExited += delegate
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
            PixelRect box;
            bool boxShown = Host.TryGetBoxRect(out box);
            Monitor = WorkingScreen();
            if (Monitor == null) return;
            int x, y;
            if (!boxShown)
            {
                AnchorOnMonitor(Host.State, out x, out y);
            }
            else
            {
                double s = Monitor.Scaling;
                PixelRect work = Monitor.WorkingArea;
                int gw = Px(GlassW, s), gh = Px(GlassH, s), gap = Px(12, s);
                bool roomAbove = box.Y - gap - gh >= work.Y;
                bool roomBelow = box.Bottom + gap + gh <= work.Bottom;
                bool above = roomAbove && (Host.State.PlaceY >= 0.5 || !roomBelow);
                x = box.X + (int)Math.Round((box.Width - gw) * Host.State.PlaceX);
                y = above ? box.Y - gap - gh : box.Bottom + gap;
                x = Math.Max(work.X, Math.Min(x, work.Right - gw));
                y = Math.Max(work.Y, Math.Min(y, work.Bottom - gh));
            }
            List<Area> taken = ReplyPanel.PinnedAreas();
            if (taken.Count > 0 && boxShown) taken.Add(new Area(box.X, box.Y, box.Right, box.Bottom));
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
            Control trial = Build(false);
            trial.Measure(new Size(W, double.PositiveInfinity));
            trial.Arrange(new Rect(0, 0, W, trial.DesiredSize.Height));
            return Views.CutShort(trial);
        }

        private Control Build(bool readMore)
        {
            var stack = new StackPanel();
            stack.Margin = new Thickness(16, 12, 10, 14);

            // Status, folder and time, and a close button.
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            top.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Control badge = Views.StatusBadge(reply, 22);
            badge.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(badge);
            TextBlock meta = Look.Label(Views.MetaLine(reply, false), 12, FontWeight.Normal, Look.Fg3);
            meta.Margin = new Thickness(9, 0, 6, 1);
            Grid.SetColumn(meta, 1);
            top.Children.Add(meta);
            var close = new GlassButton(Look.Glyph(Icons.Close, 10, Look.Fg2), 26, 26, ButtonLook.Plain);
            close.ToolTipText = "Dismiss";
            close.Click += FadeAway;
            Grid.SetColumn(close, 2);
            top.Children.Add(close);
            stack.Children.Add(top);

            TextBlock head = Views.Text(reply.Headline, 14.5, FontWeight.SemiBold, Look.Fg);
            head.Margin = new Thickness(1, 7, 8, 0);
            Views.MaxLines(head, 3);
            stack.Children.Add(head);

            if (!reply.RunFailed && reply.Format == ReplyFormat.Question)
            {
                string question = Views.PlainText(reply.Details);
                if (question.Length > 0)
                {
                    TextBlock q = Views.Text(question, 13, FontWeight.Normal, Look.Fg2);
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
                list.Children.Add(Views.ActionRow(Icons.Forward, instruction, lines, "Send this to Claude", delegate
                {
                    Host.SendFollowUp(reply, instruction);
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
                Host.OpenLog(reply);
                FadeAway();
            };
            Action openPanel = delegate { Host.ShowPanel(reply); };
            if (reply.Status == ReplyStatus.Failed)
            {
                bar.Children.Add(Views.Button(Icons.Document, "Read more", true, "Open the log", openLog));
                return;
            }
            switch (reply.Format)
            {
                case ReplyFormat.Question:
                    // With Send there isn't room for all four; the panel has the log too.
                    if (!reply.PickMany || !readMore)
                    {
                        bar.Children.Add(Views.Button(Icons.Document, "Log", false, "Open the log", openLog));
                    }
                    if (readMore)
                    {
                        bar.Children.Add(Views.Button(Icons.Read, "Read more", false, "See the whole question", openPanel));
                    }
                    bar.Children.Add(Views.Button(Icons.Reply, "Reply…", !reply.PickMany, "Write your own answer in the box",
                        delegate
                        {
                            FadeAway();
                            Host.AnswerInBox(reply);
                        }));
                    if (reply.PickMany)
                    {
                        bar.Children.Add(Views.SendTicked(reply, delegate
                        {
                            Host.SendFollowUp(reply, Picks.Join(Picks.Ready(reply)));
                            FadeAway();
                        }, out ticksChanged));
                    }
                    break;
                case ReplyFormat.Brief:
                    bar.Children.Add(Views.Button(Icons.Document, "Read more", reply.Edits.Count == 0,
                        "Open the log: Claude's whole reply", openLog));
                    if (reply.Edits.Count > 0)
                    {
                        bar.Children.Add(Views.Button(Icons.Edit, "Before / after", true, "See exactly what changed", openPanel));
                    }
                    break;
                default:
                    bar.Children.Add(Views.Button(Icons.Document, "Log", false, "Open the log", openLog));
                    bar.Children.Add(Views.Button(PrimaryIcon(), PrimaryLabel(), true, null, openPanel));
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

        private string PrimaryIcon()
        {
            switch (reply.Format)
            {
                case ReplyFormat.Changes: return Icons.Edit;
                case ReplyFormat.Changelog: return Icons.List;
                case ReplyFormat.Findings: return Icons.Flag;
                default: return Icons.Read;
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
        private Reply older, newer;            // the messages either side of it in History
        private readonly List<string> tabNames = new List<string>();
        private readonly List<Control> tabViews = new List<Control>();
        private int editsTab = -1;
        private Segmented tabs;
        private Control viewToggle;
        private ScrollViewer scroller;
        private IntPtr previousWindow;
        private bool keepPreviousWindow;
        private bool pinned;                   // stays open when another reply opens
        private GlassButton pinButton, closeButton;
        private Icon pinIcon;
        private Border navHolder;

        public ReplyPanel(Reply reply, IReplyHost host) : base(false, host)
        {
            this.reply = reply;
            Title = "Claude's reply";
            Monitor = WorkingScreen();
            FindNeighbours();

            DefineTabs();

            var layout = new Grid();
            layout.Margin = new Thickness(Side, 16, Side, 14);
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            layout.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Control header = BuildHeader();
            layout.Children.Add(header);
            Control asked = BuildYouAsked();
            Grid.SetRow(asked, 1);
            layout.Children.Add(asked);
            Control bar = BuildTabBar();
            Grid.SetRow(bar, 2);
            layout.Children.Add(bar);
            Control body = BuildBody();
            Grid.SetRow(body, 3);
            layout.Children.Add(body);
            Control footer = BuildFooter();
            Grid.SetRow(footer, 4);
            layout.Children.Add(footer);

            // As tall as the first tab needs, with room for the others to be
            // read without much scrolling, up to most of the display.
            double chrome = 16 + 14;
            foreach (Control part in new[] { header, asked, bar, footer })
            {
                part.Measure(new Size(BodyW, double.PositiveInfinity));
                chrome += part.DesiredSize.Height;
            }
            double content = 0;
            for (int i = 0; i < tabViews.Count; i++)
            {
                Control view = i == editsTab ? BuildEdits(false) : tabViews[i];
                view.Measure(new Size(BodyW, double.PositiveInfinity));
                double needs = view.DesiredSize.Height;
                content = Math.Max(content, i == 0 ? needs : Math.Min(needs, 420));
            }
            double room = Monitor != null ? Monitor.WorkingArea.Height / Monitor.Scaling - 2 * EdgeGap : 860;
            double height = Math.Max(150, Math.Min(Math.Min(860, room), Math.Ceiling(chrome + content + 4)));
            SetGlass(layout, W, height, Radius);

            if (tabViews.Count > 0) ShowTab(0);
            AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            Closed += delegate { pinnedPanels.Remove(this); };
            // Before a click gives it the keyboard, note which window had it:
            // a pinned panel is there while you move between others.
            PointerEntered += delegate
            {
                IntPtr foreign = Desk.ForeignActiveWindow();
                if (!IsActive && foreign != IntPtr.Zero) previousWindow = foreign;
            };
        }

        public Reply Reply
        {
            get { return reply; }
        }

        public void Open()
        {
            if (!keepPreviousWindow) previousWindow = WindowBehind();
            Appear();
            TakeKeyboard();
        }

        private void TakeKeyboard()
        {
            Activate();
            Desk.Raise(this);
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
            if (IsActive) Desk.Restore(previousWindow);
        }

        // The window to give the keyboard back to: the one you're in, or if
        // that's a pinned panel, the one you were in before it.
        private static IntPtr WindowBehind()
        {
            ReplyPanel panel = pinnedPanels.Find(delegate(ReplyPanel p) { return p.IsActive; });
            return panel != null ? panel.previousWindow : Desk.ForeignActiveWindow();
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
            pinIcon.Brush = pinned ? Look.Accent : Look.Fg2;
            pinButton.ToolTipText = pinned
                ? "Unpin (Ctrl+P): close when another reply opens"
                : "Pin (Ctrl+P): stay open when another reply opens";
            closeButton.ToolTipText = pinned ? "Close" : "Close (Esc)";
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
            previousWindow = WindowBehind();
            TakeKeyboard();
        }

        // Where the pinned panels are on screen, in pixels.
        public static List<Area> PinnedAreas()
        {
            var areas = new List<Area>();
            foreach (ReplyPanel p in pinnedPanels)
            {
                if (p.IsClosing || !p.IsVisible) continue;
                double s = p.Monitor != null ? p.Monitor.Scaling : 1;
                int left = p.Position.X + Px(PadSide, s), top = p.Position.Y + Px(PadTop, s);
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
            if (UserPlaced || Monitor == null) return;
            int x, y;
            AnchorOnMonitor(Host.State, out x, out y);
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
            if (other.Monitor != null) Monitor = other.Monitor;
            if (other.UserPlaced)
            {
                UserPlaced = true;
                PixelPoint spot = other.Position;
                if (Monitor != null)
                {
                    // The one it replaces may have been shorter.
                    double s = Monitor.Scaling;
                    PixelRect work = Monitor.WorkingArea;
                    int top = spot.Y + Px(PadTop, s);
                    if (top + Px(other.GlassH, s) <= work.Bottom)
                    {
                        top = Math.Max(work.Y, Math.Min(top, work.Bottom - Px(GlassH, s)));
                        spot = new PixelPoint(spot.X, top - Px(PadTop, s));
                    }
                }
                Position = spot;
            }
            if (other.pinned) SetPinned(true);
        }

        // The next older (-1) or newer (+1) message from this folder.
        private void Step(int direction)
        {
            Reply to = direction < 0 ? older : newer;
            if (to != null) Host.ShowPanel(to, this);
        }

        // ---- tabs ----------------------------------------------------------

        private void DefineTabs()
        {
            Control main = BuildMain();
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

        private void AddTab(string name, Control view)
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
                case ReplyFormat.Findings: return reply.Findings.Count > 0 ? "Findings · " + reply.Findings.Count : "Findings";
                case ReplyFormat.Question: return "Question";
                case ReplyFormat.Changes: return "Notes";
                default: return "Summary";
            }
        }

        private void ShowTab(int index)
        {
            if (index < 0 || index >= tabViews.Count) return;
            scroller.Content = index == editsTab ? BuildEdits(Host.State.TrackChanges) : tabViews[index];
            scroller.Offset = new Vector(0, 0);
            if (viewToggle != null) viewToggle.Opacity = index == editsTab ? 1 : 0;
            if (viewToggle != null) viewToggle.IsHitTestVisible = index == editsTab;
            if (tabs != null) tabs.Select(index);
        }

        private int CurrentTab
        {
            get { return tabs != null ? tabs.Selected : 0; }
        }

        // ---- header, tabs and footer --------------------------------------

        private Control BuildHeader()
        {
            var g = new Grid();
            g.Margin = new Thickness(0, 0, -6, 12);
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            Control badge = Views.StatusBadge(reply, 26);
            badge.Margin = new Thickness(0, 1, 12, 0);
            g.Children.Add(badge);

            var text = new StackPanel();
            TextBlock head = Views.Text(reply.Headline, 16, FontWeight.SemiBold, Look.Fg);
            head.FontFamily = Look.DisplayFont;
            text.Children.Add(head);
            TextBlock meta = Views.Text(Views.MetaLine(reply, true), 12, FontWeight.Normal, Look.Fg3);
            meta.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(meta);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);

            var close = new GlassButton(Look.Glyph(Icons.Close, 11, Look.Fg2), 30, 30, ButtonLook.Plain);
            close.Click += FadeAway;
            closeButton = close;
            pinIcon = Look.Glyph(Icons.Pin, 14, Look.Fg2);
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
        private Control BuildNav()
        {
            if (older == null && newer == null) return null;
            var nav = new StackPanel();
            nav.Orientation = Orientation.Horizontal;
            nav.VerticalAlignment = VerticalAlignment.Top;
            nav.Margin = new Thickness(8, -4, 0, 0);
            nav.Children.Add(NavButton(Icons.ChevronLeft, "Older message (\u2190)", older != null, -1));
            TextBlock where = Views.Text(History.Position(reply), 11.5, FontWeight.Normal, Look.Fg3);
            where.TextWrapping = TextWrapping.NoWrap;
            where.VerticalAlignment = VerticalAlignment.Center;
            where.Margin = new Thickness(2, 0, 2, 1);
            nav.Children.Add(where);
            nav.Children.Add(NavButton(Icons.ChevronRight, "Newer message (\u2192)", newer != null, +1));
            return nav;
        }

        private GlassButton NavButton(string icon, string tip, bool enabled, int direction)
        {
            var b = new GlassButton(Look.Glyph(icon, 12, Look.Fg2), 26, 30, ButtonLook.Plain);
            b.ToolTipText = tip;
            if (!enabled)
            {
                b.Opacity = 0.3;
                b.IsHitTestVisible = false;
            }
            b.Click += delegate { Step(direction); };
            return b;
        }

        // What you sent, under the headline: two lines, and the rest on a click.
        private Control BuildYouAsked()
        {
            string sent = (reply.Instruction ?? "").Trim();
            var card = new Border();
            if (sent.Length == 0)
            {
                card.IsVisible = false;
                return card;
            }
            card.CornerRadius = new CornerRadius(11);
            card.Background = Look.Solid(14, 255, 255, 255);
            card.Padding = new Thickness(RowReach + 2, 7, 12, 8);
            card.Margin = new Thickness(-RowReach, 0, 0, 12);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            TextBlock you = Views.Text("You", 13, FontWeight.SemiBold, Look.Fg3);
            you.Margin = new Thickness(0, 0, 8, 0);
            Views.MaxLines(you, 1);
            g.Children.Add(you);
            TextBlock t = Views.Text(sent, 13, FontWeight.Normal, Look.Fg2);
            Views.MaxLines(t, 2);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            card.Child = g;
            bool expanded = false;
            card.PointerPressed += (s, e) => { e.Handled = true; };
            card.PointerReleased += (s, e) =>
            {
                e.Handled = true;
                if (!expanded && !Views.CutShort(t)) return;
                expanded = !expanded;
                t.MaxLines = expanded ? Views.AllLines : 2;
                ToolTip.SetTip(card, expanded ? "Show less" : "Show all of it");
            };
            card.AttachedToVisualTree += delegate
            {
                Dispatcher.UIThread.Post(delegate
                {
                    if (!Views.CutShort(t)) return;
                    card.Cursor = Look.Hand;
                    ToolTip.SetTip(card, "Show all of it");
                }, DispatcherPriority.Background);
            };
            return card;
        }

        private Control BuildTabBar()
        {
            var g = new Grid();
            bool many = tabNames.Count > 1;
            if (!many && editsTab < 0)
            {
                g.IsVisible = false;
                return g;
            }
            g.Margin = new Thickness(0, 0, 0, 12);
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            if (many)
            {
                var names = new List<string>(tabNames);
                if (editsTab >= 0) names[editsTab] = "Before / after · " + reply.Edits.Count;
                tabs = new Segmented(names.ToArray(), 0);
                tabs.HorizontalAlignment = HorizontalAlignment.Left;
                tabs.Changed += ShowTab;
                g.Children.Add(tabs);
            }
            if (editsTab >= 0)
            {
                var toggle = new Segmented(new[] { "Stacked", "Track changes" }, Host.State.TrackChanges ? 1 : 0);
                ToolTip.SetTip(toggle, "Stacked: the old text above the new.\nTrack changes: one text, with cuts struck through and additions highlighted.");
                toggle.Changed += delegate(int i)
                {
                    Host.State.TrackChanges = i == 1;
                    Host.State.Save();
                    if (CurrentTab == editsTab) ShowTab(editsTab);
                };
                Grid.SetColumn(toggle, 1);
                g.Children.Add(toggle);
                viewToggle = toggle;
            }
            return g;
        }

        private Control BuildBody()
        {
            scroller = new ScrollViewer();
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroller.Focusable = false;
            // The scroll bar sits in the margin, not over the text. And the
            // scroller cuts off whatever is outside it, so it reaches as far
            // left as the rows do (or their rounded corners would be cut
            // square), with the text starting back where it was.
            scroller.Margin = new Thickness(-RowReach, 0, -14, 0);
            scroller.Padding = new Thickness(RowReach, 0, 14, 0);
            // Nothing beyond the headline: just the header and the buttons.
            if (tabViews.Count == 0) scroller.IsVisible = false;
            return scroller;
        }

        private Control BuildFooter()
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
            GlassButton copy = Views.Button(Icons.Copy, "Copy", false, "Copy the reply as text (Ctrl+C)", null, out copyWord);
            copy.Click += delegate
            {
                CopyReply();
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
            bar.Children.Add(Views.Button(Icons.Document, "Open log", false,
                "The whole run in your text editor: your instruction, Claude's reply and any errors",
                delegate { Host.OpenLog(reply); }));
            if ((reply.Instruction ?? "").Trim().Length > 0)
            {
                bar.Children.Add(Views.Button(Icons.Edit, "Send again\u2026", false,
                    "Put this instruction back in the box, to change it and send it again", delegate
                    {
                        LetGo();
                        Host.EditInBox(reply);
                    }));
            }
            bar.Children.Add(Views.Button(Icons.Send, "New message", true,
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
            row.ColumnDefinitions.Add(new ColumnDefinition(24, GridUnitType.Pixel));
            row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Icon icon = Look.Glyph(Icons.Warning, 14, Palette.Of(Palette.Amber, 255));
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 2, 0, 0);
            row.Children.Add(icon);
            TextBlock what = Views.Text("Claude wasn't allowed to: " + string.Join("; ", texts.ToArray()),
                12.5, FontWeight.Normal, Look.Fg2);
            Views.MaxLines(what, 2);
            what.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(what, string.Join("\n", texts.ToArray()));
            Grid.SetColumn(what, 1);
            row.Children.Add(what);
            stack.Children.Add(row);
            if (rules.Count == 0) return;

            string names = Permissions.Describe(rules);
            Border retry = null;
            retry = Views.ActionRow(Icons.Forward, "Try again now that " + names + (rules.Count == 1 ? " is" : " are") + " allowed",
                1, "Send this to Claude", delegate
                {
                    Host.SendFollowUp(reply, "I've now allowed " + string.Join(", ", rules.ToArray()) + ". Please try again.");
                    retry.IsVisible = false;
                    LetGo();
                });
            retry.Margin = new Thickness(-RowReach, -4, 0, 8);
            retry.IsVisible = false;

            bool prefixes = rules.Exists(r => r.EndsWith(":*)"));
            string tip = "Let Claude use these from now on without asking:\n    " + string.Join("\n    ", rules.ToArray()) + "\n\n" +
                         (prefixes ? "A rule like Bash(python:*) allows any command that starts with that word.\n" : "") +
                         "They're kept in " + Permissions.FilePath + ".\n" +
                         "Delete a line there to take one back (tray menu: Allowed tools).";
            TextBlock word;
            GlassButton allow = Views.Button(Icons.Shield, "Allow " + names, false, tip, null, out word);
            allow.Margin = new Thickness(10, 0, 0, 0);
            allow.VerticalAlignment = VerticalAlignment.Center;
            allow.Click += delegate
            {
                Host.AllowTools(rules);
                word.Text = "Allowed";
                allow.IsHitTestVisible = false;
                allow.Opacity = 0.6;
                retry.IsVisible = true;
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
            row = Views.ActionRow(Icons.Forward, instruction, Views.AllLines, "Send this to Claude", delegate
            {
                Host.SendFollowUp(reply, instruction);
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
            Host.AnswerInBox(reply);
        }

        private async void CopyReply()
        {
            try
            {
                IClipboard clipboard = Clipboard;
                if (clipboard != null) await clipboard.SetTextAsync(ReplyText.Render(reply));
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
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
                    bool back = (e.KeyModifiers & KeyModifiers.Shift) != 0;
                    ShowTab((CurrentTab + (back ? tabNames.Count - 1 : 1)) % tabNames.Count);
                    break;
                case Key.Down: ScrollBy(48); break;
                case Key.Up: ScrollBy(-48); break;
                case Key.PageDown:
                case Key.Space: ScrollBy(scroller.Viewport.Height - 40); break;
                case Key.PageUp: ScrollBy(-(scroller.Viewport.Height - 40)); break;
                case Key.Home: scroller.Offset = new Vector(0, 0); break;
                case Key.End: scroller.Offset = new Vector(0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)); break;
                default: return;
            }
            e.Handled = true;
        }

        private void ScrollBy(double dy)
        {
            double max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            scroller.Offset = new Vector(0, Math.Max(0, Math.Min(max, scroller.Offset.Y + dy)));
        }

        // ---- the reply itself ----------------------------------------------

        // The first tab: the reply in its own format. Null if there's nothing
        // to show beyond the headline.
        private Control BuildMain()
        {
            var stack = new StackPanel();
            string details = reply.Details.Length > 0 ? reply.Details
                           : reply.Format == ReplyFormat.Changes ? "" : reply.Text;
            if (details.Length > 0)
            {
                Control text = Markdown.Render(details, 13.5);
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
                Control pill = Views.Pill(group.Name.ToUpperInvariant(), Palette.ForGroup(group.Name));
                pill.Margin = new Thickness(0, first ? 0 : 12, 0, 7);
                first = false;
                stack.Children.Add(pill);
                foreach (string item in group.Items)
                {
                    stack.Children.Add(Views.Bullet("•", Views.TextWithAside(item, 13.5), 0));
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
            var counts = Views.Text("", 12, FontWeight.Normal, Look.Fg3);
            counts.Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 6, 0, 10);
            AddCount(counts, errors, "error", Palette.Red);
            AddCount(counts, warnings, "warning", Palette.Amber);
            AddCount(counts, notes, "note", Palette.Blue);
            stack.Children.Add(counts);

            foreach (Finding f in reply.Findings)
            {
                var row = new Grid();
                row.Margin = new Thickness(0, 0, 0, 12);
                row.ColumnDefinitions.Add(new ColumnDefinition(78, GridUnitType.Pixel));
                row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                Control pill = Views.Pill(f.Level.ToUpperInvariant(), Palette.ForLevel(f.Level));
                pill.VerticalAlignment = VerticalAlignment.Top;
                pill.Margin = new Thickness(0, 2, 0, 0);
                row.Children.Add(pill);
                var text = new StackPanel();
                if (f.Where.Length > 0)
                {
                    TextBlock where = Views.Text(f.Where, 12, FontWeight.SemiBold, Look.Fg3);
                    where.Margin = new Thickness(0, 1, 0, 2);
                    text.Children.Add(where);
                }
                text.Children.Add(Markdown.Inline(f.Text, 13.5, Look.Fg));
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
                var dot = new Run("  ·  ");
                dot.Foreground = Look.Fg3;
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
            list.Children.Add(Views.ActionRow(Icons.Reply, "Something else…", 1, "Write your own answer in the box", delegate
            {
                LetGo();
                Host.AnswerInBox(reply);
            }));
            if (!anyLeft) return;
            GlassButton send = Views.SendTicked(reply, delegate
            {
                Host.SendFollowUp(reply, Picks.Join(Picks.Ready(reply)));
                // A pinned panel stays, with what was sent greyed out.
                if (pinned) FillQuestion(list);
                LetGo();
            }, out ticksChanged);
            send.HorizontalAlignment = HorizontalAlignment.Right;
            send.Margin = new Thickness(0, 6, 0, 8);
            list.Children.Add(send);
        }

        // ---- before and after -------------------------------------------------

        private Control BuildEdits(bool tracked)
        {
            var stack = new StackPanel();

            TextBlock summary = Views.Text("", 12, FontWeight.Normal, Look.Fg3);
            summary.Margin = new Thickness(0, 0, 0, 10);
            summary.Inlines.Add(new Run(reply.EditSummary() + "  ·  "));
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
                TextBlock more = Views.Text((reply.Edits.Count - MaxCards) + " more edits are in the log.", 12.5, FontWeight.Normal, Look.Fg3);
                more.Margin = new Thickness(2, 0, 0, 4);
                stack.Children.Add(more);
            }
            return stack;
        }

        private static Control EditCard(FileEdit e, bool tracked)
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
            head.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            head.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            TextBlock where = Views.Text("", 12.5, FontWeight.Normal, Look.Fg);
            var file = new Run(e.ShortPath);
            file.FontWeight = FontWeight.SemiBold;
            file.Foreground = Look.Fg;
            where.Inlines.Add(file);
            string location = e.Kind == EditKind.NewFile ? "new file"
                            : e.Kind == EditKind.WholeFile ? "whole file rewritten"
                            : e.Location;
            if (location.Length > 0)
            {
                var loc = new Run("   " + location);
                loc.Foreground = Look.Fg3;
                where.Inlines.Add(loc);
            }
            head.Children.Add(where);
            TextBlock stat = Views.Text("", 12, FontWeight.Normal, Look.Fg3);
            stat.TextWrapping = TextWrapping.NoWrap;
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
                Control text = Views.DiffText(e.Diff, true, true, true, prose);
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
    // A short message in the same glass, with a button or two
    // -----------------------------------------------------------------------
    internal sealed class MessageSheet : FloatingSheet
    {
        private const double W = 392, Radius = 20;

        public MessageSheet(string heading, string text, string action, Action act, IReplyHost host) : base(false, host)
        {
            Title = heading;
            var stack = new StackPanel();
            stack.Margin = new Thickness(18, 14, 12, 14);

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            TextBlock head = Views.Text(heading, 15, FontWeight.SemiBold, Look.Fg);
            head.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(head);
            var close = new GlassButton(Look.Glyph(Icons.Close, 10, Look.Fg2), 26, 26, ButtonLook.Plain);
            close.ToolTipText = "Close (Esc)";
            close.Click += FadeAway;
            Grid.SetColumn(close, 1);
            top.Children.Add(close);
            stack.Children.Add(top);

            TextBlock body = Views.Text(text, 13, FontWeight.Normal, Look.Fg2);
            body.Margin = new Thickness(0, 8, 8, 0);
            body.LineHeight = 19;
            stack.Children.Add(body);

            var bar = new StackPanel();
            bar.Orientation = Orientation.Horizontal;
            bar.HorizontalAlignment = HorizontalAlignment.Right;
            bar.Margin = new Thickness(0, 14, 4, 0);
            bar.Children.Add(Views.Button(Icons.Close, action != null ? "Cancel" : "Close", action == null, null, FadeAway));
            if (action != null)
            {
                bar.Children.Add(Views.Button(Icons.Check, action, true, null, delegate
                {
                    FadeAway();
                    act();
                }));
            }
            stack.Children.Add(bar);

            stack.Measure(new Size(W, double.PositiveInfinity));
            SetGlass(stack, W, Math.Ceiling(stack.DesiredSize.Height), Radius);
            AddHandler(KeyDownEvent, (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                FadeAway();
            }, RoutingStrategies.Tunnel);
        }

        public void Open()
        {
            Appear();
            Activate();
            Desk.Raise(this);
        }

        protected override void Place()
        {
            Monitor = WorkingScreen();
            if (Monitor == null || UserPlaced) return;
            int x, y;
            AnchorOnMonitor(Host.State, out x, out y);
            MoveGlass(x, y);
        }
    }

    // -----------------------------------------------------------------------
    // Small pieces both windows use
    // -----------------------------------------------------------------------
    internal static class Views
    {
        public static TextBlock Text(string text, double size, FontWeight weight, IBrush brush)
        {
            var t = new TextBlock();
            t.Text = text ?? "";
            t.FontFamily = Look.TextFont;
            t.FontSize = size;
            t.FontWeight = weight;
            t.Foreground = brush;
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }

        // For MaxLines: the same line spacing, but never cut short.
        public const int AllLines = 0;

        public static void MaxLines(TextBlock t, int lines)
        {
            t.LineHeight = Math.Round(t.FontSize * 1.36);
            t.MaxLines = lines;
            t.TextTrimming = TextTrimming.WordEllipsis;
        }

        // Whether MaxLines cut any text in root short. Call it once root has
        // been measured and arranged, so each text knows its width.
        public static bool CutShort(Control root)
        {
            var t = root as TextBlock;
            if (t != null)
            {
                if (t.MaxLines <= 0 || t.Bounds.Width <= 0) return false;
                var whole = new TextBlock();
                whole.Text = t.Text;
                whole.FontFamily = t.FontFamily;
                whole.FontSize = t.FontSize;
                whole.FontWeight = t.FontWeight;
                whole.LineHeight = t.LineHeight;
                whole.TextWrapping = t.TextWrapping;
                whole.Measure(new Size(t.Bounds.Width, double.PositiveInfinity));
                return whole.DesiredSize.Height > t.DesiredSize.Height - t.Margin.Top - t.Margin.Bottom + 0.5;
            }
            var panel = root as Panel;
            if (panel != null)
            {
                foreach (Control child in panel.Children)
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
            return Text(text, 10.5, FontWeight.SemiBold, Look.Fg3);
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
            return string.Join("  ·  ", parts.ToArray());
        }

        private static string Duration(double ms)
        {
            int seconds = (int)Math.Round(ms / 1000);
            if (seconds < 60) return seconds + " s";
            return (seconds / 60) + " min " + (seconds % 60) + " s";
        }

        // A coloured disc: a tick when done, ! when partly done, ? for a
        // question, a cross when blocked or failed.
        public static Control StatusBadge(Reply r, double size)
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
                TextBlock t = Look.Label(mark, Math.Round(size * 0.6), FontWeight.Bold, Palette.Of(c, 255));
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 0, 0, 1);
                badge.Child = t;
            }
            else
            {
                badge.Child = Look.Glyph(r.Failed ? Icons.Close : Icons.Check, Math.Round(size * 0.55), Palette.Of(c, 255));
            }
            return badge;
        }

        public static GlassButton Button(string icon, string text, bool accent, string tip, Action click)
        {
            TextBlock word;
            return Button(icon, text, accent, tip, click, out word);
        }

        public static GlassButton Button(string icon, string text, bool accent, string tip, Action click, out TextBlock word)
        {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.VerticalAlignment = VerticalAlignment.Center;
            row.Margin = new Thickness(14, 0, 15, 0);
            Icon glyph = Look.Glyph(icon, 13.5, accent ? Look.Fg : Look.Fg2);
            glyph.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(glyph);
            word = Look.Label(text, 13, accent ? FontWeight.SemiBold : FontWeight.Normal, Look.Fg);
            word.Margin = new Thickness(0, 0, 0, 1);
            row.Children.Add(word);
            var b = new GlassButton(row, double.NaN, 32, accent ? ButtonLook.Accent : ButtonLook.Bead);
            b.Margin = new Thickness(8, 0, 0, 0);
            if (tip != null) b.ToolTipText = tip;
            if (click != null) b.Click += click;
            return b;
        }

        // A clickable row: an instruction to send, or "Something else...".
        public static Border ActionRow(string icon, string text, int maxLines, string tip, Action click)
        {
            var fill = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = fill;
            row.Padding = new Thickness(10, 7, 12, 8);
            row.Margin = new Thickness(0, 0, 0, 4);
            row.Cursor = Look.Hand;
            ToolTip.SetTip(row, tip);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(24, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Icon glyph = Look.Glyph(icon, 13, Look.Accent);
            glyph.HorizontalAlignment = HorizontalAlignment.Left;
            glyph.VerticalAlignment = VerticalAlignment.Top;
            glyph.Margin = new Thickness(1, 2, 0, 0);
            g.Children.Add(glyph);
            TextBlock t = Text(text, 13, FontWeight.Normal, Look.Fg);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            row.Child = g;

            row.PointerEntered += delegate { Anim.Tint(fill, Color.FromArgb(44, 255, 255, 255), 120); };
            row.PointerExited += delegate { Anim.Tint(fill, Color.FromArgb(18, 255, 255, 255), 180); };
            row.PointerPressed += (s, e) => { e.Handled = true; };
            row.PointerReleased += (s, e) =>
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
            row.Cursor = Look.Hand;
            ToolTip.SetTip(row, "Tick to send this with any others you tick");

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(24, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var square = new Border();
            square.Width = 16;
            square.Height = 16;
            square.CornerRadius = new CornerRadius(5);
            square.BorderThickness = new Thickness(1);
            square.HorizontalAlignment = HorizontalAlignment.Left;
            square.VerticalAlignment = VerticalAlignment.Top;
            square.Margin = new Thickness(0, 1, 0, 0);
            Icon check = Look.Glyph(Icons.Check, 11, Look.Fg);
            check.HorizontalAlignment = HorizontalAlignment.Center;
            check.VerticalAlignment = VerticalAlignment.Center;
            square.Child = check;
            g.Children.Add(square);
            TextBlock t = Text(option, 13, FontWeight.Normal, Look.Fg);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            row.Child = g;

            Action show = delegate
            {
                bool on = reply.Picked.Contains(option);
                square.Background = on ? Look.Accent : Look.Bead;
                square.BorderBrush = on ? Look.Accent : Look.Fg3;
                check.IsVisible = on;
            };
            show();

            row.PointerEntered += delegate { Anim.Tint(fill, Color.FromArgb(44, 255, 255, 255), 120); };
            row.PointerExited += delegate { Anim.Tint(fill, Color.FromArgb(18, 255, 255, 255), 180); };
            row.PointerPressed += (s, e) => { e.Handled = true; };
            row.PointerReleased += (s, e) =>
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
            GlassButton b = Button(Icons.Send, "Send", true, "Send the ticked options to Claude together", click, out word);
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
            row.Background = Look.Solid(8, 255, 255, 255);
            row.Padding = new Thickness(10, 7, 12, 8);
            row.Margin = new Thickness(0, 0, 0, 4);
            ToolTip.SetTip(row, "Sent to Claude " + (when.Date == DateTime.Today ? "at " : "") + History.TimeLabel(when));

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(24, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Icon glyph = Look.Glyph(Icons.Check, 13, Look.Fg3);
            glyph.HorizontalAlignment = HorizontalAlignment.Left;
            glyph.VerticalAlignment = VerticalAlignment.Top;
            glyph.Margin = new Thickness(1, 2, 0, 0);
            g.Children.Add(glyph);
            TextBlock t = Text(text, 13, FontWeight.Normal, Look.Fg3);
            MaxLines(t, maxLines);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            TextBlock sent = Text("Sent " + History.TimeLabel(when), 11.5, FontWeight.Normal, Look.Fg3);
            sent.TextWrapping = TextWrapping.NoWrap;
            sent.VerticalAlignment = VerticalAlignment.Top;
            sent.Margin = new Thickness(10, 1, 0, 0);
            Grid.SetColumn(sent, 2);
            g.Children.Add(sent);
            row.Child = g;
            return row;
        }

        public static Control Pill(string text, Color color)
        {
            var pill = new Border();
            pill.CornerRadius = new CornerRadius(6);
            pill.Background = Palette.Of(color, 40);
            pill.BorderBrush = Palette.Of(color, 110);
            pill.BorderThickness = new Thickness(1);
            pill.Padding = new Thickness(7, 1, 7, 2);
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            pill.Child = Look.Label(text, 10.5, FontWeight.SemiBold, Palette.Of(color, 255));
            return pill;
        }

        public static Control Bullet(string mark, TextBlock text, double indent)
        {
            var g = new Grid();
            g.Margin = new Thickness(indent, 0, 0, 5);
            g.ColumnDefinitions.Add(new ColumnDefinition(mark.Length > 1 ? 24 : 16, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            TextBlock m = Text(mark, text.FontSize, FontWeight.Normal, Look.Fg3);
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
            TextBlock t = Markdown.Inline(aside.Success ? text.Substring(0, aside.Index) : text, size, Look.Fg);
            if (aside.Success)
            {
                var r = new Run("  " + aside.Groups[1].Value);
                r.Foreground = Look.Fg3;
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
                none.Foreground = Look.Fg3;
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
                var minus = new Run("−" + removed);
                minus.Foreground = Palette.Of(Palette.Red, 255);
                into.Inlines.Add(minus);
            }
            if (unit.Length > 0)
            {
                var u = new Run(unit);
                u.Foreground = Look.Fg3;
                into.Inlines.Add(u);
            }
        }

        // Each file's edits and words added and cut, with a git-style bar.
        public static Control DiffStat(List<FileEdit> edits)
        {
            var files = new List<string>();
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            var added = new Dictionary<string, int>(StringComparer.Ordinal);
            var removed = new Dictionary<string, int>(StringComparer.Ordinal);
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
                row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                row.ColumnDefinitions.Add(new ColumnDefinition(96, GridUnitType.Pixel));
                row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                row.Children.Add(Look.Label(f, 13, FontWeight.Normal, Look.Fg));
                TextBlock n = Look.Label(count[f] + (count[f] == 1 ? " edit" : " edits"), 12, FontWeight.Normal, Look.Fg3);
                n.Margin = new Thickness(10, 0, 12, 0);
                Grid.SetColumn(n, 1);
                row.Children.Add(n);
                TextBlock stat = Text("", 12, FontWeight.Normal, Look.Fg3);
                stat.TextAlignment = TextAlignment.Right;
                stat.VerticalAlignment = VerticalAlignment.Center;
                AddWordStat(stat, added[f], removed[f], "");
                Grid.SetColumn(stat, 2);
                row.Children.Add(stat);
                Control bar = Blocks(added[f], removed[f]);
                bar.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(bar, 3);
                row.Children.Add(bar);
                stack.Children.Add(row);
            }
            return stack;
        }

        private static Control Blocks(int added, int removed)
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
                             : Look.Solid(40, 255, 255, 255);
                row.Children.Add(b);
            }
            return row;
        }

        // A block of text with a coloured bar down its left side.
        public static Control Strip(Color color, Control content)
        {
            var g = new Grid();
            g.Margin = new Thickness(0, 9, 0, 0);
            g.ColumnDefinitions.Add(new ColumnDefinition(3, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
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
            TextBlock t = Text("", 13.5, FontWeight.Normal, Look.Fg2);
            t.LineHeight = 20;
            bool any = false, tall = false;
            foreach (DiffPiece p in WordDiff.Shorten(pieces, 110))
            {
                if (p.Kind == DiffKind.Same)
                {
                    tall |= AddDiffText(t, p.Text, Look.Fg2, null, false, maths);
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
                none.FontStyle = FontStyle.Italic;
                none.Foreground = Look.Fg3;
                t.Inlines.Add(none);
            }
            // A line holding a tall formula (a fraction, say) grows to fit it.
            if (tall) t.LineHeight = double.NaN;
            return t;
        }

        // Adds one piece of a diff, with its formulas typeset if 'maths' is
        // set. True if a formula is too tall for an ordinary line.
        private static bool AddDiffText(TextBlock t, string text, IBrush fg, IBrush bg, bool strike, bool maths)
        {
            bool tall = false;
            int at = 0;
            if (maths && (text.IndexOf('$') >= 0 || text.IndexOf('\\') >= 0))
            {
                double size = t.FontSize;
                double above, below;
                TextMetrics.Of(t.FontFamily, size, out above, out below);
                foreach (Match m in TexSpans.Rx.Matches(text))
                {
                    if (!TexSpans.IsMaths(m)) continue;
                    MathView formula = TexSpans.Typeset(m, size, fg);
                    if (formula == null) continue; // shown as written
                    AddLines(t, Unescape(text.Substring(at, m.Index - at)), fg, bg, strike);
                    if (bg != null || strike) formula.Mark(bg, strike ? fg : null, above, below, size);
                    Control shown = formula;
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

        private static Control Fit(MathView formula, double width)
        {
            formula.Measure(Size.Infinity);
            double w = formula.DesiredSize.Width;
            if (w <= width) return formula;
            double scale = width / w;
            var fit = new LayoutTransformControl();
            fit.LayoutTransform = new ScaleTransform(scale, scale);
            fit.Child = formula;
            TextBlock.SetBaselineOffset(fit, formula.Ascent * scale);
            return fit;
        }

        private static void AddLines(TextBlock t, string text, IBrush fg, IBrush bg, bool strike)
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
            TextBlock t = Text("", 12.5, FontWeight.Normal, Palette.AddedText);
            var code = new Run(sb.ToString());
            code.FontFamily = Look.MonoFont;
            t.Inlines.Add(code);
            if (lines.Length > maxLines)
            {
                t.Inlines.Add(new LineBreak());
                var more = new Run("… " + (lines.Length - maxLines) + " more lines");
                more.Foreground = Look.Fg3;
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
                line = Regex.Replace(line, @"^(#+|[-*•]|\d+[.)])\s+", "");
                line = line.Replace("**", "").Replace("__", "").Replace("`", "");
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(line);
            }
            return sb.ToString();
        }
    }

    // How far a font's letters reach above and below the baseline.
    internal static class TextMetrics
    {
        public static void Of(FontFamily family, double size, out double above, out double below)
        {
            above = 0.93 * size;
            below = 0.24 * size;
            try
            {
                GlyphTypeface face;
                if (FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out face))
                {
                    FontMetrics m = face.Metrics;
                    if (m.DesignEmHeight > 0)
                    {
                        above = -m.Ascent * size / m.DesignEmHeight;
                        below = m.Descent * size / m.DesignEmHeight;
                    }
                }
            }
            catch (Exception)
            {
            }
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
            Background = Look.Well;
            BorderBrush = Look.Divider;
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
                item.Cursor = Look.Hand;
                item.Background = Brushes.Transparent;
                item.BorderThickness = new Thickness(1);
                item.BorderBrush = Brushes.Transparent;
                TextBlock word = Look.Label(labels[i], 12.5, FontWeight.SemiBold, Look.Fg2);
                item.Child = word;
                item.PointerPressed += (s, e) => { e.Handled = true; };
                item.PointerReleased += (s, e) =>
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
                items[i].Background = on ? Look.Solid(40, 255, 255, 255) : Brushes.Transparent;
                items[i].BorderBrush = on ? Look.BeadRim() : Brushes.Transparent;
                words[i].Foreground = on ? Look.Fg : Look.Fg2;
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
        private static readonly Regex BulletRx = new Regex(@"^(\s*)[-*•]\s+(.*)$");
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

        public static Control Render(string text, double size)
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
                    TextBlock h = Inline(m.Groups[2].Value, size + 1, Look.Fg);
                    h.FontWeight = FontWeight.SemiBold;
                    h.Margin = new Thickness(0, stack.Children.Count > 0 ? 6 : 0, 0, 6);
                    stack.Children.Add(h);
                }
                else if ((m = BulletRx.Match(line)).Success)
                {
                    Flush(stack, para, size);
                    stack.Children.Add(Views.Bullet("•", Inline(m.Groups[2].Value, size, Look.Fg), Indent(m.Groups[1].Value)));
                }
                else if ((m = NumberedRx.Match(line)).Success)
                {
                    Flush(stack, para, size);
                    stack.Children.Add(Views.Bullet(m.Groups[2].Value + ".", Inline(m.Groups[3].Value, size, Look.Fg), Indent(m.Groups[1].Value)));
                }
                else if (trimmed.StartsWith(">"))
                {
                    Flush(stack, para, size);
                    TextBlock q = Inline(trimmed.TrimStart('>').Trim(), size, Look.Fg2);
                    q.FontStyle = FontStyle.Italic;
                    Control strip = Views.Strip(Look.AccentLight, q);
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
                Control last = stack.Children[stack.Children.Count - 1];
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

        private static Control DisplayBlock(string tex, double size)
        {
            Control maths = TexMath.Display(tex, size, Look.Fg);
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

        private static Control TableBlock(MarkdownTable table, double size)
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
            TextBlock t = Inline(para.ToString(), size, Look.Fg);
            t.Margin = new Thickness(0, 0, 0, 9);
            stack.Children.Add(t);
            para.Clear();
        }

        // A block of code, with a button in its top right corner that shows
        // while the mouse is over the block and copies just this block.
        private static Control CodeBlock(string code)
        {
            var box = new Border();
            box.CornerRadius = new CornerRadius(10);
            box.Background = Palette.Card;
            box.BorderBrush = Palette.CardEdge;
            box.BorderThickness = new Thickness(1);
            box.Padding = new Thickness(12, 8, 12, 9);
            TextBlock t = Views.Text(code, 12.5, FontWeight.Normal, Look.Fg);
            t.FontFamily = Look.MonoFont;
            box.Child = t;

            Icon copyIcon = Look.Glyph(Icons.Copy, 13, Look.Fg2);
            Icon doneIcon = Look.Glyph(Icons.Check, 13, Palette.Of(Palette.Green, 255));
            doneIcon.IsVisible = false;
            var icons = new Grid();
            icons.Children.Add(copyIcon);
            icons.Children.Add(doneIcon);
            var copy = new GlassButton(icons, 28, 28, ButtonLook.Bead);
            copy.ToolTipText = "Copy this block";
            // Nearly opaque behind the glass, so code under the button doesn't show through.
            var corner = new Border();
            corner.CornerRadius = new CornerRadius(14);
            corner.Background = Look.Smoked;
            corner.HorizontalAlignment = HorizontalAlignment.Right;
            corner.VerticalAlignment = VerticalAlignment.Top;
            corner.Margin = new Thickness(0, 5, 5, 0);
            corner.Opacity = 0;
            corner.Child = copy;

            DispatcherTimer reset = null;
            copy.Click += async delegate
            {
                try
                {
                    IClipboard clipboard = TopLevel.GetTopLevel(copy)?.Clipboard;
                    if (clipboard == null) return;
                    await clipboard.SetTextAsync(code);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    return;
                }
                copyIcon.IsVisible = false;
                doneIcon.IsVisible = true;
                if (reset != null) reset.Stop();
                reset = new DispatcherTimer();
                reset.Interval = TimeSpan.FromSeconds(1.6);
                reset.Tick += delegate
                {
                    reset.Stop();
                    copyIcon.IsVisible = true;
                    doneIcon.IsVisible = false;
                };
                reset.Start();
            };

            var block = new Grid();
            block.Margin = new Thickness(0, 0, 0, 9);
            block.Children.Add(box);
            block.Children.Add(corner);
            block.PointerEntered += delegate { Anim.Opacity(corner, 1, 140, Anim.EaseOut); };
            block.PointerExited += delegate { Anim.Opacity(corner, 0, 220, Anim.EaseOut); };
            return block;
        }

        public static TextBlock Inline(string text, double size, IBrush brush)
        {
            TextBlock t = Views.Text("", size, FontWeight.Normal, brush);
            t.LineHeight = Math.Round(size * 1.45);
            // A line holding a tall formula (a fraction, say) grows to fit it.
            if (AddInlines(t.Inlines, text ?? "", size, brush, false, false)) t.LineHeight = double.NaN;
            return t;
        }

        // Adds text with its formatting and maths; true if there was maths.
        private static bool AddInlines(InlineCollection into, string text, double size, IBrush brush, bool bold, bool italic)
        {
            bool maths = false;
            int at = 0;
            foreach (Match m in InlineRx.Matches(text))
            {
                if (m.Index > at) into.Add(Plain(text.Substring(at, m.Index - at), bold, italic));
                if (m.Groups["code"].Success)
                {
                    var r = new Run(m.Groups["code"].Value);
                    r.FontFamily = Look.MonoFont;
                    r.FontSize = size - 1;
                    r.Background = Palette.CodeBack;
                    into.Add(r);
                }
                else if (m.Groups["display"].Success || m.Groups["maths"].Success || m.Groups["bare"].Success)
                {
                    bool display = m.Groups["display"].Success;
                    string tex = display ? m.Groups["display"].Value
                               : m.Groups["maths"].Success ? m.Groups["maths"].Value : m.Groups["bare"].Value;
                    Control formula = display ? TexMath.Display(tex, size, brush) : TexMath.Inline(tex, size, brush);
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
                    r.Foreground = Palette.Link;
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
                r.FontWeight = FontWeight.SemiBold;
                r.Foreground = Look.Fg;
            }
            if (italic) r.FontStyle = FontStyle.Italic;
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
                    TextBlock t = Markdown.Inline(table.Rows[r][c], size, Look.Fg);
                    if (r == 0) t.FontWeight = FontWeight.SemiBold;
                    t.TextAlignment = table.Aligns[c] == ColumnAlign.Right ? TextAlignment.Right
                                    : table.Aligns[c] == ColumnAlign.Centre ? TextAlignment.Center : TextAlignment.Left;
                    least[c] = Math.Max(least[c], LeastWidth(t) + 2 * PadX);
                    var cell = new Border();
                    cell.Padding = new Thickness(PadX, 5, PadX, 6);
                    cell.BorderBrush = r == 1 ? Look.Solid(70, 255, 255, 255) : Palette.CardEdge;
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
                        TextBlock w = Views.Text(word, run.FontSize, FontWeight.SemiBold, Look.Fg);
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
            RenderTransformOrigin = RelativePoint.TopLeft;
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
