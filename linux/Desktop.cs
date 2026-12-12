// ---------------------------------------------------------------------------
// Fitting in with the Linux desktop: which session this is, opening files,
// starting at login, notifications, the desktop keyboard shortcut, and the
// few X11 calls Avalonia doesn't make for us (the global shortcut, which
// window you're in, and bringing the box to the front).
//
// Avalonia draws its windows through X11, which on Wayland desktops means
// Xwayland. That covers windows, the tray icon and dialogs everywhere, but a
// Wayland desktop doesn't let apps grab keys or see other apps' windows, so
// there the shortcut is a desktop shortcut and the box opens on the display
// it was last on.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    internal static class Session
    {
        public static bool IsLinux
        {
            get { return OperatingSystem.IsLinux(); }
        }

        public static bool IsWayland
        {
            get
            {
                return IsLinux && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
                                   Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland");
            }
        }

        // An X server we can talk to: an X11 session, or Xwayland.
        public static bool HasX11
        {
            get { return IsLinux && IntPtr.Size == 8 && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")); }
        }

        // GNOME and the desktops built on it, whose keyboard shortcuts live in
        // gsettings.
        public static bool IsGnome
        {
            get
            {
                string desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToUpperInvariant();
                return desktop.Contains("GNOME") || desktop.Contains("UNITY") || desktop.Contains("BUDGIE") ||
                       desktop.Contains("PANTHEON");
            }
        }

        public static bool IsKde
        {
            get { return (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToUpperInvariant().Contains("KDE"); }
        }
    }

    // -----------------------------------------------------------------------
    // Running other programs
    // -----------------------------------------------------------------------
    internal static class Shell
    {
        // Opens a file or folder in the app you use for it.
        public static void Open(string path)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    return;
                }
                Start("xdg-open", path);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        // Starts a program without waiting for it.
        public static void Start(string program, params string[] args)
        {
            var psi = new ProcessStartInfo(program);
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            Process p = Process.Start(psi);
            if (p == null) return;
            // Read and drop its output, so it never blocks on a full pipe.
            p.OutputDataReceived += delegate { };
            p.ErrorDataReceived += delegate { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.EnableRaisingEvents = true;
            p.Exited += delegate { p.Dispose(); };
        }

        // Runs a program and waits for it (a few seconds at most). True if it
        // ran and succeeded; `output` is what it printed.
        public static bool Run(string program, out string output, params string[] args)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(program);
                foreach (string a in args) psi.ArgumentList.Add(a);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    var err = p.StandardError.ReadToEndAsync();
                    output = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(5000)) return false;
                    err.Wait(1000);
                    return p.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        // True if the program is on PATH.
        public static bool Has(string program)
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    if (dir.Length > 0 && File.Exists(Path.Combine(dir, program))) return true;
                }
                catch (ArgumentException)
                {
                }
            }
            return false;
        }

        // A word as a POSIX shell (and GNOME's shortcut runner) reads it.
        public static string Quote(string word)
        {
            if (string.IsNullOrEmpty(word)) return "''";
            foreach (char c in word)
            {
                if (!(char.IsLetterOrDigit(c) || "/._-+=:,@%".IndexOf(c) >= 0)) return "'" + word.Replace("'", "'\\''") + "'";
            }
            return word;
        }

        // The command that starts this program, for desktop entries and
        // shortcuts.
        public static string SelfPath
        {
            get
            {
                string exe = Environment.ProcessPath ?? "";
                // Run with "dotnet claude-quick-send.dll" rather than its launcher.
                if (Path.GetFileNameWithoutExtension(exe) == "dotnet")
                {
                    string dll = Path.Combine(AppContext.BaseDirectory, Settings.AppId + ".dll");
                    string launcher = Path.Combine(AppContext.BaseDirectory, Settings.AppId);
                    if (File.Exists(launcher)) return launcher;
                    return exe + " " + dll;
                }
                return exe;
            }
        }

        // A pop-up notification from the desktop, if it has a way to show one.
        public static void Notify(string title, string body)
        {
            if (!Session.IsLinux || !Has("notify-send")) return;
            try
            {
                Start("notify-send", "--app-name=Quick Send", "--icon=" + Settings.AppId, title, body);
            }
            catch (Exception)
            {
            }
        }
    }

    // -----------------------------------------------------------------------
    // Start at login: a desktop entry in ~/.config/autostart
    // -----------------------------------------------------------------------
    internal static class Autostart
    {
        private static string FilePath
        {
            get
            {
                string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrEmpty(config))
                {
                    config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                }
                return Path.Combine(config, "autostart", Settings.AppId + ".desktop");
            }
        }

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    return File.Exists(FilePath) && File.ReadAllText(FilePath).IndexOf("Hidden=true", StringComparison.Ordinal) < 0;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public static void Set(bool on)
        {
            if (!on)
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath,
                "[Desktop Entry]\n" +
                "Type=Application\n" +
                "Name=Quick Send for Claude\n" +
                "Comment=Send instructions to Claude Code from a small floating box\n" +
                "Exec=" + DesktopEntry.Exec(Shell.SelfPath) + " --startup\n" +
                "Icon=" + Settings.AppId + "\n" +
                "Terminal=false\n" +
                "X-GNOME-Autostart-enabled=true\n",
                new UTF8Encoding(false));
        }
    }

    internal static class DesktopEntry
    {
        // A program path as the Exec line of a desktop entry needs it: quoted
        // if it has spaces or other special characters, with those escaped.
        public static string Exec(string path)
        {
            bool plain = true;
            foreach (char c in path)
            {
                if (" \t\n\"'\\><~|&;$*?#()`%".IndexOf(c) >= 0) plain = false;
            }
            if (plain) return path;
            var sb = new StringBuilder("\"");
            foreach (char c in path)
            {
                if (c == '\\') sb.Append("\\\\\\\\");
                else if (c == '"' || c == '`' || c == '$') sb.Append("\\\\").Append(c);
                else if (c == '%') sb.Append("%%");
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }

    // -----------------------------------------------------------------------
    // The desktop's own keyboard shortcut for "claude-quick-send --toggle".
    // Needed on Wayland, where the app can't grab keys; on GNOME it can be
    // added for you (with --setup-shortcut or from the tray menu).
    // -----------------------------------------------------------------------
    internal static class DesktopShortcut
    {
        private const string Schema = "org.gnome.settings-daemon.plugins.media-keys";
        private const string ListKey = "custom-keybindings";
        private const string KeyPath = "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/" + Settings.AppId + "/";

        public static bool CanSetUp
        {
            get
            {
                string ignored;
                return Session.IsLinux && Shell.Has("gsettings") && Shell.Run("gsettings", out ignored, "get", Schema, ListKey);
            }
        }

        // True if GNOME already has our shortcut.
        public static bool IsSetUp()
        {
            if (!Session.IsLinux || !Shell.Has("gsettings")) return false;
            string list;
            return Shell.Run("gsettings", out list, "get", Schema, ListKey) && list.Contains(KeyPath);
        }

        public static bool SetUp(out string message)
        {
            if (!CanSetUp)
            {
                message = "This desktop's shortcuts can't be set up automatically. " + Instructions();
                return false;
            }
            string ignored, list = "";
            string binding = Schema + ".custom-keybinding:" + KeyPath;
            string command = Shell.Quote(Shell.SelfPath) + " --toggle";
            bool ok = Shell.Run("gsettings", out ignored, "set", binding, "name", "Quick Send for Claude") &&
                      Shell.Run("gsettings", out ignored, "set", binding, "command", command) &&
                      Shell.Run("gsettings", out ignored, "set", binding, "binding", Settings.GnomeBinding) &&
                      Shell.Run("gsettings", out list, "get", Schema, ListKey);
            if (ok && !list.Contains(KeyPath))
            {
                var paths = new List<string>();
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(list, "'([^']*)'"))
                {
                    paths.Add("'" + m.Groups[1].Value + "'");
                }
                paths.Add("'" + KeyPath + "'");
                ok = Shell.Run("gsettings", out ignored, "set", Schema, ListKey, "[" + string.Join(", ", paths) + "]");
            }
            message = ok
                ? "Added the shortcut " + Settings.HotkeyLabel + " for Quick Send to GNOME's keyboard shortcuts " +
                  "(Settings > Keyboard > Keyboard Shortcuts > Custom Shortcuts)."
                : "Couldn't add the shortcut. " + Instructions();
            return ok;
        }

        public static string Instructions()
        {
            string command = Shell.Quote(Shell.SelfPath) + " --toggle";
            if (Session.IsKde)
            {
                return "In System Settings > Keyboard > Shortcuts, choose Add New > Command or Script, enter\n    " +
                       command + "\nand give it the shortcut " + Settings.HotkeyLabel + ".";
            }
            return "In your desktop's keyboard settings, add a custom shortcut that runs\n    " + command +
                   "\nand give it the keys " + Settings.HotkeyLabel + ".";
        }
    }

    // -----------------------------------------------------------------------
    // Which display you're working on, and bringing our windows forward
    // -----------------------------------------------------------------------
    internal static class Desk
    {
        private static readonly HashSet<IntPtr> ours = new HashSet<IntPtr>();

        // Called as each of our windows opens, so it's never taken for the
        // window you were reading.
        public static void Track(Window window)
        {
            window.Opened += delegate
            {
                IntPtr xid = X11.XidOf(window);
                if (xid != IntPtr.Zero) ours.Add(xid);
            };
            window.Closed += delegate
            {
                IntPtr xid = X11.XidOf(window);
                if (xid != IntPtr.Zero) ours.Remove(xid);
            };
        }

        // The window you're in, if it isn't one of ours (0 otherwise or if
        // there's no way to tell, as on Wayland).
        public static IntPtr ForeignActiveWindow()
        {
            if (!Session.HasX11 || Session.IsWayland) return IntPtr.Zero;
            IntPtr active = X11.ActiveWindow();
            return ours.Contains(active) ? IntPtr.Zero : active;
        }

        // The display you're working on: the one with the window you're in, or
        // the mouse if there isn't one. Wayland keeps both private, so there
        // it's the display used last time (or the main one).
        public static Screen ActiveScreen(WindowBase any, Screen fallback)
        {
            Screens screens = any.Screens;
            if (screens == null) return fallback;
            if (Session.HasX11 && !Session.IsWayland)
            {
                PixelPoint centre;
                IntPtr active = ForeignActiveWindow();
                if (active != IntPtr.Zero && X11.WindowCentre(active, out centre))
                {
                    Screen s = screens.ScreenFromPoint(centre);
                    if (s != null) return s;
                }
                PixelPoint pointer;
                if (X11.Pointer(out pointer))
                {
                    Screen s = screens.ScreenFromPoint(pointer);
                    if (s != null) return s;
                }
            }
            if (fallback != null)
            {
                foreach (Screen s in screens.All)
                {
                    if (s.Bounds == fallback.Bounds) return s;
                }
            }
            return screens.Primary ?? (screens.All.Count > 0 ? screens.All[0] : null);
        }

        // Asks the window manager to bring a window to the front and give it
        // the keyboard. Activate() alone can be refused by focus-stealing
        // prevention when the box was opened by a desktop shortcut.
        public static void Raise(Window window)
        {
            IntPtr xid = X11.XidOf(window);
            if (xid != IntPtr.Zero) X11.Activate(xid);
        }

        public static void Restore(IntPtr previous)
        {
            if (previous != IntPtr.Zero && Session.HasX11) X11.Activate(previous);
        }
    }

    // -----------------------------------------------------------------------
    // X11. Our own connection to the X server, separate from Avalonia's, used
    // only on the UI thread (the shortcut has another, on its own thread).
    // Only for 64-bit systems, where the structs below have these layouts.
    // -----------------------------------------------------------------------
    internal static unsafe class X11
    {
        public const uint ShiftMask = 1 << 0, LockMask = 1 << 1, ControlMask = 1 << 2, Mod1Mask = 1 << 3;
        public const uint Mod2Mask = 1 << 4, Mod4Mask = 1 << 6;

        private const int KeyPress = 2, KeyRelease = 3, ClientMessage = 33;
        private const int GrabModeAsync = 1;
        private const int BadAccess = 10;
        private const long SubstructureNotifyMask = 1L << 19, SubstructureRedirectMask = 1L << 20;

        private const string Lib = "libX11.so.6";

        [StructLayout(LayoutKind.Sequential)]
        public struct XKeyEvent
        {
            public int type;
            public IntPtr serial;
            public int send_event;
            public IntPtr display;
            public IntPtr window, root, subwindow;
            public IntPtr time;
            public int x, y, x_root, y_root;
            public uint state, keycode;
            public int same_screen;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XClientMessageEvent
        {
            public int type;
            public IntPtr serial;
            public int send_event;
            public IntPtr display;
            public IntPtr window;
            public IntPtr message_type;
            public int format;
            public IntPtr l0, l1, l2, l3, l4;
        }

        [StructLayout(LayoutKind.Explicit, Size = 192)]
        public struct XEvent
        {
            [FieldOffset(0)] public int type;
            [FieldOffset(0)] public XKeyEvent key;
            [FieldOffset(0)] public XClientMessageEvent client;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XErrorEvent
        {
            public int type;
            public IntPtr display;
            public IntPtr resourceid;
            public IntPtr serial;
            public byte error_code, request_code, minor_code;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PollFd
        {
            public int fd;
            public short events, revents;
        }

        [DllImport(Lib)] public static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport(Lib)] public static extern int XCloseDisplay(IntPtr display);
        [DllImport(Lib)] public static extern IntPtr XDefaultRootWindow(IntPtr display);
        [DllImport(Lib)] public static extern byte XKeysymToKeycode(IntPtr display, IntPtr keysym);
        [DllImport(Lib)] public static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window, int ownerEvents, int pointerMode, int keyboardMode);
        [DllImport(Lib)] public static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window);
        [DllImport(Lib)] public static extern int XSync(IntPtr display, int discard);
        [DllImport(Lib)] public static extern int XFlush(IntPtr display);
        [DllImport(Lib)] public static extern int XPending(IntPtr display);
        [DllImport(Lib)] public static extern int XNextEvent(IntPtr display, XEvent* ev);
        [DllImport(Lib)] public static extern int XConnectionNumber(IntPtr display);
        [DllImport(Lib)] public static extern IntPtr XSetErrorHandler(IntPtr handler);
        [DllImport(Lib)] public static extern int XkbSetDetectableAutoRepeat(IntPtr display, int detectable, int* supported);
        [DllImport(Lib)] public static extern IntPtr XInternAtom(IntPtr display, string name, int onlyIfExists);
        [DllImport(Lib)] public static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property, IntPtr offset, IntPtr length,
            int delete, IntPtr type, out IntPtr actualType, out int actualFormat, out IntPtr items, out IntPtr bytesAfter, out IntPtr data);
        [DllImport(Lib)] public static extern int XFree(IntPtr data);
        [DllImport(Lib)] public static extern int XSendEvent(IntPtr display, IntPtr window, int propagate, IntPtr mask, XEvent* ev);
        [DllImport(Lib)] public static extern int XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child,
            out int rootX, out int rootY, out int winX, out int winY, out uint mask);
        [DllImport(Lib)] public static extern int XGetGeometry(IntPtr display, IntPtr drawable, out IntPtr root, out int x, out int y,
            out uint width, out uint height, out uint border, out uint depth);
        [DllImport(Lib)] public static extern int XTranslateCoordinates(IntPtr display, IntPtr src, IntPtr dest, int x, int y,
            out int destX, out int destY, out IntPtr child);
        [DllImport("libc", SetLastError = true)] private static extern int poll(PollFd* fds, ulong count, int timeout);

        private static IntPtr display;
        private static bool failed;

        // Errors from our requests (a window that closed meanwhile, say) are
        // ignored rather than ending the app, as Xlib's default handler would.
        private static int errorsSeen;
        private static IntPtr errorDisplay;

        [UnmanagedCallersOnly]
        private static int OnError(IntPtr d, XErrorEvent* e)
        {
            if (d == errorDisplay && e->error_code == BadAccess) Interlocked.Increment(ref errorsSeen);
            return 0;
        }

        private static IntPtr Display
        {
            get
            {
                if (display != IntPtr.Zero || failed || !Session.HasX11) return display;
                try
                {
                    display = XOpenDisplay(IntPtr.Zero);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
                failed = display == IntPtr.Zero;
                return display;
            }
        }

        public static IntPtr XidOf(TopLevel window)
        {
            try
            {
                IPlatformHandle handle = window.TryGetPlatformHandle();
                if (handle != null && handle.HandleDescriptor == "XID") return handle.Handle;
            }
            catch (Exception)
            {
            }
            return IntPtr.Zero;
        }

        public static IntPtr ActiveWindow()
        {
            IntPtr d = Display;
            if (d == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                IntPtr atom = XInternAtom(d, "_NET_ACTIVE_WINDOW", 0);
                IntPtr type, items, after, data;
                int format;
                if (XGetWindowProperty(d, XDefaultRootWindow(d), atom, IntPtr.Zero, (IntPtr)1, 0, IntPtr.Zero,
                        out type, out format, out items, out after, out data) != 0 || data == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
                IntPtr window = format == 32 && items.ToInt64() > 0 ? Marshal.ReadIntPtr(data) : IntPtr.Zero;
                XFree(data);
                return window;
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }

        public static bool WindowCentre(IntPtr window, out PixelPoint centre)
        {
            centre = default(PixelPoint);
            IntPtr d = Display;
            if (d == IntPtr.Zero || window == IntPtr.Zero) return false;
            try
            {
                IntPtr root, child;
                int x, y, rx, ry;
                uint w, h, border, depth;
                if (XGetGeometry(d, window, out root, out x, out y, out w, out h, out border, out depth) == 0) return false;
                if (XTranslateCoordinates(d, window, root, 0, 0, out rx, out ry, out child) == 0) return false;
                centre = new PixelPoint(rx + (int)w / 2, ry + (int)h / 2);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool Pointer(out PixelPoint at)
        {
            at = default(PixelPoint);
            IntPtr d = Display;
            if (d == IntPtr.Zero) return false;
            try
            {
                IntPtr root, child;
                int rx, ry, wx, wy;
                uint mask;
                if (XQueryPointer(d, XDefaultRootWindow(d), out root, out child, out rx, out ry, out wx, out wy, out mask) == 0) return false;
                at = new PixelPoint(rx, ry);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // _NET_ACTIVE_WINDOW, sent as a pager would (source 2): window
        // managers honour these, as they come from the user.
        public static void Activate(IntPtr window)
        {
            IntPtr d = Display;
            if (d == IntPtr.Zero || window == IntPtr.Zero) return;
            try
            {
                var ev = new XEvent();
                ev.client.type = ClientMessage;
                ev.client.send_event = 1;
                ev.client.display = d;
                ev.client.window = window;
                ev.client.message_type = XInternAtom(d, "_NET_ACTIVE_WINDOW", 0);
                ev.client.format = 32;
                ev.client.l0 = (IntPtr)2;
                XSendEvent(d, XDefaultRootWindow(d), 0, (IntPtr)(SubstructureRedirectMask | SubstructureNotifyMask), &ev);
                XFlush(d);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        // ---- the global shortcut ------------------------------------------

        public sealed class Hotkey : IDisposable
        {
            private readonly IntPtr d;
            private readonly int keycode;
            private readonly uint modifiers;
            private readonly Action pressed;
            private volatile bool stopping;

            private Hotkey(IntPtr d, int keycode, uint modifiers, Action pressed)
            {
                this.d = d;
                this.keycode = keycode;
                this.modifiers = modifiers;
                this.pressed = pressed;
            }

            // Grabs the key on the whole screen. Null if that isn't possible
            // (no X server) or another app already has it (inUse).
            public static Hotkey Register(uint keysym, uint modifiers, Action pressed, out bool inUse)
            {
                inUse = false;
                if (!Session.HasX11) return null;
                IntPtr d = IntPtr.Zero;
                try
                {
                    d = XOpenDisplay(IntPtr.Zero);
                    if (d == IntPtr.Zero) return null;
                    int code = XKeysymToKeycode(d, (IntPtr)keysym);
                    if (code == 0)
                    {
                        XCloseDisplay(d);
                        return null;
                    }
                    IntPtr root = XDefaultRootWindow(d);

                    // Catch BadAccess (the key is taken) while grabbing, then put
                    // back whichever handler was there (Avalonia's).
                    errorDisplay = d;
                    errorsSeen = 0;
                    IntPtr previous = XSetErrorHandler((IntPtr)(delegate* unmanaged<IntPtr, XErrorEvent*, int>)&OnError);
                    foreach (uint extra in Locks)
                    {
                        XGrabKey(d, code, modifiers | extra, root, 0, GrabModeAsync, GrabModeAsync);
                    }
                    XSync(d, 0);
                    XSetErrorHandler(previous);
                    errorDisplay = IntPtr.Zero;
                    if (errorsSeen > 0)
                    {
                        foreach (uint extra in Locks) XUngrabKey(d, code, modifiers | extra, root);
                        XCloseDisplay(d);
                        inUse = true;
                        return null;
                    }

                    // Holding the keys down sends one press, not a stream of them.
                    int supported;
                    XkbSetDetectableAutoRepeat(d, 1, &supported);
                    XFlush(d);

                    var hotkey = new Hotkey(d, code, modifiers, pressed);
                    var thread = new Thread(hotkey.Loop);
                    thread.IsBackground = true;
                    thread.Name = "Shortcut";
                    thread.Start();
                    return hotkey;
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    if (d != IntPtr.Zero)
                    {
                        try
                        {
                            XCloseDisplay(d);
                        }
                        catch (Exception)
                        {
                        }
                    }
                    return null;
                }
            }

            // With and without Caps Lock and Num Lock.
            private static readonly uint[] Locks = { 0, LockMask, Mod2Mask, LockMask | Mod2Mask };

            private void Loop()
            {
                const uint relevant = ShiftMask | ControlMask | Mod1Mask | Mod4Mask;
                bool down = false;
                var ev = new XEvent();
                var fd = new PollFd();
                fd.fd = XConnectionNumber(d);
                fd.events = 1; // POLLIN
                while (!stopping)
                {
                    PollFd p = fd;
                    poll(&p, 1, 400);
                    while (!stopping && XPending(d) > 0)
                    {
                        XNextEvent(d, &ev);
                        if (ev.type == KeyPress && ev.key.keycode == keycode && (ev.key.state & relevant) == modifiers)
                        {
                            if (!down) Dispatcher.UIThread.Post(pressed);
                            down = true;
                        }
                        else if (ev.type == KeyRelease && ev.key.keycode == keycode)
                        {
                            down = false;
                        }
                    }
                }
                try
                {
                    IntPtr root = XDefaultRootWindow(d);
                    foreach (uint extra in Locks) XUngrabKey(d, keycode, modifiers | extra, root);
                    XCloseDisplay(d);
                }
                catch (Exception)
                {
                }
            }

            public void Dispose()
            {
                stopping = true;
            }
        }
    }
}
