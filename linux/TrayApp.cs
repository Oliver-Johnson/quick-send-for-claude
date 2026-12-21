// ---------------------------------------------------------------------------
// The tray icon, the shortcut and the boxes (each a SendBox). A port of the
// Windows TrayApp.
//
// The tray icon uses the StatusNotifierItem standard, which KDE, Cinnamon,
// XFCE, Budgie and Ubuntu's GNOME show. Plain GNOME needs the AppIndicator
// extension for it; without one, everything in the tray menu is also a
// command (claude-quick-send --reply, --logs, --quit, ...) and an action on
// the app's launcher.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ClaudeQuickSend
{
    internal sealed class TrayApp : IDisposable
    {
        private readonly TrayIcon tray;
        private readonly NativeMenuItem startupItem;
        private readonly List<NativeMenuItem> sizeItems = new List<NativeMenuItem>();
        private readonly NativeMenuItem newBoxItem;
        private readonly List<SendBox> boxes = new List<SendBox>();
        private SendBox active;            // the one used last
        private int size;                  // percent; the same for every box
        private X11.Hotkey hotkey;
        private MessageSheet message;
        private bool disposed;

        // The log of the last instruction to finish, in any box.
        public string LatestLog;

        public TrayApp(bool quietStart)
        {
            // Each box that was open last time has its own file.
            size = AppState.Load().SizePercent;
            for (int slot = 1; slot <= AppState.MaxBoxes; slot++)
            {
                string file = AppState.FileFor(slot);
                if (!File.Exists(file)) continue;
                AppState state = AppState.Load(file);
                state.SizePercent = size;
                AddBox(state, slot);
            }
            if (boxes.Count == 0) AddBox(AppState.Load(AppState.FileFor(1)), 1);
            active = boxes[0];

            var menu = new NativeMenu();
            var title = new NativeMenuItem("Quick Send for Claude");
            title.IsEnabled = false;
            menu.Items.Add(title);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Open (" + Settings.HotkeyLabel + ")", ShowBoxes));
            newBoxItem = Item("Open another box", delegate { OpenAnother(active); });
            menu.Items.Add(newBoxItem);
            menu.Items.Add(Item("Show last reply", delegate { active.ShowLastReply(); }));
            menu.Items.Add(Item("History…", delegate { active.Box.ShowHistory(); }));
            menu.Items.Add(Item("Open latest log", delegate { OpenLogFile(LatestLog); }));
            menu.Items.Add(Item("Open logs folder", OpenLogsFolder));
            menu.Items.Add(Item("Allowed tools…", OpenAllowedTools));
            menu.Items.Add(Item("Keyboard shortcut…", ShowShortcutHelp));
            startupItem = Item("Start at login", ToggleStartup);
            startupItem.ToggleType = MenuItemToggleType.CheckBox;
            startupItem.IsChecked = Autostart.IsEnabled;
            menu.Items.Add(startupItem);
            var sizeMenu = new NativeMenu();
            foreach (int percent in DisplayScale.Sizes)
            {
                int chosen = percent;
                NativeMenuItem item = Item(percent + "%", delegate { SetSize(chosen); });
                item.ToggleType = MenuItemToggleType.Radio;
                item.IsChecked = percent == size;
                sizeItems.Add(item);
                sizeMenu.Items.Add(item);
            }
            var sizeItem = new NativeMenuItem("Size");
            sizeItem.Menu = sizeMenu;
            menu.Items.Add(sizeItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Exit", TryExit));

            tray = new TrayIcon();
            tray.Icon = AppIcon;
            tray.ToolTipText = "Quick Send for Claude";
            tray.Menu = menu;
            tray.Clicked += delegate { ToggleBoxes(); };
            var icons = new TrayIcons();
            icons.Add(tray);
            TrayIcon.SetIcons(Application.Current, icons);
            tray.IsVisible = true;

            Instance.Listen(HandleCommand);

            string problem = SetUpShortcut();
            if (problem != null) Shell.Notify("Keyboard shortcut not set up", problem);
            else if (quietStart && hotkey != null) Shell.Notify("Quick Send is running", "Press " + Settings.HotkeyLabel + " to send Claude an instruction.");

            UpdateTip();

            // Avalonia has read its scale by now (the box's window exists).
            DisplayScale.Restore();
        }

        private static NativeMenuItem Item(string header, Action action)
        {
            var item = new NativeMenuItem(header);
            item.Click += delegate { action(); };
            return item;
        }

        // A command from another copy of the program (see Instance).
        public void HandleCommand(string command)
        {
            switch (command)
            {
                case "toggle": ToggleBoxes(); break;
                case "show": ShowBoxes(); break;
                case "new-box": OpenAnother(active); break;
                case "reply": active.ShowLastReply(); break;
                case "history": active.Box.ShowHistory(); break;
                case "logs": OpenLogsFolder(); break;
                case "allowed-tools": OpenAllowedTools(); break;
                case "quit": TryExit(); break;
                default:
                    int percent;
                    if (command.StartsWith("size-", StringComparison.Ordinal) && int.TryParse(command.Substring(5), out percent))
                    {
                        SetSize(percent);
                    }
                    break;
            }
        }

        // ---- the shortcut -------------------------------------------------

        // The desktop's own shortcut if there is one; otherwise the app grabs
        // the keys itself where X11 allows it. A note on what to do if neither
        // works, or null.
        private string SetUpShortcut()
        {
            if (DesktopShortcut.IsSetUp()) return null; // the desktop runs --toggle
            if (Session.HasX11 && !Session.IsWayland)
            {
                bool inUse;
                hotkey = X11.Hotkey.Register(Settings.HotkeyKeysym, Settings.HotkeyModifiers, ToggleBoxes, out inUse);
                if (hotkey != null) return null;
                if (inUse)
                {
                    return Settings.HotkeyLabel + " is already used by another app. Click the tray icon to open the box, " +
                           "or change the shortcut in Settings and rebuild.";
                }
            }
            if (!Session.IsLinux) return null;
            return "Apps can't add keyboard shortcuts on this desktop. Choose Keyboard shortcut in the tray menu, " +
                   "or run: claude-quick-send --setup-shortcut";
        }

        private void ShowShortcutHelp()
        {
            string text;
            string action = null;
            Action act = null;
            if (hotkey != null)
            {
                text = "Press " + Settings.HotkeyLabel + " anywhere to open or hide the box.";
            }
            else if (DesktopShortcut.IsSetUp())
            {
                text = "Your desktop runs Quick Send when you press " + Settings.HotkeyLabel +
                       ". You can change the keys in its keyboard settings, under custom shortcuts.";
            }
            else if (DesktopShortcut.CanSetUp)
            {
                text = "This desktop doesn't let apps listen for keys, but it can run Quick Send for you. " +
                       "Add " + Settings.HotkeyLabel + " to its custom keyboard shortcuts?";
                action = "Add shortcut";
                act = delegate
                {
                    string result;
                    DesktopShortcut.SetUp(out result);
                    ShowMessage("Keyboard shortcut", result, null, null);
                };
            }
            else
            {
                text = "This desktop doesn't let apps listen for keys. " + DesktopShortcut.Instructions();
            }
            ShowMessage("Keyboard shortcut", text, action, act);
        }

        private void ShowMessage(string heading, string text, string action, Action act)
        {
            if (message != null) message.FadeAway();
            var shown = new MessageSheet(heading, text, action, act, active);
            message = shown;
            shown.Closed += delegate
            {
                if (message == shown) message = null;
            };
            shown.Open();
        }

        // ---- the boxes ------------------------------------------------------

        public List<SendBox> Boxes
        {
            get { return boxes; }
        }

        public bool CanOpenAnother
        {
            get { return boxes.Count < AppState.MaxBoxes; }
        }

        private SendBox AddBox(AppState state, int slot)
        {
            var added = new SendBox(this, state, slot);
            added.Box.Activated += delegate { active = added; };
            boxes.Add(added);
            return added;
        }

        // Shows every box, or hides them all if you're in one of them.
        private void ToggleBoxes()
        {
            if (!boxes.Exists(b => b.Box.IsShowing && b.Box.IsActive))
            {
                ShowBoxes();
                return;
            }
            foreach (SendBox b in boxes) b.Box.HideBox(false);
            QuickSendWindow.GiveBackKeyboard();
        }

        // Shows every box, with the one used last ready to type in. That one
        // goes last, so it ends up with the keyboard.
        private void ShowBoxes()
        {
            SendBox last = active; // showing the others can make them active
            QuickSendWindow.NotePrevious();
            Screen screen = Desk.ActiveScreen(last.Box, last.Box.PlacedScreen);
            foreach (SendBox b in boxes)
            {
                if (b != last) b.Box.Present(screen, false);
            }
            last.Box.Present(screen, true);
        }

        // Ctrl+Tab: on to the next box, opening it if it's hidden.
        public void Next(SendBox from)
        {
            if (boxes.Count < 2) return;
            boxes[(boxes.IndexOf(from) + 1) % boxes.Count].Box.ShowBox();
        }

        // A new box beside this one. It starts in the most recent folder that
        // no other box is using.
        public void OpenAnother(SendBox beside)
        {
            if (!CanOpenAnother) return;
            int slot = 1;
            while (boxes.Exists(b => b.Slot == slot)) slot++;

            var state = new AppState(AppState.FileFor(slot));
            state.TrackChanges = beside.State.TrackChanges;
            state.SizePercent = size;
            state.Recent.AddRange(beside.State.Recent);
            string free = state.Recent.Find(folder => !boxes.Exists(b => Paths.SameFolder(b.State.CurrentFolder, folder)));
            if (free != null) state.UseFolder(free);

            SendBox added = AddBox(state, slot);
            added.Box.PlaceBeside(beside.Box);
            state.Save();
            active = added;
            ShowBoxes();
            BoxesChanged();
        }

        // Closes a box for good. What was sent from it stays in History.
        public void CloseBox(SendBox box)
        {
            if (boxes.Count < 2) return;
            if (box.PendingCount > 0)
            {
                box.Box.SetStatus("Claude is still working here. Close it once that's done.", false, true);
                return;
            }
            boxes.Remove(box);
            if (active == box) active = boxes[0];
            box.Close();
            QuickSendWindow.GiveBackKeyboard();
            try
            {
                File.Delete(AppState.FileFor(box.Slot));
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
            BoxesChanged();
        }

        private void BoxesChanged()
        {
            newBoxItem.IsEnabled = CanOpenAnother;
            UpdateTip();
        }

        // A folder chosen in one box is listed in the others too.
        public void FolderUsed(SendBox by, string folder)
        {
            foreach (SendBox b in boxes)
            {
                if (b != by) b.State.Remember(folder);
            }
        }

        // What's running and queued in every box (for the History list, as
        // two boxes can be in the same folder).
        public List<Job> PendingJobs()
        {
            var list = new List<Job>();
            foreach (SendBox b in boxes) b.AddPending(list);
            return list;
        }

        private int PendingCount
        {
            get
            {
                int n = 0;
                foreach (SendBox b in boxes) n += b.PendingCount;
                return n;
            }
        }

        // The tray icon's tooltip: what the box that's working says, or the
        // one used last.
        public void UpdateTip()
        {
            if (disposed || tray == null || active == null) return;
            int busy = 0;
            string text = active.StatusText;
            foreach (SendBox b in boxes)
            {
                if (b.PendingCount == 0) continue;
                if (++busy == 1) text = b.StatusText;
            }
            if (busy > 1) text = "working in " + busy + " boxes…";
            tray.ToolTipText = "Quick Send: " + text;
        }

        // ---- allowed tools --------------------------------------------------

        private static void OpenAllowedTools()
        {
            try
            {
                Permissions.EnsureFile();
                Shell.Open(Permissions.FilePath);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        // ---- logs ---------------------------------------------------------

        public static void OpenLogFile(string path)
        {
            if (path == null || !File.Exists(path))
            {
                OpenLogsFolder();
                return;
            }
            Shell.Open(path);
        }

        private static void OpenLogsFolder()
        {
            try
            {
                Directory.CreateDirectory(Paths.LogDir);
                Shell.Open(Paths.LogDir);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        // ---- startup and exit ---------------------------------------------

        private void ToggleStartup()
        {
            try
            {
                Autostart.Set(!Autostart.IsEnabled);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                ShowMessage("Start at login", "Couldn't change the startup setting: " + ex.Message, null, null);
            }
            startupItem.IsChecked = Autostart.IsEnabled;
        }

        // ---- size ---------------------------------------------------------

        // Avalonia's scale is fixed when it starts, so a new size takes a
        // restart: straight away, unless Claude is still working.
        private void SetSize(int percent)
        {
            if (!DisplayScale.IsSize(percent)) return;
            for (int i = 0; i < sizeItems.Count; i++) sizeItems[i].IsChecked = DisplayScale.Sizes[i] == percent;
            if (percent == size) return;
            size = percent;
            foreach (SendBox b in boxes)
            {
                b.State.SizePercent = size;
                b.Box.SaveState();
            }
            if (PendingCount > 0)
            {
                ShowMessage("Size " + size + "%",
                    "Quick Send needs to restart to change size, and Claude is still working. " +
                    "It changes the next time Quick Send starts.", "Restart now", Restart);
                return;
            }
            Restart();
        }

        // Starts a new copy once this one has gone, then exits. The copy is
        // started from a small shell script that waits for this one to end.
        // When the app runs as a systemd service (GNOME and KDE start login
        // apps that way), systemd ends everything left in the service once
        // this process exits, the script included; so the script is moved
        // into a scope of its own first, where systemd allows it.
        private void Restart()
        {
            string self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self))
            {
                ShowMessage("Couldn't restart", "Start Quick Send again to use the new size.", null, null);
                return;
            }
            bool started = false;
            string systemdRun = FindOnPath("systemd-run");
            if (systemdRun != null) started = StartRelaunch(self, systemdRun, true);
            if (!started) started = StartRelaunch(self, null, false);
            if (!started)
            {
                ShowMessage("Couldn't restart", "Start Quick Send again to use the new size.", null, null);
                return;
            }
            Exit();
        }

        private static string FindOnPath(string name)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
            foreach (string dir in path.Split(':'))
            {
                if (dir.Length == 0) continue;
                string candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static bool StartRelaunch(string self, string systemdRun, bool scope)
        {
            try
            {
                var start = new ProcessStartInfo(scope ? systemdRun : "/bin/sh");
                if (scope)
                {
                    foreach (string arg in new[] { "--user", "--scope", "--quiet", "--collect", "/bin/sh" }) start.ArgumentList.Add(arg);
                }
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("while kill -0 \"$1\" 2>/dev/null; do sleep 0.1; done; exec \"$2\" --show");
                start.ArgumentList.Add("sh");
                start.ArgumentList.Add(Environment.ProcessId.ToString());
                start.ArgumentList.Add(self);
                start.UseShellExecute = false;
                Process p = Process.Start(start);
                if (p == null) return false;
                // systemd-run fails at once if there's no user session to ask
                // (no systemd, or no session bus): then use the plain script.
                if (scope && p.WaitForExit(400) && p.ExitCode != 0) return false;
                return true;
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                return false;
            }
        }

        private void TryExit()
        {
            if (PendingCount > 0)
            {
                ShowMessage("Exit Quick Send?",
                    "Claude is still working. If you exit now, what's running carries on " +
                    "in the background but anything queued after it is dropped, and you won't be notified.",
                    "Exit anyway", Exit);
                return;
            }
            Exit();
        }

        private void Exit()
        {
            foreach (SendBox b in boxes)
            {
                b.Box.SaveState();
                b.Close();
            }
            tray.IsVisible = false;
            var lifetime = Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (lifetime != null) lifetime.Shutdown();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (hotkey != null) hotkey.Dispose();
            tray.IsVisible = false;
            tray.Dispose();
        }

        // ---- the icon -----------------------------------------------------

        private static WindowIcon appIcon;

        // An orange rounded square with a glassy rim and a white "send" arrow.
        public static WindowIcon AppIcon
        {
            get
            {
                if (appIcon == null) appIcon = new WindowIcon(DrawIcon(64));
                return appIcon;
            }
        }

        public static Bitmap DrawIcon(int w)
        {
            var bitmap = new RenderTargetBitmap(new PixelSize(w, w), new Vector(96, 96));
            using (DrawingContext g = bitmap.CreateDrawingContext())
            {
                var r = new Rect(0.5, 0.5, w - 1.5, w - 1.5);
                var fill = new LinearGradientBrush();
                fill.StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative);
                fill.EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative);
                fill.GradientStops.Add(new GradientStop(Color.FromRgb(240, 150, 118), 0));
                fill.GradientStops.Add(new GradientStop(Color.FromRgb(196, 98, 68), 1));
                var rim = new Pen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), Math.Max(1, w / 16.0));
                g.DrawRectangle(fill, rim, new RoundedRect(r, w * 0.26));
                var arrow = new StreamGeometry();
                using (StreamGeometryContext a = arrow.Open())
                {
                    a.BeginFigure(new Point(w * 0.28, w * 0.25), true);
                    a.LineTo(new Point(w * 0.79, w * 0.50));
                    a.LineTo(new Point(w * 0.28, w * 0.75));
                    a.LineTo(new Point(w * 0.39, w * 0.50));
                    a.EndFigure(true);
                }
                g.DrawGeometry(Brushes.White, null, arrow);
            }
            return bitmap;
        }
    }
}
