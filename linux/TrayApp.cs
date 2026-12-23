// ---------------------------------------------------------------------------
// The tray icon, the queue of instructions and the worker that runs them, and
// what happens when one finishes. A port of the Windows TrayApp.
//
// The tray icon uses the StatusNotifierItem standard, which KDE, Cinnamon,
// XFCE, Budgie and Ubuntu's GNOME show. Plain GNOME needs the AppIndicator
// extension for it; without one, everything in the tray menu is also a
// command (claude-quick-send --reply, --logs, --quit, ...) and an action on
// the app's launcher.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    internal sealed class TrayApp : IDisposable, IReplyHost
    {
        private readonly TrayIcon tray;
        private readonly NativeMenuItem startupItem;
        private readonly List<NativeMenuItem> sizeItems = new List<NativeMenuItem>();
        private readonly AppState state;
        private readonly QuickSendWindow box;
        private readonly BlockingCollection<Job> queue = new BlockingCollection<Job>();
        private readonly Thread worker;
        private X11.Hotkey hotkey;

        private int pending;               // queued + running
        private volatile Job current;      // the one running now
        private string lastResult;
        private bool lastResultIsError;
        private string lastLog;
        private Reply lastReply;
        private ReplyBubble bubble;
        private readonly List<ReplyPanel> panels = new List<ReplyPanel>(); // the open one, and any pinned
        private MessageSheet message;
        private bool disposed;

        public TrayApp(bool quietStart)
        {
            state = AppState.Load();
            box = new QuickSendWindow(state);
            box.SendRequested += OnSendRequested;
            box.OpenReplyRequested += ShowLastReply;
            box.OpenHistoryRequested += delegate(Reply reply) { ShowPanel(reply); };
            box.Pending = PendingJobs;
            box.Shown += delegate
            {
                if (bubble != null) bubble.Reposition(); // out of the box's way
            };

            var menu = new NativeMenu();
            var title = new NativeMenuItem("Quick Send for Claude");
            title.IsEnabled = false;
            menu.Items.Add(title);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Open (" + Settings.HotkeyLabel + ")", delegate { box.ShowBox(); }));
            menu.Items.Add(Item("Show last reply", ShowLastReply));
            menu.Items.Add(Item("History…", delegate { box.ShowHistory(); }));
            menu.Items.Add(Item("Open latest log", OpenLatestLog));
            menu.Items.Add(Item("Open logs folder", OpenLogsFolder));
            menu.Items.Add(Item("Allowed tools…", OpenAllowedTools));
            menu.Items.Add(Item("Keyboard shortcut…", ShowShortcutHelp));
            startupItem = Item("Start at login", ToggleStartup);
            startupItem.ToggleType = MenuItemToggleType.CheckBox;
            startupItem.IsChecked = Autostart.IsEnabled;
            menu.Items.Add(startupItem);
            var sizeMenu = new NativeMenu();
            foreach (int size in DisplayScale.Sizes)
            {
                int chosen = size;
                NativeMenuItem item = Item(size + "%", delegate { SetSize(chosen); });
                item.ToggleType = MenuItemToggleType.Radio;
                item.IsChecked = size == state.SizePercent;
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
            tray.Clicked += delegate { box.ToggleVisible(); };
            var icons = new TrayIcons();
            icons.Add(tray);
            TrayIcon.SetIcons(Application.Current, icons);
            tray.IsVisible = true;

            Instance.Listen(HandleCommand);

            string problem = SetUpShortcut();
            if (problem != null) Shell.Notify("Keyboard shortcut not set up", problem);
            else if (quietStart && hotkey != null) Shell.Notify("Quick Send is running", "Press " + Settings.HotkeyLabel + " to send Claude an instruction.");

            worker = new Thread(WorkerLoop);
            worker.IsBackground = true;
            worker.Name = "ClaudeRunner";
            worker.Start();

            UpdateStatus();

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
                case "toggle": box.ToggleVisible(); break;
                case "show": box.ShowBox(); break;
                case "reply": ShowLastReply(); break;
                case "history": box.ShowHistory(); break;
                case "logs": OpenLogsFolder(); break;
                case "allowed-tools": OpenAllowedTools(); break;
                case "quit": TryExit(); break;
                default:
                    int size;
                    if (command.StartsWith("size-", StringComparison.Ordinal) && int.TryParse(command.Substring(5), out size))
                    {
                        SetSize(size);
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
                hotkey = X11.Hotkey.Register(Settings.HotkeyKeysym, Settings.HotkeyModifiers, box.ToggleVisible, out inUse);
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
            var shown = new MessageSheet(heading, text, action, act, this);
            message = shown;
            shown.Closed += delegate
            {
                if (message == shown) message = null;
            };
            shown.Open();
        }

        // ---- jobs ---------------------------------------------------------

        private void OnSendRequested(Job job)
        {
            job.Progress = delegate { Post(UpdateStatus); };
            History.Queued(job);
            Interlocked.Increment(ref pending);
            queue.Add(job);
            UpdateStatus();
        }

        // What's running now, then what's queued, in order (for the History list).
        private List<Job> PendingJobs()
        {
            var list = new List<Job>();
            Job running = current;
            if (running != null) list.Add(running);
            foreach (Job job in queue.ToArray())
            {
                if (job != running) list.Add(job);
            }
            return list;
        }

        private void WorkerLoop()
        {
            foreach (Job job in queue.GetConsumingEnumerable())
            {
                current = job;
                job.Running = true;
                Post(UpdateStatus);
                try
                {
                    ClaudeRunner.Run(job);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    job.ExitCode = -1;
                }
                job.Running = false;
                current = null;
                Interlocked.Decrement(ref pending);
                Job done = job;
                Post(delegate { OnJobFinished(done); });
            }
        }

        private void OnJobFinished(Job job)
        {
            if (job.LogPath != null) lastLog = job.LogPath;
            string name = Paths.FolderName(job.Folder);
            Reply reply = job.Reply ?? new Reply();
            reply.Folder = job.Folder;
            reply.LogPath = job.LogPath;
            reply.Finished = DateTime.Now;

            if (job.ExitCode == 0)
            {
                lastResult = "Done in " + name + " at " + DateTime.Now.ToString("HH:mm");
                lastResultIsError = false;
            }
            else
            {
                lastResultIsError = true;
                reply.Status = ReplyStatus.Failed;
                reply.Options.Clear();
                reply.Suggestions.Clear();
                if (job.Problem == JobProblem.NotFound)
                {
                    lastResult = "Couldn't find Claude Code. Click Reply.";
                    reply.Format = ReplyFormat.Brief;
                    reply.Headline = "Couldn't find Claude Code on this computer.";
                    reply.Details = "Install it, or set QUICK_SEND_CLAUDE to the full path of claude. " +
                                    "The log has the details.";
                }
                else if (job.Problem == JobProblem.SignIn)
                {
                    lastResult = "Claude Code needs you to sign in. Click Reply.";
                    reply.Format = ReplyFormat.Brief;
                    reply.Headline = "Claude Code needs you to sign in.";
                    reply.Details = "The log has the command to run in a terminal. Then send the instruction again.";
                }
                else
                {
                    lastResult = "Failed in " + name + ". Click Reply.";
                    if (!reply.Structured || reply.Headline.Length == 0)
                    {
                        reply.Headline = "The instruction in " + name + " didn't finish cleanly.";
                    }
                }
            }
            lastReply = reply;
            ReplyLog.AppendData(reply); // History reads it back from the log
            History.Done(job);
            ReplyPanel.RefreshPinned();
            if (job.ExitCode != 0 || Settings.NotifyWhenDone) ShowBubble(reply);
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            if (disposed) return;
            Job running = current;
            int n = pending;
            string text;
            bool busy = false, error = false;
            if (running != null)
            {
                // "Thesis: editing intro.tex..." once Claude is under way.
                string what = running.Activity;
                string name = Paths.FolderName(running.Folder);
                text = (string.IsNullOrEmpty(what)
                           ? "Working in " + name
                           : name + ": " + char.ToLowerInvariant(what[0]) + what.Substring(1)) + "…" +
                       (n > 1 ? "  (+" + (n - 1) + " queued)" : "");
                busy = true;
            }
            else if (n > 0)
            {
                text = "Starting…";
                busy = true;
            }
            else if (lastResult != null)
            {
                text = lastResult;
                error = lastResultIsError;
            }
            else
            {
                text = "Ready";
            }
            box.SetStatus(text, busy, error);
            tray.ToolTipText = "Quick Send: " + text;
        }

        private static void Post(Action action)
        {
            Dispatcher.UIThread.Post(action);
        }

        // ---- replies (IReplyHost) ------------------------------------------

        public AppState State
        {
            get { return state; }
        }

        public QuickSendWindow Box
        {
            get { return box; }
        }

        private void ShowBubble(Reply reply)
        {
            if (bubble != null) bubble.FadeAway();
            var shown = new ReplyBubble(reply, this);
            bubble = shown;
            shown.Closed += delegate
            {
                if (bubble == shown) bubble = null;
            };
            shown.Open();
        }

        private void ShowLastReply()
        {
            Reply reply = lastReply ?? History.Newest(); // the newest log, after a restart
            if (reply != null) ShowPanel(reply);
            else OpenLatestLog();
        }

        public void ShowPanel(Reply reply)
        {
            ShowPanel(reply, null);
        }

        // Shows a reply in the panel, in place of the one that was open unless
        // that's pinned. Stepping from one panel to the next keeps it where you
        // moved it, and pinned if it was.
        public void ShowPanel(Reply reply, ReplyPanel replacing)
        {
            if (bubble != null) bubble.FadeAway();
            if (replacing == null || !replacing.Pinned)
            {
                foreach (ReplyPanel open in panels.ToArray())
                {
                    if (open != replacing && !open.Pinned) open.FadeAway();
                }
            }
            if (box.IsShowing) box.HideAndRestore();
            ReplyPanel already = replacing == null ? ReplyPanel.PinnedFor(reply) : null;
            if (already != null)
            {
                already.ComeForward();
                return;
            }
            var shown = new ReplyPanel(reply, this);
            if (replacing != null) shown.TakePlaceOf(replacing);
            panels.Add(shown);
            shown.Closed += delegate { panels.Remove(shown); };
            shown.Open();
            // Only once the new one has the keyboard, so it doesn't go back
            // to what you were reading in between.
            if (replacing != null) replacing.Close();
        }

        public void OpenLog(Reply reply)
        {
            OpenLogFile(reply != null && reply.LogPath != null ? reply.LogPath : lastLog);
        }

        // An option or a suggested next step, sent as a new instruction in the
        // same folder and session. From a reply that isn't the latest, it says
        // which reply it follows, since the session has moved on.
        public void SendFollowUp(Reply reply, string instruction)
        {
            if (reply.Folder == null || !Directory.Exists(reply.Folder))
            {
                box.SetStatus("That folder no longer exists.", false, true);
                return;
            }
            var job = new Job();
            job.Folder = reply.Folder;
            job.Instruction = instruction;
            job.Text = History.IsLatest(reply) ? instruction : History.WithContext(reply, instruction);
            job.Follows = reply.LogPath != null ? Path.GetFileName(reply.LogPath) : null;
            job.Continue = true;
            OnSendRequested(job);
        }

        public void AnswerInBox(Reply reply)
        {
            box.ShowFor(reply.Folder);
        }

        // Puts what you sent back in the box, to change and send again.
        public void EditInBox(Reply reply)
        {
            box.ShowFor(reply.Folder);
            box.SetDraft(reply.Instruction);
        }

        public bool TryGetBoxRect(out PixelRect rect)
        {
            return box.TryGetGlassRect(out rect);
        }

        public void AllowTools(List<string> rules)
        {
            Permissions.Add(rules);
        }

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

        private void OpenLatestLog()
        {
            OpenLogFile(lastLog);
        }

        private static void OpenLogFile(string path)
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
        private void SetSize(int size)
        {
            if (!DisplayScale.IsSize(size)) return;
            for (int i = 0; i < sizeItems.Count; i++) sizeItems[i].IsChecked = DisplayScale.Sizes[i] == size;
            if (size == state.SizePercent) return;
            state.SizePercent = size;
            box.SaveState();
            if (pending > 0)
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
            if (pending > 0)
            {
                ShowMessage("Exit Quick Send?",
                    "Claude is still working on an instruction. If you exit now, the current one carries on " +
                    "in the background but anything queued after it is dropped, and you won't be notified.",
                    "Exit anyway", Exit);
                return;
            }
            Exit();
        }

        private void Exit()
        {
            queue.CompleteAdding();
            box.SaveState();
            box.Shutdown();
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
