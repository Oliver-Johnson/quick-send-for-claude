// ---------------------------------------------------------------------------
// Quick Send for Claude, Linux version
//
// The same small floating box as the Windows version: press the shortcut
// (Ctrl+Alt+Q by default), type an instruction, press Enter. The box hides and
// Claude Code runs in the background in the folder you picked:
//
//     claude -p --continue   (or without --continue if "New session" is on)
//
// The windows are drawn with Avalonia (https://avaloniaui.net), which works
// like WPF, so this folder mirrors the Windows code closely. What doesn't
// depend on the platform is shared with the Windows build: Core.cs (paths,
// allow-list, state, running Claude Code), Replies.cs (reading Claude's
// replies and edits) and Maths.cs (laying out LaTeX maths).
//
// Running the program again while it's running opens or hides the box, so a
// desktop keyboard shortcut for "claude-quick-send --toggle" works on any
// desktop, including Wayland ones, where apps can't grab keys themselves.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    // -----------------------------------------------------------------------
    // Settings you might want to tweak. Rebuild after changing.
    // -----------------------------------------------------------------------
    internal static class Settings
    {
        // Show/hide shortcut, used on X11 desktops. Wayland desktops don't let
        // apps grab keys, so there the shortcut is a desktop shortcut that runs
        // "claude-quick-send --toggle" (install.sh sets it up on GNOME).
        // The key is an X keysym (XK_q = 0x71); modifiers are X11 masks.
        public const uint HotkeyKeysym = 0x0071;
        public const uint HotkeyModifiers = X11.ControlMask | X11.Mod1Mask;
        public const string HotkeyLabel = "Ctrl+Alt+Q";
        public const string GnomeBinding = "<Control><Alt>q";

        // Where Claude Code is. Leave empty to find it automatically: on PATH,
        // then in the usual install folders. Or give the full path, e.g.
        // "/home/me/.local/bin/claude". The QUICK_SEND_CLAUDE environment
        // variable, if set, takes precedence over both.
        public const string ClaudePath = "";

        // What Claude may do without asking. File edits are accepted
        // automatically (--permission-mode acceptEdits); these are the extra
        // tools it may use. Anything else is refused; the reply panel says so
        // and has an Allow button, which adds to allowed-tools.txt in
        // ~/.config/ClaudeQuickSend.
        public const string AllowedTools =
            "Read,Edit,Write,Glob,Grep," +
            "Bash(latexmk:*),Bash(pdflatex:*),Bash(xelatex:*),Bash(lualatex:*)," +
            "Bash(bibtex:*),Bash(biber:*)";

        // Anything else to add to the command, e.g. "--model sonnet".
        public const string ExtraArgs = "";

        // Hide the box after sending.
        public static readonly bool HideAfterSend = true;

        // Show the reply bubble when each instruction finishes successfully.
        // (Failures always show one.)
        public static readonly bool NotifyWhenDone = true;

        // Ask Claude to choose how to present each reply (see ReplyFormats in
        // Replies.cs). Off: the bubble shows the first sentence of Claude's
        // reply, and the before/after still works.
        public static readonly bool AskForReplyFormat = true;

        // How long the bubble stays, in seconds. It stays while the mouse is
        // over it. A question with options waits longer.
        public const int BubbleSeconds = 14;
        public const int QuestionBubbleSeconds = 45;

        public const int MaxRecentFolders = 8;

        // The program's name: its command, its desktop entry and its icon.
        public const string AppId = "claude-quick-send";
    }

    internal static class Program
    {
        private const string Usage =
            "Quick Send for Claude\n" +
            "\n" +
            "  claude-quick-send                 start, or open the box if it's running\n" +
            "  claude-quick-send --toggle        open or hide the box (bind this to a shortcut)\n" +
            "  claude-quick-send --new-box       open another box, to work in two folders at once\n" +
            "  claude-quick-send --startup       start quietly (used when starting at login)\n" +
            "  claude-quick-send --reply         show Claude's last reply\n" +
            "  claude-quick-send --history       open the box with the folder's History list\n" +
            "  claude-quick-send --logs          open the logs folder\n" +
            "  claude-quick-send --allowed-tools open the list of extra allowed tools\n" +
            "  claude-quick-send --size 130      draw it bigger: 100, 115, 130 or 150 (percent)\n" +
            "  claude-quick-send --quit          exit the running app\n" +
            "  claude-quick-send --setup-shortcut  add the " + Settings.HotkeyLabel + " desktop shortcut (GNOME)\n";

        // Commands passed to the copy that's already running.
        internal static readonly string[] Commands = { "toggle", "show", "new-box", "reply", "history", "logs", "allowed-tools", "quit",
                                                       "size-100", "size-115", "size-130", "size-150" };

        // What the copy that starts the app was asked to do once it's up.
        public static string FirstCommand;
        public static bool QuietStart;

        [STAThread]
        public static int Main(string[] args)
        {
            string verb = args.Length > 0 ? args[0].TrimStart('-').ToLowerInvariant() : "show";
            if (verb == "help" || verb == "h")
            {
                Console.Write(Usage);
                return 0;
            }
            if (verb == "version")
            {
                Console.WriteLine("claude-quick-send " + typeof(Program).Assembly.GetName().Version);
                return 0;
            }
            if (verb == "setup-shortcut")
            {
                string message;
                bool ok = DesktopShortcut.SetUp(out message);
                Console.WriteLine(message);
                return ok ? 0 : 1;
            }
            if (verb == "size")
            {
                int size;
                if (args.Length < 2 || !int.TryParse(args[1].TrimEnd('%'), out size) || !DisplayScale.IsSize(size))
                {
                    Console.Error.WriteLine("Usage: claude-quick-send --size 100|115|130|150");
                    return 2;
                }
                verb = "size-" + size;
                // Not running: save it, and it's used when the app starts.
                if (Instance.TryBecomeFirst())
                {
                    Instance.Release();
                    AppState state = AppState.Load();
                    state.SizePercent = size;
                    state.Save();
                    Console.WriteLine("Size set to " + size + "%.");
                    return 0;
                }
            }
            bool startup = verb == "startup";
            if (!startup && Array.IndexOf(Commands, verb) < 0)
            {
                Console.Error.Write("Unknown option: " + args[0] + "\n\n" + Usage);
                return 2;
            }
            KeepDataPrivate();

            // Already running: pass the command on and leave.
            if (!Instance.TryBecomeFirst())
            {
                if (startup) return 0;
                if (Instance.Send(verb)) return 0;
                Console.Error.WriteLine("Quick Send seems to be running but isn't answering. " +
                                        "If it has stopped responding, end it and start it again.");
                return 1;
            }
            if (verb == "quit") return 0;

            QuietStart = startup;
            FirstCommand = startup || verb == "show" || verb == "toggle" ? null : verb;
            try
            {
                RunApp(args);
            }
            catch (Exception ex)
            {
                Log(ex);
                Console.Error.WriteLine("Quick Send couldn't start: " + ex.Message);
                return 1;
            }
            finally
            {
                Instance.Release();
            }
            return 0;
        }

        // Kept out of Main, so that passing a command to the running copy
        // (a keyboard shortcut's --toggle) never loads the windowing code and
        // returns quickly.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunApp(string[] args)
        {
            DisplayScale.Apply(AppState.Load().SizePercent);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .LogToTrace();
        }

        // The logs hold your instructions and parts of your documents, so the
        // folder they're in is yours alone (rwx------), whatever the umask.
        private static void KeepDataPrivate()
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(Paths.DataDir, Private);
                if (File.GetUnixFileMode(Paths.DataDir) != Private) File.SetUnixFileMode(Paths.DataDir, Private);
            }
            catch (Exception ex)
            {
                Log(ex);
            }
        }

        public static void Log(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.AppendAllText(Paths.ErrorLog, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex +
                    Environment.NewLine + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }
    }

    internal sealed class App : Application
    {
        private TrayApp tray;

        public override void Initialize()
        {
            Name = "Quick Send";
            RequestedThemeVariant = ThemeVariant.Dark;
            Styles.Add(new FluentTheme());
            Styles.Add(Look.ControlStyles());
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // A slip in a window is written to errors.log rather than ending the app.
            Dispatcher.UIThread.UnhandledException += (s, e) =>
            {
                Program.Log(e.Exception);
                e.Handled = true;
            };
            var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop != null)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                tray = new TrayApp(Program.QuietStart);
                desktop.Exit += delegate { tray.Dispose(); };
                if (Program.FirstCommand != null) tray.HandleCommand(Program.FirstCommand);
                else if (!Program.QuietStart) tray.HandleCommand("show");
            }
            base.OnFrameworkInitializationCompleted();
        }
    }

    // -----------------------------------------------------------------------
    // One copy at a time. The first copy holds a lock file and listens on a
    // socket (both in $XDG_RUNTIME_DIR, which only you can read); running the
    // program again sends it a one-word command such as "toggle" and exits.
    // -----------------------------------------------------------------------
    internal static class Instance
    {
        private static FileStream lockFile;
        private static Socket listener;

        private static string RuntimeDir
        {
            get
            {
                string dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
                Directory.CreateDirectory(Paths.DataDir);
                return Paths.DataDir;
            }
        }

        private static string SocketPath
        {
            get { return Path.Combine(RuntimeDir, Settings.AppId + ".sock"); }
        }

        // True if this is the first copy. It keeps the lock until it exits.
        public static bool TryBecomeFirst()
        {
            try
            {
                lockFile = new FileStream(Path.Combine(RuntimeDir, Settings.AppId + ".lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static void Release()
        {
            try
            {
                if (listener != null) listener.Dispose();
                if (File.Exists(SocketPath)) File.Delete(SocketPath);
                if (lockFile != null) lockFile.Dispose();
            }
            catch (Exception)
            {
            }
        }

        // Sends a command to the running copy. It may still be starting, so
        // keep trying for a few seconds.
        public static bool Send(string command)
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                try
                {
                    using (var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                    {
                        s.Connect(new UnixDomainSocketEndPoint(SocketPath));
                        byte[] bytes = Encoding.UTF8.GetBytes(command + "\n");
                        s.Send(bytes);
                        s.Shutdown(SocketShutdown.Send);
                        var buffer = new byte[16];
                        s.ReceiveTimeout = 3000;
                        s.Receive(buffer); // "ok" once it's been handled
                        return true;
                    }
                }
                catch (SocketException)
                {
                    Thread.Sleep(150);
                }
            }
            return false;
        }

        // Listens for commands from later copies and hands each to `handle`
        // on the UI thread. Only the known one-word commands are passed on.
        public static void Listen(Action<string> handle)
        {
            try
            {
                if (File.Exists(SocketPath)) File.Delete(SocketPath); // left by a copy that crashed
                listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                listener.Listen(4);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                return;
            }
            var thread = new Thread(delegate()
            {
                while (true)
                {
                    Socket client;
                    try
                    {
                        client = listener.Accept();
                    }
                    catch (Exception)
                    {
                        return; // closed on exit
                    }
                    try
                    {
                        using (client)
                        {
                            client.ReceiveTimeout = 2000;
                            var buffer = new byte[64];
                            int n = client.Receive(buffer);
                            string command = Encoding.UTF8.GetString(buffer, 0, Math.Max(0, n)).Trim();
                            if (Array.IndexOf(Program.Commands, command) >= 0)
                            {
                                Dispatcher.UIThread.Post(delegate { handle(command); });
                            }
                            client.Send(Encoding.ASCII.GetBytes("ok"));
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            });
            thread.IsBackground = true;
            thread.Name = "Commands";
            thread.Start();
        }
    }

    // -----------------------------------------------------------------------
    // What the shared code (Core.cs) needs to know about Linux
    // -----------------------------------------------------------------------
    internal static class Platform
    {
        public const string NotFoundMessage =
            "Couldn't find Claude Code (claude) on PATH or in the usual install folders.";

        public static ProcessStartInfo ClaudeStartInfo(string claude, string args)
        {
            var psi = new ProcessStartInfo(claude, args);
            // An npm install of Claude Code is a script run by node. Started from
            // the desktop, the app may not have your shell's PATH (nvm, for
            // instance, sets it up in .bashrc), so look next to claude as well.
            string dir = Path.GetDirectoryName(claude);
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!string.IsNullOrEmpty(dir) && Array.IndexOf(path.Split(':'), dir) < 0)
            {
                psi.Environment["PATH"] = dir + (path.Length > 0 ? ":" + path : "");
            }
            return psi;
        }

        // For the log, when Claude Code can't be found.
        public static string[] NotFoundHelp()
        {
            return new[]
            {
                "Couldn't find Claude Code. Install it (see the README), or set the",
                "QUICK_SEND_CLAUDE environment variable to the full path of claude",
                "(or Settings.ClaudePath in linux/Program.cs, and rebuild)."
            };
        }

        // For the log, when Claude Code needs signing in.
        public static string[] SignInHelp(string claude)
        {
            return new[]
            {
                "Claude Code isn't signed in.",
                "Open a terminal, run this and follow the sign-in page it opens:",
                "",
                "    " + Shell.Quote(claude) + " auth login",
                "",
                "Then send the instruction again."
            };
        }
    }

    // -----------------------------------------------------------------------
    // Finding Claude Code. Looked up for every run, so a new install is picked
    // up without restarting.
    // -----------------------------------------------------------------------
    internal static class ClaudeLocator
    {
        // Full path to claude, or null if there isn't one.
        public static string Find()
        {
            string chosen = Environment.GetEnvironmentVariable("QUICK_SEND_CLAUDE");
            if (string.IsNullOrEmpty(chosen)) chosen = Settings.ClaudePath;
            if (!string.IsNullOrEmpty(chosen))
            {
                return File.Exists(chosen) ? chosen : null;
            }

            // 1. On PATH (a normal install puts it there).
            string name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string dir = entry.Trim();
                if (dir.Length == 0) continue;
                string candidate = SafeCombine(dir, name);
                if (candidate != null && IsProgram(candidate)) return candidate;
            }

            // 2. The usual install folders, for when the desktop session's PATH
            //    doesn't include them (it's often set up only in .bashrc).
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] usual =
            {
                Path.Combine(home, ".local/bin/claude"),
                Path.Combine(home, ".claude/local/claude"),
                Path.Combine(home, ".npm-global/bin/claude"),
                Path.Combine(home, ".bun/bin/claude"),
                Path.Combine(home, ".volta/bin/claude"),
                Path.Combine(home, ".yarn/bin/claude"),
                Path.Combine(home, ".local/share/pnpm/claude"),
                "/usr/local/bin/claude",
                "/usr/bin/claude",
                "/opt/homebrew/bin/claude",
                "/home/linuxbrew/.linuxbrew/bin/claude"
            };
            foreach (string candidate in usual)
            {
                if (IsProgram(candidate)) return candidate;
            }

            // 3. Node version managers: the newest node that has it.
            return NewestIn(Path.Combine(home, ".nvm/versions/node"), "bin/claude") ??
                   NewestIn(Path.Combine(home, ".local/share/fnm/node-versions"), "installation/bin/claude");
        }

        private static string NewestIn(string root, string relative)
        {
            string best = null;
            Version bestVersion = null;
            try
            {
                if (!Directory.Exists(root)) return null;
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string candidate = Path.Combine(dir, relative);
                    if (!IsProgram(candidate)) continue;
                    Version version;
                    if (!Version.TryParse(Path.GetFileName(dir).TrimStart('v'), out version)) version = new Version(0, 0);
                    if (bestVersion == null || version > bestVersion)
                    {
                        best = candidate;
                        bestVersion = version;
                    }
                }
            }
            catch (Exception)
            {
            }
            return best;
        }

        private static bool IsProgram(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (OperatingSystem.IsWindows()) return true;
                return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string SafeCombine(string dir, string name)
        {
            try
            {
                return Path.Combine(dir, name);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }
}
