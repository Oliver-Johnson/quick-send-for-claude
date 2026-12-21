// ---------------------------------------------------------------------------
// The floating box: a folder chip, History, the text field, a "New session"
// switch, Reply and Send, and a status line. A port of the Windows
// QuickSendWindow.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    internal sealed class QuickSendWindow : Window
    {
        public event Action<Job> SendRequested;
        public event Action OpenReplyRequested;
        public event Action<Reply> OpenHistoryRequested;
        public event Action Shown;
        public event Action<string> FolderUsed;
        public event Action NextBoxRequested, AnotherBoxRequested, CloseBoxRequested;

        // Which of "Open another box" and "Close this box" the folder menu has.
        public Func<bool> CanOpenAnother, CanCloseBox;

        // What's running now and what's queued, for the History list.
        public Func<List<Job>> Pending;

        // Sizes in pixels at 100% scaling.
        private const double BoxW = 392, BoxH = 236, Radius = 22;
        private const double PadSide = GlassSheet.PadSide, PadTop = GlassSheet.PadTop, PadBottom = GlassSheet.PadBottom;
        private const double WinW = BoxW + 2 * PadSide, WinH = PadTop + BoxH + PadBottom;
        // Gap between the box and the edge of the screen in the corners.
        private const double EdgeGap = 20;
        // Room around the folder menu for its shadow.
        private const double MenuPad = 18;
        // How see-through Send is while there's nothing to send.
        private const double EmptySendOpacity = 0.55;

        // Gap between two boxes side by side.
        private const double BoxGap = 12;

        // Every box, so that they keep clear of each other.
        private static readonly List<QuickSendWindow> open = new List<QuickSendWindow>();

        // The window you were in before any of the boxes.
        private static IntPtr previousWindow;
        private static string previousHyprlandWindow; // on Hyprland, where X11 can't see Wayland apps

        private readonly AppState state;
        private readonly GlassSheet sheet;
        private Screen placedScreen;
        private Spot placedSpot; // where on that screen; Position only catches up once the window manager answers
        private bool dragging, hiding, shuttingDown;
        private int visibilityToken;

        private GlassButton folderChip, sendButton;
        private bool sendLooksEmpty = true;
        private TextBlock chipName, chipParent;
        private TextBox input;
        private TextBlock placeholder;
        private SolidColorBrush fieldEdge;
        private ToggleSwitch newSession;
        private Ellipse statusDot;
        private TextBlock statusText;
        private readonly Popup folderMenu = new Popup();
        private DateTime menuClosedAt;
        private Grid topRow;
        private GlassButton historyButton;
        private readonly Popup historyMenu = new Popup();
        private DateTime historyClosedAt;
        private readonly List<HistoryRow> historyRows = new List<HistoryRow>();
        private int historySelected = -1;

        // A message in the History list that can be opened.
        private sealed class HistoryRow
        {
            public Border Row;
            public SolidColorBrush Fill;
            public Reply Reply;
        }

        public QuickSendWindow(AppState state)
        {
            this.state = state;
            Title = "Quick Send";
            FloatingWindow.Setup(this, true);
            Width = WinW;
            Height = WinH;

            sheet = new GlassSheet(BuildContent(), BoxW, BoxH, Radius);
            sheet.Glass.PointerPressed += OnGlassPointerPressed;
            sheet.Root.Children.Add(folderMenu);
            sheet.Root.Children.Add(historyMenu);
            Content = sheet.Root;
            UpdateFolderChip();
            open.Add(this);

            folderMenu.IsLightDismissEnabled = true;
            folderMenu.PlacementTarget = folderChip;
            folderMenu.PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
                                                       PopupPositionerConstraintAdjustment.SlideY;
            folderMenu.Closed += delegate
            {
                menuClosedAt = DateTime.UtcNow;
                if (IsVisible && !hiding) FocusInput();
            };

            historyMenu.IsLightDismissEnabled = true;
            historyMenu.PlacementTarget = topRow;
            historyMenu.PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
                                                        PopupPositionerConstraintAdjustment.SlideY;
            historyMenu.Closed += delegate
            {
                historyClosedAt = DateTime.UtcNow;
                historyRows.Clear();
                historySelected = -1;
                if (IsVisible && !hiding) FocusInput();
            };

            AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
            // Closing from the window manager (Alt+F4) hides the box rather
            // than closing it for good.
            Closing += (s, e) =>
            {
                if (shuttingDown) return;
                e.Cancel = true;
                HideAndRestore();
            };
            // While you drag the box, keep track of where it is on its display.
            PositionChanged += delegate
            {
                if (dragging) RememberPlace();
            };
            PointerMoved += (s, e) => EndDrag(e);
            PointerEntered += (s, e) => EndDrag(e);
        }

        public void Shutdown()
        {
            shuttingDown = true;
            open.Remove(this);
            CloseFolderMenu();
            CloseHistoryMenu();
            Close();
        }

        // ---- building the glass -------------------------------------------

        private Control BuildContent()
        {
            var g = new Grid();
            g.Margin = new Thickness(16, 14, 16, 11);
            foreach (double h in new double[] { 32, 10, -1, 12, 34, 9, 18 })
            {
                g.RowDefinitions.Add(new RowDefinition(h < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(h)));
            }

            // Row 0: folder chip, History and hide button
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            top.ColumnDefinitions.Add(new ColumnDefinition(6, GridUnitType.Pixel));
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            top.ColumnDefinitions.Add(new ColumnDefinition(2, GridUnitType.Pixel));
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            folderChip = BuildFolderChip();
            top.Children.Add(folderChip);
            historyButton = new GlassButton(Look.Glyph(Icons.History, 15, Look.Fg2), 32, 32, ButtonLook.Plain);
            historyButton.ToolTipText = "History: what you've sent from this folder, and Claude's replies (Ctrl+H)";
            historyButton.Click += ToggleHistory;
            Grid.SetColumn(historyButton, 2);
            top.Children.Add(historyButton);
            var hide = new GlassButton(Look.Glyph(Icons.Close, 11, Look.Fg2), 32, 32, ButtonLook.Plain);
            hide.ToolTipText = "Hide (Esc)";
            hide.Click += HideAndRestore;
            Grid.SetColumn(hide, 4);
            top.Children.Add(hide);
            topRow = top;
            g.Children.Add(top);

            // Row 2: the text field
            Control field = BuildField();
            Grid.SetRow(field, 2);
            g.Children.Add(field);

            // Row 4: new-session switch, Reply and Send
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            bar.ColumnDefinitions.Add(new ColumnDefinition(8, GridUnitType.Pixel));
            bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            newSession = new ToggleSwitch("New session");
            newSession.HorizontalAlignment = HorizontalAlignment.Left;
            newSession.VerticalAlignment = VerticalAlignment.Center;
            newSession.Margin = new Thickness(2, 0, 0, 0);
            ToolTip.SetTip(newSession, "Send this one without --continue, so Claude starts with a fresh context.\n" +
                                       "Cheaper once a session has got long. Switches itself off after sending.");
            bar.Children.Add(newSession);

            var reply = new GlassButton(Look.IconText(Icons.Chat, "Reply", Look.Fg2, Look.Fg, false), 86, 34, ButtonLook.Bead);
            reply.ToolTipText = "Show Claude's last reply: its summary, the before and after of each edit, and the log.";
            reply.Click += delegate
            {
                Action handler = OpenReplyRequested;
                if (handler != null) handler();
            };
            Grid.SetColumn(reply, 1);
            bar.Children.Add(reply);

            sendButton = new GlassButton(Look.IconText(Icons.Send, "Send", Look.Fg, Look.Fg, true), 100, 34, ButtonLook.Accent);
            sendButton.ToolTipText = "Send (Enter)";
            sendButton.Click += SendNow;
            sendButton.Opacity = EmptySendOpacity; // lights up once there's something to send
            Grid.SetColumn(sendButton, 3);
            bar.Children.Add(sendButton);
            Grid.SetRow(bar, 4);
            g.Children.Add(bar);

            // Row 6: status line
            var status = new StackPanel();
            status.Orientation = Orientation.Horizontal;
            status.VerticalAlignment = VerticalAlignment.Center;
            status.Margin = new Thickness(4, 0, 0, 0);
            statusDot = new Ellipse();
            statusDot.Width = 6;
            statusDot.Height = 6;
            statusDot.Fill = Look.Fg3;
            statusDot.VerticalAlignment = VerticalAlignment.Center;
            statusDot.Margin = new Thickness(0, 1, 8, 0);
            statusText = Look.Label("Ready", 12, FontWeight.Normal, Look.Fg2);
            statusText.MaxWidth = BoxW - 60;
            status.Children.Add(statusDot);
            status.Children.Add(statusText);
            Grid.SetRow(status, 6);
            g.Children.Add(status);

            return g;
        }

        private GlassButton BuildFolderChip()
        {
            var content = new Grid();
            content.Margin = new Thickness(12, 0, 12, 0);
            content.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            content.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            content.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            content.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            Icon icon = Look.Glyph(Icons.Folder, 15, Look.Accent);
            content.Children.Add(icon);

            chipName = Look.Label("", 13, FontWeight.SemiBold, Look.Fg);
            chipName.Margin = new Thickness(9, 0, 0, 1);
            chipName.MaxWidth = 170;
            Grid.SetColumn(chipName, 1);
            content.Children.Add(chipName);

            chipParent = Look.Label("", 12, FontWeight.Normal, Look.Fg3);
            chipParent.Margin = new Thickness(8, 0, 8, 1);
            Grid.SetColumn(chipParent, 2);
            content.Children.Add(chipParent);

            Icon caret = Look.Glyph(Icons.Chevron, 11, Look.Fg2);
            caret.Margin = new Thickness(0, 1, 0, 0);
            Grid.SetColumn(caret, 3);
            content.Children.Add(caret);

            var chip = new GlassButton(content, double.NaN, 32, ButtonLook.Bead);
            chip.HorizontalAlignment = HorizontalAlignment.Stretch;
            chip.ToolTipText = "Folder Claude works in. Click to switch or choose another.";
            chip.Click += ShowFolderMenu;
            return chip;
        }

        private Control BuildField()
        {
            fieldEdge = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            var field = new Border();
            field.CornerRadius = new CornerRadius(14);
            field.Background = Look.Well;
            field.BorderBrush = fieldEdge;
            field.BorderThickness = new Thickness(1);
            field.Cursor = Look.IBeam;
            // A click in the field's padding goes to the text, not to dragging.
            field.PointerPressed += (s, e) =>
            {
                e.Handled = true;
                FocusInput();
            };

            var inner = new Grid();
            inner.Margin = new Thickness(12, 9, 12, 9);

            input = new TextBox();
            input.Classes.Add("bare");
            input.Background = Brushes.Transparent;
            input.BorderThickness = new Thickness(0);
            input.Padding = new Thickness(0);
            input.MinHeight = 0;
            input.Foreground = Look.Fg;
            input.CaretBrush = Look.Fg;
            input.SelectionBrush = new SolidColorBrush(Color.FromArgb(128, 217, 119, 87));
            input.SelectionForegroundBrush = Look.Fg;
            input.FontFamily = Look.TextFont;
            input.FontSize = 14;
            input.TextWrapping = TextWrapping.Wrap;
            input.AcceptsReturn = true;   // Shift+Enter; plain Enter sends (see OnInputKeyDown)
            input.AcceptsTab = false;
            input.VerticalContentAlignment = VerticalAlignment.Top;
            ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Hidden);
            input.TextChanged += delegate
            {
                string text = input.Text ?? "";
                bool empty = text.Trim().Length == 0;
                placeholder.IsVisible = text.Length == 0;
                if (sendButton != null && empty != sendLooksEmpty)
                {
                    sendLooksEmpty = empty;
                    Anim.Opacity(sendButton, empty ? EmptySendOpacity : 1, 180, Anim.EaseOut);
                }
            };
            input.GotFocus += delegate { Anim.Tint(fieldEdge, Color.FromArgb(200, 217, 119, 87), 160); };
            input.LostFocus += delegate { Anim.Tint(fieldEdge, Color.FromArgb(40, 255, 255, 255), 220); };
            input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);

            placeholder = new TextBlock();
            placeholder.IsHitTestVisible = false;
            placeholder.TextWrapping = TextWrapping.Wrap;
            placeholder.FontFamily = Look.TextFont;
            placeholder.Margin = new Thickness(1, 0, 0, 0);
            var hint = new Run("Tell Claude what to change");
            hint.FontSize = 14;
            hint.Foreground = Look.Fg3;
            var keys = new Run("Enter sends · Shift+Enter adds a line · Esc hides");
            keys.FontSize = 11.5;
            keys.Foreground = Look.Fg3;
            placeholder.Inlines.Add(hint);
            placeholder.Inlines.Add(new LineBreak());
            placeholder.Inlines.Add(keys);

            inner.Children.Add(placeholder);
            inner.Children.Add(input);
            field.Child = inner;
            return field;
        }

        private void FocusInput()
        {
            input.Focus();
            input.CaretIndex = (input.Text ?? "").Length;
            // Again once the window has the keyboard, which can come a moment
            // after it's shown.
            Dispatcher.UIThread.Post(delegate
            {
                if (!IsVisible || hiding) return;
                input.Focus();
            }, DispatcherPriority.Input);
        }

        // ---- showing, hiding and where the box goes -----------------------

        // Opens the box (or brings it forward) and puts the keyboard in it.
        public void ShowBox()
        {
            NotePrevious();
            Present(Desk.ActiveScreen(this, placedScreen), true);
        }

        // Remembers the window you're in, to give the keyboard back to.
        public static void NotePrevious()
        {
            IntPtr foreign = Desk.ForeignActiveWindow();
            if (foreign != IntPtr.Zero) previousWindow = foreign;
            if (Hyprland.IsRunning)
            {
                string address = Hyprland.ForeignActiveWindow();
                if (address != null) previousHyprlandWindow = address;
            }
        }

        // Shows the box on the given display, with the keyboard if asked to.
        public void Present(Screen screen, bool focus)
        {
            bool shown = IsVisible && !hiding;
            // Open on the display you're working on: the one with the window you
            // were in, or the mouse if there isn't one.
            if (!shown || !SameScreen(screen, placedScreen)) PlaceOn(screen);
            visibilityToken++;
            hiding = false;
            if (!IsVisible)
            {
                Opacity = 0;
                ShowActivated = focus;
                Show();
                PlaceOn(screen); // again, now that the window is mapped
            }
            if (focus)
            {
                Activate();
                Desk.Raise(this);
                FocusInput();
            }
            if (!shown)
            {
                sheet.PlayShow(this, 0.94);
                Action handler = Shown;
                if (handler != null) handler();
            }
        }

        // Opens the box to answer a reply from the given folder, switching to
        // that folder if another one is chosen.
        public void ShowFor(string folder)
        {
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder) && !Paths.SameFolder(folder, state.CurrentFolder))
            {
                UseFolder(folder);
            }
            ShowBox();
        }

        // Opens the box with the History list showing.
        public void ShowHistory()
        {
            ShowBox();
            int tries = 0;
            EventHandler open = null;
            var wait = new DispatcherTimer();
            wait.Interval = TimeSpan.FromMilliseconds(60);
            open = delegate
            {
                // Once the box is laid out, so the list knows how wide to be.
                if (topRow.Bounds.Width <= 0 && ++tries < 20) return;
                wait.Stop();
                wait.Tick -= open;
                if (IsVisible && !hiding && !historyMenu.IsOpen) OpenHistoryMenu();
            };
            wait.Tick += open;
            wait.Start();
        }

        // Puts text in the field, as if you'd typed it, to change and send.
        public void SetDraft(string text)
        {
            CloseHistoryMenu();
            input.Text = text ?? "";
            FocusInput();
        }

        public bool IsShowing
        {
            get { return IsVisible && !hiding; }
        }

        // Where the glass is on screen, in pixels, while the box is showing.
        public bool TryGetGlassRect(out PixelRect rect)
        {
            rect = default(PixelRect);
            if (!IsVisible || hiding) return false;
            double s = Scale();
            rect = new PixelRect(Position.X + Px(PadSide, s), Position.Y + Px(PadTop, s), Px(BoxW, s), Px(BoxH, s));
            return true;
        }

        public Screen PlacedScreen
        {
            get { return placedScreen; }
        }

        // Hides the box and gives the keyboard back to the window you were in.
        public void HideAndRestore()
        {
            HideBox(true);
        }

        public void HideBox(bool restore)
        {
            if (!IsVisible || hiding) return;
            CloseFolderMenu();
            CloseHistoryMenu();
            RememberPlace();
            state.Save();
            hiding = true;
            int token = ++visibilityToken;
            if (restore) GiveBackKeyboard();
            sheet.PlayHide(this, 110, delegate
            {
                if (token != visibilityToken) return; // shown again meanwhile
                Hide();
                hiding = false;
            });
        }

        public static void GiveBackKeyboard()
        {
            if (previousHyprlandWindow != null) Hyprland.Focus(previousHyprlandWindow);
            else Desk.Restore(previousWindow);
        }

        public void SaveState()
        {
            RememberPlace();
            state.Save();
        }

        private double Scale()
        {
            if (placedScreen != null) return placedScreen.Scaling;
            return DesktopScaling > 0 ? DesktopScaling : 1;
        }

        private static int Px(double dips, double scale)
        {
            return FloatingWindow.Px(dips, scale);
        }

        private static bool SameScreen(Screen a, Screen b)
        {
            return a != null && b != null && a.Bounds == b.Bounds;
        }

        // Puts the box on the given display, at the remembered spot.
        private void PlaceOn(Screen screen)
        {
            if (screen == null) return;
            double s = screen.Scaling;
            PixelRect work = screen.WorkingArea;
            int gap = Px(EdgeGap, s);
            int freeX = Math.Max(0, work.Width - Px(BoxW, s) - 2 * gap);
            int freeY = Math.Max(0, work.Height - Px(BoxH, s) - 2 * gap);
            // Boxes that sit side by side on a big display can overlap on a
            // smaller one, so keep clear of those already there.
            var taken = new List<Spot>();
            foreach (QuickSendWindow w in open)
            {
                if (w != this && w.IsShowing && SameScreen(w.placedScreen, screen)) taken.Add(w.placedSpot);
            }
            placedSpot = Spot.Nearest(new Spot(Math.Round(state.PlaceX * freeX), Math.Round(state.PlaceY * freeY)),
                taken, Px(BoxW + BoxGap, s), Px(BoxH + BoxGap, s), freeX, freeY);
            int boxX = work.X + gap + (int)placedSpot.X;
            int boxY = work.Y + gap + (int)placedSpot.Y;
            Position = new PixelPoint(boxX - Px(PadSide, s), boxY - Px(PadTop, s));
            placedScreen = screen;
        }

        // Gives this box a spot next to another one, clear of all the others.
        public void PlaceBeside(QuickSendWindow other)
        {
            Screen screen = Desk.ActiveScreen(other, other.placedScreen);
            if (other.IsShowing && other.placedScreen != null) screen = other.placedScreen;
            if (screen == null) return;
            double s = screen.Scaling;
            PixelRect work = screen.WorkingArea;
            int gap = Px(EdgeGap, s);
            double freeX = Math.Max(1, work.Width - Px(BoxW, s) - 2 * gap);
            double freeY = Math.Max(1, work.Height - Px(BoxH, s) - 2 * gap);
            var taken = new List<Spot>();
            foreach (QuickSendWindow w in open)
            {
                if (w != this) taken.Add(new Spot(w.state.PlaceX * freeX, w.state.PlaceY * freeY));
            }
            Spot spot = Spot.Beside(new Spot(other.state.PlaceX * freeX, other.state.PlaceY * freeY), taken,
                Px(BoxW + BoxGap, s), Px(BoxH + BoxGap, s), freeX, freeY);
            state.PlaceX = AppState.Clamp01(spot.X / freeX);
            state.PlaceY = AppState.Clamp01(spot.Y / freeY);
        }

        // Remembers where the box is on its display, as fractions, so it goes
        // to the same spot on whichever display it opens on next.
        private void RememberPlace()
        {
            if (!IsVisible || Screens == null) return;
            double s = Scale();
            var centre = new PixelPoint(Position.X + Px(WinW / 2, s), Position.Y + Px(PadTop + BoxH / 2, s));
            Screen screen = Screens.ScreenFromPoint(centre) ?? placedScreen;
            if (screen == null) return;
            s = screen.Scaling;
            PixelRect work = screen.WorkingArea;
            int gap = Px(EdgeGap, s);
            int freeX = work.Width - Px(BoxW, s) - 2 * gap;
            int freeY = work.Height - Px(BoxH, s) - 2 * gap;
            int boxX = Position.X + Px(PadSide, s);
            int boxY = Position.Y + Px(PadTop, s);
            state.PlaceX = freeX > 0 ? AppState.Clamp01((boxX - work.X - gap) / (double)freeX) : 0.5;
            state.PlaceY = freeY > 0 ? AppState.Clamp01((boxY - work.Y - gap) / (double)freeY) : 0.5;
            placedScreen = screen;
            placedSpot = new Spot(boxX - work.X - gap, boxY - work.Y - gap);
        }

        private void OnGlassPointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            CloseFolderMenu();
            CloseHistoryMenu();
            dragging = true;
            BeginMoveDrag(e);
        }

        // The window manager moves the box while you drag it and tells us
        // nothing when you let go; the next pointer event without a button
        // held means the drag is over.
        private void EndDrag(PointerEventArgs e)
        {
            if (!dragging) return;
            PointerPointProperties p = e.GetCurrentPoint(this).Properties;
            if (p.IsLeftButtonPressed) return;
            dragging = false;
            RememberPlace();
            state.Save();
            FocusInput();
        }

        // ---- keys and sending ---------------------------------------------

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (historyMenu.IsOpen) CloseHistoryMenu();
                else if (folderMenu.IsOpen) CloseFolderMenu();
                else HideAndRestore();
                return;
            }
            if (e.Key == Key.H && (e.KeyModifiers & KeyModifiers.Control) != 0)
            {
                e.Handled = true;
                if (historyMenu.IsOpen) CloseHistoryMenu();
                else OpenHistoryMenu();
                return;
            }
            if (e.Key == Key.Tab && (e.KeyModifiers & KeyModifiers.Control) != 0)
            {
                e.Handled = true;
                CloseFolderMenu();
                CloseHistoryMenu();
                if (NextBoxRequested != null) NextBoxRequested();
                return;
            }
            // While the History list is open, the arrows and Enter work in it.
            if (!historyMenu.IsOpen || historyRows.Count == 0) return;
            switch (e.Key)
            {
                case Key.Down: SelectHistory(historySelected + 1); break;
                case Key.Up: SelectHistory(historySelected - 1); break;
                case Key.PageDown: SelectHistory(historySelected + 5); break;
                case Key.PageUp: SelectHistory(historySelected - 5); break;
                case Key.Home: SelectHistory(0); break;
                case Key.End: SelectHistory(historyRows.Count - 1); break;
                case Key.Enter:
                    if (historySelected >= 0) OpenFromHistory(historyRows[historySelected].Reply);
                    break;
                default: return;
            }
            e.Handled = true;
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if ((e.Key == Key.Enter || e.Key == Key.Return) && (e.KeyModifiers & KeyModifiers.Shift) == 0)
            {
                e.Handled = true;
                SendNow();
            }
        }

        private void SendNow()
        {
            string text = (input.Text ?? "").Trim();
            if (text.Length == 0)
            {
                FocusInput();
                return;
            }
            string folder = state.CurrentFolder;
            if (folder == null || !Directory.Exists(folder))
            {
                SetStatus(folder == null ? "Choose a folder first." : "That folder no longer exists. Choose another.", false, true);
                ShowFolderMenu();
                return;
            }

            var job = new Job();
            job.Folder = folder;
            job.Text = text;
            job.Continue = !newSession.IsOn;
            newSession.IsOn = false;
            input.Text = "";

            Action<Job> handler = SendRequested;
            if (handler != null) handler(job);

            if (Settings.HideAfterSend)
            {
                HideAndRestore();
            }
            else
            {
                FocusInput();
            }
        }

        public void SetStatus(string text, bool busy, bool error)
        {
            statusText.Text = text;
            statusText.Foreground = error ? Look.ErrorText : busy ? Look.Fg : Look.Fg2;
            statusDot.Fill = error ? Look.ErrorText : busy ? Look.Accent : Look.Fg3;
            if (busy) Anim.Pulse(statusDot, 0.25, 750);
            else Anim.StopPulse(statusDot);
        }

        // ---- folders ------------------------------------------------------

        private void UpdateFolderChip()
        {
            string folder = state.CurrentFolder;
            if (string.IsNullOrEmpty(folder))
            {
                chipName.Text = "Choose a folder";
                chipName.Foreground = Look.Fg2;
                chipParent.Text = "";
            }
            else
            {
                chipName.Text = Paths.FolderName(folder);
                chipName.Foreground = Look.Fg;
                chipParent.Text = Paths.ShortParent(folder, 2);
            }
        }

        private void ShowFolderMenu()
        {
            if (state.Recent.Count == 0)
            {
                BrowseForFolder();
                return;
            }
            // The click that closed the menu also lands on the chip: don't reopen.
            if (folderMenu.IsOpen || (DateTime.UtcNow - menuClosedAt).TotalMilliseconds < 250) return;
            CloseHistoryMenu();

            double width = folderChip.Bounds.Width;
            Control content = BuildFolderMenu(width);
            content.Measure(new Size(width + 2 * MenuPad, double.PositiveInfinity));
            double height = content.DesiredSize.Height;

            // Below the chip if there's room on this display, otherwise above it.
            bool below = true;
            Screen screen = Screens != null ? Screens.ScreenFromWindow(this) ?? placedScreen : placedScreen;
            PixelPoint? chipBottom = folderChip.PointToScreen(new Point(0, folderChip.Bounds.Height));
            if (screen != null && chipBottom.HasValue)
            {
                below = chipBottom.Value.Y + (height - MenuPad) * screen.Scaling < screen.WorkingArea.Bottom;
            }

            // The menu is as wide as the chip plus its shadow room, centred on
            // it, so its glass lines up with the chip's edges.
            folderMenu.Placement = below ? PlacementMode.Bottom : PlacementMode.Top;
            folderMenu.HorizontalOffset = 0;
            folderMenu.VerticalOffset = below ? 2 : MenuPad + 8 - 6;
            folderMenu.Child = content;
            folderMenu.IsOpen = true;
        }

        private void CloseFolderMenu()
        {
            if (folderMenu.IsOpen) folderMenu.IsOpen = false;
        }

        // A small sheet of the same glass as the box, for a menu: as wide as
        // width, plus room for its shadow. On X11 the room for the shadow
        // takes clicks too, and above the box it covers part of the top row,
        // so a click there closes the menu (as a click on the button that
        // opened it would).
        private static Control MenuGlass(Control content, double width, Action dismiss)
        {
            var outer = new Grid();
            outer.Width = width + 2 * MenuPad;
            outer.Background = Brushes.Transparent;
            outer.PointerPressed += (s, e) =>
            {
                if (e.Source != outer) return;
                e.Handled = true;
                dismiss();
            };

            var panel = new Grid();
            panel.Margin = new Thickness(MenuPad, 4, MenuPad, MenuPad + 8);

            var shadow = new Border();
            shadow.CornerRadius = new CornerRadius(16);
            shadow.Margin = new Thickness(2);
            shadow.Background = Brushes.Black;
            shadow.BoxShadow = Look.Shadow(8, 26, Colors.Black, 0.45);
            panel.Children.Add(shadow);

            var face = new Border();
            face.CornerRadius = new CornerRadius(16);
            face.Background = Look.Smoked;
            var sheen = new Border();
            sheen.CornerRadius = new CornerRadius(16);
            sheen.Background = Look.Sheen();
            var rim = new Border();
            rim.CornerRadius = new CornerRadius(16);
            rim.BorderThickness = new Thickness(1);
            rim.BorderBrush = Look.OuterRim();
            face.Child = sheen;
            sheen.Child = rim;
            rim.Child = content;

            panel.Children.Add(face);
            outer.Children.Add(panel);
            return outer;
        }

        // Listing recent folders.
        private Control BuildFolderMenu(double width)
        {
            var list = new StackPanel();
            list.Margin = new Thickness(5);
            foreach (string recent in state.Recent)
            {
                string folder = recent;
                bool current = Paths.SameFolder(folder, state.CurrentFolder);
                list.Children.Add(MenuRow(current ? Icons.Check : null, Look.Accent,
                    Paths.FolderName(folder), Paths.ShortParent(folder, 3), delegate { UseFolder(folder); }));
            }
            var divider = new Border();
            divider.Height = 1;
            divider.Background = Look.Divider;
            divider.Margin = new Thickness(10, 4, 10, 4);
            list.Children.Add(divider);
            list.Children.Add(MenuRow(Icons.FolderOpen, Look.Fg2, "Choose another folder…", null, BrowseForFolder));
            if (CanOpenAnother != null && CanOpenAnother())
            {
                list.Children.Add(MenuRow(Icons.NewBox, Look.Fg2, "Open another box",
                    "To work in two folders at once", delegate { AnotherBoxRequested(); }));
            }
            if (CanCloseBox != null && CanCloseBox())
            {
                list.Children.Add(MenuRow(Icons.Close, Look.Fg2, "Close this box", null, delegate { CloseBoxRequested(); }));
            }
            return MenuGlass(list, width, CloseFolderMenu);
        }

        private Border MenuRow(string icon, IBrush iconBrush, string title, string detail, Action action)
        {
            var hover = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = hover;
            row.Padding = new Thickness(8, 6, 12, 7);
            row.Cursor = Look.Hand;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(26, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            if (icon != null)
            {
                Icon glyph = Look.Glyph(icon, 13, iconBrush);
                glyph.HorizontalAlignment = HorizontalAlignment.Left;
                glyph.Margin = new Thickness(2, 0, 0, 0);
                g.Children.Add(glyph);
            }

            var text = new StackPanel();
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Children.Add(Look.Label(title, 13, FontWeight.SemiBold, Look.Fg));
            if (!string.IsNullOrEmpty(detail))
            {
                TextBlock sub = Look.Label(detail, 11.5, FontWeight.Normal, Look.Fg3);
                sub.Margin = new Thickness(0, 1, 0, 0);
                text.Children.Add(sub);
            }
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            row.Child = g;

            row.PointerEntered += delegate { Anim.Tint(hover, Color.FromArgb(32, 255, 255, 255), 120); };
            row.PointerExited += delegate { Anim.Tint(hover, Color.FromArgb(0, 255, 255, 255), 180); };
            row.PointerPressed += (s, e) => { e.Handled = true; };
            row.PointerReleased += (s, e) =>
            {
                e.Handled = true;
                CloseFolderMenu();
                Dispatcher.UIThread.Post(action);
            };
            return row;
        }

        private async void BrowseForFolder()
        {
            string start = state.CurrentFolder;
            if (start == null || !Directory.Exists(start))
            {
                start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!Directory.Exists(start)) start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            string chosen = null;
            try
            {
                var options = new FolderPickerOpenOptions();
                options.Title = "Choose the folder with your document";
                options.AllowMultiple = false;
                options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start);
                // The dialog belongs to the box, but some window managers still
                // keep an always-on-top window above it.
                Topmost = false;
                IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(options);
                if (picked != null && picked.Count > 0) chosen = picked[0].TryGetLocalPath();
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                SetStatus("Couldn't open the folder chooser.", false, true);
            }
            finally
            {
                Topmost = true;
            }
            if (chosen != null && Directory.Exists(chosen)) UseFolder(chosen);
            if (IsVisible && !hiding)
            {
                Activate();
                FocusInput();
            }
        }

        private void UseFolder(string folder)
        {
            CloseHistoryMenu();
            state.UseFolder(folder);
            if (FolderUsed != null) FolderUsed(folder);
            UpdateFolderChip();
            SetStatus("Folder: " + folder, false, false);
            if (IsVisible) FocusInput();
        }
        // ---- History ------------------------------------------------------

        private void ToggleHistory()
        {
            // The click that closed the list also lands on the button: don't reopen.
            if (historyMenu.IsOpen || (DateTime.UtcNow - historyClosedAt).TotalMilliseconds < 250)
            {
                CloseHistoryMenu();
                return;
            }
            OpenHistoryMenu();
        }

        // The current folder's messages, newest first, under the top row.
        private void OpenHistoryMenu()
        {
            if (historyMenu.IsOpen) return;
            CloseFolderMenu();
            double width = topRow.Bounds.Width;
            if (width <= 0) return;
            Control content = BuildHistoryMenu(width);
            content.Measure(new Size(width + 2 * MenuPad, double.PositiveInfinity));
            double height = content.DesiredSize.Height;

            // Below the top row if there's room on this display, otherwise above it.
            bool below = true;
            Screen screen = Screens != null ? Screens.ScreenFromWindow(this) ?? placedScreen : placedScreen;
            PixelPoint? rowBottom = topRow.PointToScreen(new Point(0, topRow.Bounds.Height));
            if (screen != null && rowBottom.HasValue)
            {
                below = rowBottom.Value.Y + (height - MenuPad) * screen.Scaling < screen.WorkingArea.Bottom;
            }
            historyMenu.Placement = below ? PlacementMode.Bottom : PlacementMode.Top;
            historyMenu.HorizontalOffset = 0;
            historyMenu.VerticalOffset = below ? 2 : MenuPad + 8 - 6;
            historyMenu.Child = content;
            historyMenu.IsOpen = true;
            if (historyRows.Count > 0) SelectHistory(0);
        }

        private void CloseHistoryMenu()
        {
            if (historyMenu.IsOpen) historyMenu.IsOpen = false;
        }

        private Control BuildHistoryMenu(double width)
        {
            historyRows.Clear();
            historySelected = -1;
            string folder = state.CurrentFolder;
            var stack = new StackPanel();
            stack.Margin = new Thickness(5);

            var rows = new StackPanel();
            List<Reply> replies = string.IsNullOrEmpty(folder) ? new List<Reply>() : History.For(folder, History.MaxShown);
            int total = string.IsNullOrEmpty(folder) ? 0 : History.Count(folder);

            // What's still to come, newest first: the queue, then what's running.
            List<Job> pending = Pending != null ? Pending() : new List<Job>();
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                if (Paths.SameFolder(pending[i].Folder, folder)) rows.Children.Add(PendingRow(pending[i]));
            }
            foreach (Reply r in replies) rows.Children.Add(HistoryRowFor(r));

            var caption = new Grid();
            caption.Margin = new Thickness(10, 5, 10, 5);
            caption.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            caption.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            TextBlock title = Views.Caption(string.IsNullOrEmpty(folder) ? "HISTORY"
                : "HISTORY \u00B7 " + Paths.FolderName(folder).ToUpperInvariant());
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.Children.Add(title);
            if (total > 0)
            {
                TextBlock count = Views.Caption(total == 1 ? "1 MESSAGE"
                    : total > replies.Count ? "LATEST " + replies.Count + " OF " + total
                    : total + " MESSAGES");
                count.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(count, 1);
                caption.Children.Add(count);
            }
            stack.Children.Add(caption);

            if (rows.Children.Count == 0)
            {
                TextBlock none = Views.Text(string.IsNullOrEmpty(folder) ? "Choose a folder first."
                    : "Nothing sent from " + Paths.FolderName(folder) + " yet.", 13, FontWeight.Normal, Look.Fg3);
                none.Margin = new Thickness(10, 4, 10, 10);
                stack.Children.Add(none);
            }
            else
            {
                // As tall as the rows, up to about six of them. Set outright, as
                // a scroller that isn't on screen yet measures as nothing, and
                // the list needs its height to choose above or below the box.
                rows.Measure(new Size(width - 10, double.PositiveInfinity));
                var scroller = new ScrollViewer();
                scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                scroller.Height = Math.Min(380, Math.Ceiling(rows.DesiredSize.Height));
                scroller.Content = rows;
                stack.Children.Add(scroller);
            }
            return MenuGlass(stack, width, CloseHistoryMenu);
        }

        // A message: its status, what you sent, Claude's headline, and when.
        private Border HistoryRowFor(Reply r)
        {
            var fill = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = fill;
            row.Padding = new Thickness(8, 7, 12, 8);
            row.Cursor = Look.Hand;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Control badge = Views.StatusBadge(r, 18);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            badge.Margin = new Thickness(0, 1, 0, 0);
            g.Children.Add(badge);

            var text = new StackPanel();
            string sent = OneLine(r.Instruction);
            TextBlock you = Views.Text(sent.Length > 0 ? sent : "(no instruction recorded)", 13, FontWeight.SemiBold,
                sent.Length > 0 ? Look.Fg : Look.Fg3);
            Views.MaxLines(you, 2);
            text.Children.Add(you);
            TextBlock head = Views.Text(OneLine(r.Headline), 12, FontWeight.Normal, Look.Fg2);
            Views.MaxLines(head, 1);
            head.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(head);
            TextBlock meta = Views.Text(History.ListMeta(r), 11.5, FontWeight.Normal, Look.Fg3);
            Views.MaxLines(meta, 1);
            meta.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(meta);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            row.Child = g;

            var item = new HistoryRow();
            item.Row = row;
            item.Fill = fill;
            item.Reply = r;
            int index = historyRows.Count;
            historyRows.Add(item);

            row.PointerEntered += delegate { if (index != historySelected) Anim.Tint(fill, Color.FromArgb(26, 255, 255, 255), 120); };
            row.PointerExited += delegate { if (index != historySelected) Anim.Tint(fill, Color.FromArgb(0, 255, 255, 255), 180); };
            row.PointerPressed += (s, e) => { e.Handled = true; };
            row.PointerReleased += (s, e) =>
            {
                e.Handled = true;
                OpenFromHistory(r);
            };
            return row;
        }

        // An instruction still to run: dimmed while queued, pulsing while it runs.
        private static Border PendingRow(Job job)
        {
            var row = new Border();
            row.Padding = new Thickness(8, 7, 12, 8);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var dot = new Ellipse();
            dot.Width = 8;
            dot.Height = 8;
            dot.Fill = job.Running ? Look.Accent : Look.Fg3;
            dot.HorizontalAlignment = HorizontalAlignment.Left;
            dot.VerticalAlignment = VerticalAlignment.Top;
            dot.Margin = new Thickness(5, 6, 0, 0);
            if (job.Running) Anim.Pulse(dot, 0.25, 750);
            g.Children.Add(dot);

            var text = new StackPanel();
            TextBlock you = Views.Text(OneLine(job.Instruction ?? job.Text), 13, FontWeight.SemiBold, job.Running ? Look.Fg : Look.Fg2);
            Views.MaxLines(you, 2);
            text.Children.Add(you);
            string what = job.Activity;
            string status = !job.Running ? "Queued"
                          : string.IsNullOrEmpty(what) ? "Working\u2026"
                          : what + "\u2026";
            TextBlock meta = Views.Text(status, 11.5, FontWeight.Normal, job.Running ? Look.Accent : Look.Fg3);
            meta.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(meta);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            row.Child = g;
            return row;
        }

        private static string OneLine(string text)
        {
            return (text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Trim();
        }

        private void SelectHistory(int index)
        {
            if (historyRows.Count == 0) return;
            index = Math.Max(0, Math.Min(historyRows.Count - 1, index));
            for (int i = 0; i < historyRows.Count; i++)
            {
                Anim.Tint(historyRows[i].Fill, Color.FromArgb((byte)(i == index ? 40 : 0), 255, 255, 255), 90);
            }
            historySelected = index;
            historyRows[index].Row.BringIntoView();
        }

        private void OpenFromHistory(Reply reply)
        {
            CloseHistoryMenu();
            Action<Reply> handler = OpenHistoryRequested;
            if (handler != null) Dispatcher.UIThread.Post(delegate { handler(reply); });
        }
    }
}
