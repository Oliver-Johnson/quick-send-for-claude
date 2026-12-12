// ---------------------------------------------------------------------------
// Claude Quick Send
//
// A small floating box for sending instructions to Claude Code without leaving
// what you're reading. Press the shortcut (Ctrl+Alt+Q by default), type an
// instruction, press Enter. The box hides, focus goes back to the window you
// were in, and Claude Code runs in the background in the folder you picked:
//
//     claude -p --continue   (or without --continue if "New session" is on)
//
// The instruction is passed on stdin, so quotes and special characters are
// safe. Each run writes a log (your instruction, Claude's reply, any errors) to
// %APPDATA%\ClaudeQuickSend\logs.
//
// Claude is asked to end each reply with a short <response> block in the
// format that suits it (brief, before/after, changelog, answer, findings or a
// question; see ReplyFormats in Replies.cs). When it finishes, a bubble shows
// the headline, and a panel shows the rest, including the exact before and
// after of every edit, read from Claude Code's stream-json output.
//
// The box is WPF built in code (no XAML), styled as smoked glass with a bright
// rim, a soft shadow and springy buttons. It opens on the
// display you're working on, at the same spot on each display.
//
// Build with build.bat (uses the C# compiler that ships inside Windows, so
// nothing needs installing). Written for C# 5 / .NET Framework 4.8 on purpose.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Shapes = System.Windows.Shapes;

// WPF only switches on per-display scaling for apps that say they target 4.6.2+.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace ClaudeQuickSend
{
    // -----------------------------------------------------------------------
    // Settings you might want to tweak. Rebuild after changing.
    // -----------------------------------------------------------------------
    internal static class Settings
    {
        // Show/hide shortcut. Modifiers: Native.MOD_CONTROL, MOD_ALT, MOD_SHIFT,
        // MOD_WIN. The key is a virtual-key code ('Q' = 0x51).
        // (Ctrl+Alt+Space belongs to the Claude desktop app's quick entry box.)
        public const uint HotkeyModifiers = Native.MOD_CONTROL | Native.MOD_ALT;
        public const uint HotkeyKey = 0x51;
        public const string HotkeyLabel = "Ctrl+Alt+Q";

        // Where Claude Code is. Leave empty to find it automatically: on PATH, in
        // the usual install folders, then the copy inside the Claude desktop app.
        // Or give the full path, e.g. @"C:\Users\me\.local\bin\claude.exe".
        public const string ClaudePath = "";

        // What Claude may do without asking. File edits are accepted automatically
        // (--permission-mode acceptEdits); these are the extra tools it may use.
        // Anything else is refused; the reply panel says so and has an Allow
        // button, which adds to %APPDATA%\ClaudeQuickSend\allowed-tools.txt.
        public const string AllowedTools =
            "Read,Edit,Write,Glob,Grep," +
            "Bash(latexmk:*),Bash(pdflatex:*),Bash(xelatex:*),Bash(lualatex:*)," +
            "Bash(bibtex:*),Bash(biber:*)";

        // Anything else to add to the command, e.g. "--model sonnet".
        public const string ExtraArgs = "";

        // Hide the box after sending and return focus to the previous window.
        public static readonly bool HideAfterSend = true;

        // Show the reply bubble when each instruction finishes successfully.
        // (Failures always show one.)
        public static readonly bool NotifyWhenDone = true;

        // Ask Claude to choose how to present each reply (a short summary,
        // before/after, a changelog, an answer, a list of findings or a
        // question with options). Off: the bubble shows the first sentence of
        // Claude's reply, and the before/after still works.
        public static readonly bool AskForReplyFormat = true;

        // How long the bubble stays, in seconds. It stays while the mouse is
        // over it. A question with options waits longer.
        public const int BubbleSeconds = 14;
        public const int QuestionBubbleSeconds = 45;

        public const int MaxRecentFolders = 8;

        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "ClaudeQuickSend";
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "ClaudeQuickSend_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("Claude Quick Send is already running. Press " + Settings.HotkeyLabel +
                        " or click its tray icon to open it.", "Claude Quick Send",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Forms.Application.EnableVisualStyles();
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                // A slip in the box is written to errors.log rather than ending the app.
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Log(e.Exception);
                    e.Handled = true;
                };
                bool quiet = Array.IndexOf(args, "--startup") >= 0;
                TrayApp tray = null;
                app.Startup += delegate { tray = new TrayApp(quiet); };
                app.Run();
                if (tray != null) tray.Dispose();
                GC.KeepAlive(mutex);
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

    internal static class Paths
    {
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeQuickSend");
        public static readonly string LogDir = Path.Combine(DataDir, "logs");
        public static readonly string StateFile = Path.Combine(DataDir, "state.txt");
        public static readonly string ErrorLog = Path.Combine(DataDir, "errors.log");

        public static string FolderName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return name.Length > 0 ? name : path;
        }

        public static string ParentPath(string path)
        {
            try
            {
                string parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
                return parent ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        // The end of the parent path, which is the part that tells folders
        // apart: "...\Thesis\Chapter 2" rather than "C:\Users\me\Documents\...".
        public static string ShortParent(string path, int keep)
        {
            string parent = ParentPath(path);
            string[] parts = parent.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= keep + 1) return parent;
            return "\u2026\\" + string.Join("\\", parts, parts.Length - keep, keep);
        }
    }

    // -----------------------------------------------------------------------
    // Tools Claude may use without asking: Settings.AllowedTools, plus rules
    // added with the reply panel's Allow button, kept one per line in
    // %APPDATA%\ClaudeQuickSend\allowed-tools.txt (read on every run).
    // -----------------------------------------------------------------------
    internal static class Permissions
    {
        public static readonly string FilePath = Path.Combine(Paths.DataDir, "allowed-tools.txt");

        // A rule that fits in the comma-separated --allowedTools argument: a
        // tool name, optionally with a pattern in brackets, without spaces,
        // commas or quotes.
        private static readonly Regex RuleRx = new Regex(@"^[A-Za-z_][\w-]*(\([^\s,""'()]+\))?$");

        private const string Header =
            "# Extra tools Claude may use without asking, one rule per line. The reply\r\n" +
            "# panel's Allow button adds them here; delete a line to take one back.\r\n" +
            "# They're added to Settings.AllowedTools in ClaudeQuickSend.cs on every run.\r\n" +
            "# Bash(python:*) lets Claude run any python command, so only allow what\r\n" +
            "# you're happy for it to run without asking.\r\n" +
            "\r\n";

        public static string AllowedTools()
        {
            List<string> all = Builtin();
            foreach (string rule in Added())
            {
                if (!all.Contains(rule)) all.Add(rule);
            }
            return string.Join(",", all.ToArray());
        }

        public static List<string> Added()
        {
            var rules = new List<string>();
            try
            {
                if (!File.Exists(FilePath)) return rules;
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (RuleRx.IsMatch(line) && !rules.Contains(line)) rules.Add(line);
                }
            }
            catch (Exception)
            {
            }
            return rules;
        }

        private static List<string> Builtin()
        {
            var rules = new List<string>();
            foreach (string part in Settings.AllowedTools.Split(','))
            {
                if (part.Trim().Length > 0) rules.Add(part.Trim());
            }
            return rules;
        }

        public static bool IsAllowed(string rule)
        {
            return Builtin().Contains(rule) || Added().Contains(rule);
        }

        public static void Add(IEnumerable<string> rules)
        {
            try
            {
                EnsureFile();
                List<string> have = Added();
                var sb = new StringBuilder();
                foreach (string rule in rules)
                {
                    if (!RuleRx.IsMatch(rule) || have.Contains(rule) || Builtin().Contains(rule)) continue;
                    sb.Append(rule).Append("\r\n");
                    have.Add(rule);
                }
                if (sb.Length > 0) File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }

        public static void EnsureFile()
        {
            Directory.CreateDirectory(Paths.DataDir);
            if (!File.Exists(FilePath)) File.WriteAllText(FilePath, Header, new UTF8Encoding(false));
        }

        // The rules that would have let a refused call run.
        public static List<string> RulesFor(string tool, Dictionary<string, object> input)
        {
            var rules = new List<string>();
            if (tool == "Bash" || tool == "PowerShell")
            {
                foreach (string word in CommandWords(Json.Str(input, "command") ?? ""))
                {
                    Offer(rules, tool + "(" + word + ":*)");
                }
            }
            else if (tool == "WebFetch")
            {
                Uri uri;
                string url = Json.Str(input, "url");
                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out uri)) Offer(rules, "WebFetch(domain:" + uri.Host + ")");
            }
            else
            {
                Offer(rules, tool);
            }
            return rules;
        }

        // "cd and python" for Bash(cd:*) and Bash(python:*); "3 tools" if
        // that would be long.
        public static string Describe(List<string> rules)
        {
            var names = new List<string>();
            foreach (string rule in rules)
            {
                Match m = Regex.Match(rule, @"^\w+\((?:domain:)?([^:)]+)(?::\*)?\)$");
                names.Add(m.Success ? m.Groups[1].Value : rule);
            }
            string text = names.Count == 1 ? names[0]
                        : string.Join(", ", names.GetRange(0, names.Count - 1).ToArray()) + " and " + names[names.Count - 1];
            return text.Length <= 24 ? text : rules.Count + " tools";
        }

        private static void Offer(List<string> rules, string rule)
        {
            if (RuleRx.IsMatch(rule) && !rules.Contains(rule) && !IsAllowed(rule)) rules.Add(rule);
        }

        // The program each part of a command line runs:
        // cd "a b" && python run.py 2>&1 | tee out.txt  gives cd, python, tee.
        public static List<string> CommandWords(string command)
        {
            var words = new List<string>();
            foreach (string part in SplitCommands(command))
            {
                string word = FirstWord(part);
                if (word != null && !words.Contains(word)) words.Add(word);
            }
            return words;
        }

        private static List<string> SplitCommands(string command)
        {
            var parts = new List<string>();
            var current = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    current.Append(c);
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    quote = c;
                    current.Append(c);
                    continue;
                }
                bool redirect = c == '&' && ((i > 0 && command[i - 1] == '>') || (i + 1 < command.Length && command[i + 1] == '>'));
                if (!redirect && (c == ';' || c == '\n' || c == '|' || c == '&'))
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            parts.Add(current.ToString());
            return parts;
        }

        // The command word, after any VAR=value settings. Null if there isn't
        // one, or it can't be written as a rule (it has spaces or quotes).
        private static string FirstWord(string part)
        {
            string p = part.Trim().TrimStart('(', '{').Trim();
            while (p.Length > 0)
            {
                string token;
                int end;
                if (p[0] == '"' || p[0] == '\'')
                {
                    end = p.IndexOf(p[0], 1);
                    if (end < 0) return null;
                    token = p.Substring(1, end - 1);
                    end++;
                }
                else
                {
                    end = 0;
                    while (end < p.Length && !char.IsWhiteSpace(p[end])) end++;
                    token = p.Substring(0, end);
                }
                if (Regex.IsMatch(token, @"^[A-Za-z_]\w*=")) // VAR=value before the command
                {
                    p = p.Substring(end).Trim();
                    continue;
                }
                if (token.Length == 0 || token.IndexOfAny(new[] { ' ', '"', '\'', ',', '(', ')' }) >= 0) return null;
                return token;
            }
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // Remembered folders and where the box sits (%APPDATA%\ClaudeQuickSend\state.txt)
    // -----------------------------------------------------------------------
    internal sealed class AppState
    {
        public readonly List<string> Recent = new List<string>();

        // Where the box sits on a display, as a fraction of the free space across
        // and down: 1,1 is the bottom-right corner. The same spot is used on
        // whichever display you're working on.
        public double PlaceX = 1, PlaceY = 1;

        // The reply panel shows edits as one text with tracked changes rather
        // than the old text above the new.
        public bool TrackChanges;

        public string CurrentFolder
        {
            get { return Recent.Count > 0 ? Recent[0] : null; }
        }

        public static AppState Load()
        {
            var state = new AppState();
            try
            {
                if (!File.Exists(Paths.StateFile)) return state;
                foreach (string line in File.ReadAllLines(Paths.StateFile, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "folder")
                    {
                        if (value.Length > 0 && Directory.Exists(value) && IndexOf(state.Recent, value) < 0)
                        {
                            state.Recent.Add(value);
                        }
                    }
                    else if (key == "place")
                    {
                        string[] parts = value.Split(',');
                        double x, y;
                        if (parts.Length == 2 &&
                            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                        {
                            state.PlaceX = Clamp01(x);
                            state.PlaceY = Clamp01(y);
                        }
                    }
                    else if (key == "diffview")
                    {
                        state.TrackChanges = value == "tracked";
                    }
                }
            }
            catch (Exception)
            {
            }
            return state;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                var sb = new StringBuilder();
                sb.AppendLine("place=" + PlaceX.ToString("0.####", CultureInfo.InvariantCulture) + "," +
                              PlaceY.ToString("0.####", CultureInfo.InvariantCulture));
                sb.AppendLine("diffview=" + (TrackChanges ? "tracked" : "stacked"));
                foreach (string folder in Recent)
                {
                    sb.AppendLine("folder=" + folder);
                }
                File.WriteAllText(Paths.StateFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public void UseFolder(string folder)
        {
            int i;
            while ((i = IndexOf(Recent, folder)) >= 0)
            {
                Recent.RemoveAt(i);
            }
            Recent.Insert(0, folder);
            while (Recent.Count > Settings.MaxRecentFolders)
            {
                Recent.RemoveAt(Recent.Count - 1);
            }
            Save();
        }

        public static double Clamp01(double v)
        {
            return v < 0 ? 0 : (v > 1 ? 1 : v);
        }

        private static int IndexOf(List<string> list, string folder)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }
    }

    // -----------------------------------------------------------------------
    // One instruction, and the code that runs Claude Code for it
    // -----------------------------------------------------------------------
    internal enum JobProblem
    {
        None,
        NotFound,   // no Claude Code to run
        SignIn      // Claude Code ran but isn't signed in
    }

    internal sealed class Job
    {
        public string Folder;
        public string Text;
        public bool Continue;
        public bool FellBackToNewSession;
        public string LogPath;
        public string ClaudePath;
        public int ExitCode;
        public JobProblem Problem;
        public Reply Reply;                // what Claude sent back, once it's finished
        public volatile string Activity;   // what Claude is doing now, e.g. "Editing intro.tex"
        public Action Progress;            // called on the worker thread when Activity changes
        public string Mode;                // how the output was read, for the log
    }

    internal static class ClaudeRunner
    {
        public const int NotFoundCode = 9009; // what cmd.exe returns for an unknown command

        // How much of the newer command line to use. An older Claude Code that
        // doesn't know an option fails with "unknown option", and the run is
        // tried again one step down.
        private const int PlainText = 0;      // the reply as text
        private const int Stream = 1;         // stream-json: progress and the exact edits
        private const int WithPrompt = 2;     // ... and the reply-format instructions
        private const int Everything = 3;     // ... used even in sessions that began without them

        public static void Run(Job job)
        {
            DateTime started = DateTime.Now;
            string output, errors;
            int code;
            ClaudeStream stream;
            int level = Settings.AskForReplyFormat ? Everything : Stream;
            bool useContinue = job.Continue;

            while (true)
            {
                Execute(job, useContinue, level, out output, out errors, out code, out stream);
                if (code != 0 && level > PlainText && (Has(errors, "unknown option") || Has(output, "unknown option")))
                {
                    level--;
                    continue;
                }
                // Nothing to continue in this folder yet: start a session instead.
                if (code != 0 && useContinue &&
                    (Has(output, "No conversation found") || Has(errors, "No conversation found")))
                {
                    job.FellBackToNewSession = true;
                    useContinue = false;
                    continue;
                }
                break;
            }
            job.Mode = level == PlainText ? "plain text (this Claude Code is too old for stream-json)"
                     : level == Stream ? (Settings.AskForReplyFormat
                         ? "stream-json, without reply formats (this Claude Code doesn't support them)"
                         : "stream-json, reply formats switched off")
                     : "stream-json with reply formats";

            job.ExitCode = code;
            try
            {
                job.Reply = stream.Finish(output);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                job.Reply = new Reply();
                job.Reply.Text = output.Trim();
                job.Reply.Headline = ResponseBlock.FirstSentence(output);
            }
            job.Reply.Folder = job.Folder;

            if (code != 0)
            {
                if (code == NotFoundCode || Has(errors, "is not recognized as an internal or external command"))
                {
                    job.Problem = JobProblem.NotFound;
                }
                else if (LooksLikeSignInProblem(output) || LooksLikeSignInProblem(errors))
                {
                    job.Problem = JobProblem.SignIn;
                }
            }
            WriteLog(job, started, output, errors);
        }

        private static bool LooksLikeSignInProblem(string text)
        {
            return Has(text, "Failed to authenticate") || Has(text, "auth login") ||
                   Has(text, "Not logged in") || Has(text, "Invalid API key") ||
                   Has(text, "OAuth token has expired");
        }

        private static void Execute(Job job, bool useContinue, int level,
            out string output, out string errors, out int code, out ClaudeStream stream)
        {
            output = "";
            errors = "";
            code = NotFoundCode;
            job.Activity = null;
            stream = new ClaudeStream(job.Folder, delegate(string what)
            {
                job.Activity = what;
                Action progress = job.Progress;
                if (progress != null) progress();
            });

            string claude = ClaudeLocator.Find();
            job.ClaudePath = claude;
            if (claude == null)
            {
                errors = "Couldn't find Claude Code (claude.exe) on PATH, in the usual install folders " +
                         "or inside the Claude desktop app.";
                return;
            }

            string args = "-p " + (useContinue ? "--continue " : "") +
                          "--permission-mode acceptEdits --allowedTools \"" + Permissions.AllowedTools() + "\"";
            if (level >= Stream)
            {
                args += " --output-format stream-json --verbose";
            }
            if (level >= WithPrompt)
            {
                string prompt = ReplyFormats.WritePromptFile();
                if (prompt != null)
                {
                    args += " --append-system-prompt-file \"" + prompt + "\"";
                    // Claude Code normally keeps a session's first system prompt
                    // for good; this makes a session that began before the
                    // reply formats (or before they last changed) use them too.
                    if (level >= Everything) args += " --system-prompt-snapshot off";
                }
            }
            if (Settings.ExtraArgs.Length > 0)
            {
                args += " " + Settings.ExtraArgs;
            }

            ProcessStartInfo psi;
            string ext = Path.GetExtension(claude).ToLowerInvariant();
            if (ext == ".cmd" || ext == ".bat")
            {
                // A batch file (an npm install) has to go through cmd. With /s, cmd
                // strips the outer pair of quotes and runs the rest as written.
                string comspec = Environment.GetEnvironmentVariable("ComSpec");
                if (string.IsNullOrEmpty(comspec)) comspec = "cmd.exe";
                psi = new ProcessStartInfo(comspec, "/d /s /c \"\"" + claude + "\" " + args + "\"");
            }
            else
            {
                psi = new ProcessStartInfo(claude, args);
            }
            psi.WorkingDirectory = job.Folder;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            var err = new StringBuilder();
            code = -1;
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = psi;
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null)
                        {
                            lock (err) err.AppendLine(e.Data);
                        }
                    };
                    p.Start();
                    p.BeginErrorReadLine();

                    // Write the instruction as UTF-8 bytes, whatever the console code page is.
                    try
                    {
                        byte[] bytes = new UTF8Encoding(false).GetBytes(job.Text);
                        Stream stdin = p.StandardInput.BaseStream;
                        stdin.Write(bytes, 0, bytes.Length);
                        stdin.Flush();
                        p.StandardInput.Close();
                    }
                    catch (IOException)
                    {
                        // The process exited before reading its input; its output says why.
                    }

                    // Read as it arrives, so the box can say what Claude is doing.
                    var text = new StringBuilder();
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        text.AppendLine(line);
                        if (level >= Stream) stream.Feed(line);
                    }
                    output = text.ToString();
                    p.WaitForExit();
                    code = p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                lock (err) err.AppendLine("Couldn't run Claude Code: " + ex.Message);
            }
            lock (err) errors = err.ToString();
        }

        private static void WriteLog(Job job, DateTime started, string output, string errors)
        {
            try
            {
                Directory.CreateDirectory(Paths.LogDir);
                string stem = Path.Combine(Paths.LogDir, started.ToString("yyyy-MM-dd_HH-mm-ss"));
                string path = stem + ".log";
                for (int n = 2; File.Exists(path); n++)
                {
                    path = stem + "_" + n + ".log";
                }
                job.LogPath = path;
                Reply reply = job.Reply ?? new Reply();
                reply.LogPath = path;

                string session = !job.Continue ? "new session"
                    : job.FellBackToNewSession ? "new session (nothing to continue in this folder yet)"
                    : "continued (--continue)";
                if (!string.IsNullOrEmpty(reply.SessionId)) session += ", " + reply.SessionId;

                var sb = new StringBuilder();
                sb.AppendLine("Folder:   " + job.Folder);
                sb.AppendLine("Claude:   " + (job.ClaudePath ?? "(not found)"));
                sb.AppendLine("Started:  " + started.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("Finished: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("Session:  " + session);
                sb.AppendLine("Output:   " + (job.Mode ?? ""));
                if (reply.Turns > 0 && reply.CostUsd >= 0)
                {
                    sb.AppendLine("Usage:    " + reply.Turns + (reply.Turns == 1 ? " turn" : " turns") + ", about $" +
                                  reply.CostUsd.ToString("0.000", CultureInfo.InvariantCulture) +
                                  " at API prices");
                }
                sb.AppendLine("Exit code: " + job.ExitCode + (job.ExitCode == 0 ? " (ok)" : ""));
                sb.AppendLine();
                sb.AppendLine("--- You ---");
                sb.AppendLine(job.Text);
                sb.AppendLine();
                sb.AppendLine("--- Claude ---");
                string said = reply.Text.Trim();
                sb.AppendLine(said.Length > 0 ? said : reply.Structured ? "(Everything Claude said is in the reply below.)" : "(no reply)");
                sb.AppendLine();
                sb.AppendLine("--- Reply as shown ---");
                sb.AppendLine(ReplyText.Render(reply));
                if (reply.StreamRead && !reply.GotResult && output.Trim().Length > 0)
                {
                    // The run stopped part-way: keep the end of what it wrote.
                    string tail = output.TrimEnd();
                    if (tail.Length > 6000) tail = "..." + tail.Substring(tail.Length - 6000);
                    sb.AppendLine();
                    sb.AppendLine("--- End of Claude Code's output ---");
                    sb.AppendLine(tail);
                }
                if (errors.Trim().Length > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("--- Errors ---");
                    sb.AppendLine(errors.TrimEnd());
                }
                if (job.Problem == JobProblem.NotFound)
                {
                    sb.AppendLine();
                    sb.AppendLine("Couldn't find Claude Code. Install it (see README.md), or set");
                    sb.AppendLine("Settings.ClaudePath to the full path of claude.exe and rebuild.");
                }
                else if (job.Problem == JobProblem.SignIn)
                {
                    sb.AppendLine();
                    sb.AppendLine("Claude Code isn't signed in for use outside the desktop app.");
                    sb.AppendLine("Open PowerShell, run this and follow the sign-in page it opens:");
                    sb.AppendLine();
                    sb.AppendLine("    & \"" + job.ClaudePath + "\" auth login");
                    sb.AppendLine();
                    sb.AppendLine("Then send the instruction again.");
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception)
            {
            }
        }

        private static bool Has(string text, string what)
        {
            return text != null && text.IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    // -----------------------------------------------------------------------
    // Finding Claude Code. Looked up for every run, so a new install or a
    // desktop app update is picked up without restarting.
    // -----------------------------------------------------------------------
    internal static class ClaudeLocator
    {
        // Full path to claude.exe (or claude.cmd), or null if there isn't one.
        public static string Find()
        {
            if (Settings.ClaudePath.Length > 0)
            {
                return File.Exists(Settings.ClaudePath) ? Settings.ClaudePath : null;
            }

            // 1. On PATH (a normal install puts it there).
            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string entry in pathVar.Split(';'))
            {
                string dir = entry.Trim().Trim('"');
                if (dir.Length == 0) continue;
                foreach (string name in new[] { "claude.exe", "claude.cmd" })
                {
                    string candidate = SafeCombine(dir, name);
                    if (candidate != null && File.Exists(candidate)) return candidate;
                }
            }

            // 2. The usual install folders, for when PATH hasn't caught up yet
            //    (the app keeps the PATH it started with).
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] usual =
            {
                Path.Combine(home, @".local\bin\claude.exe"),
                Path.Combine(roaming, @"npm\claude.cmd"),
                Path.Combine(home, @".claude\local\claude.cmd")
            };
            foreach (string candidate in usual)
            {
                if (File.Exists(candidate)) return candidate;
            }

            // 3. The copy that comes with the Claude desktop app, newest version:
            //    ...\Claude-Data\<app id>\claude-code\<version>\<build>\claude.exe
            var roots = new List<string>();
            string dataDir = Path.Combine(local, "Claude-Data");
            try
            {
                if (Directory.Exists(dataDir))
                {
                    foreach (string appDir in Directory.GetDirectories(dataDir))
                    {
                        roots.Add(Path.Combine(appDir, "claude-code"));
                    }
                }
            }
            catch (Exception)
            {
            }
            roots.Add(Path.Combine(roaming, @"Claude\claude-code"));
            return NewestIn(roots);
        }

        private static string NewestIn(List<string> roots)
        {
            string best = null;
            Version bestVersion = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string versionDir in Directory.GetDirectories(root))
                    {
                        Version version;
                        if (!Version.TryParse(Path.GetFileName(versionDir), out version))
                        {
                            version = new Version(0, 0);
                        }
                        foreach (string exe in Directory.GetFiles(versionDir, "claude.exe", SearchOption.AllDirectories))
                        {
                            DateTime time = File.GetLastWriteTimeUtc(exe);
                            int order = bestVersion == null ? 1 : version.CompareTo(bestVersion);
                            if (order > 0 || (order == 0 && time > bestTime))
                            {
                                best = exe;
                                bestVersion = version;
                                bestTime = time;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
            return best;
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

    // -----------------------------------------------------------------------
    // Tray icon, queue and background worker
    // -----------------------------------------------------------------------
    internal sealed class TrayApp : IDisposable, IReplyHost
    {
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ContextMenuStrip menu;
        private readonly Drawing.Icon trayIcon;
        private readonly IntPtr trayIconHandle;
        private readonly AppState state;
        private readonly QuickSendWindow box;
        private readonly Forms.ToolStripMenuItem startupItem;
        private readonly BlockingCollection<Job> queue = new BlockingCollection<Job>();
        private readonly Thread worker;

        private int pending;               // queued + running
        private volatile Job current;      // the one running now
        private string lastResult;
        private bool lastResultIsError;
        private string lastLog;
        private Reply lastReply;
        private ReplyBubble bubble;
        private ReplyPanel panel;
        private bool disposed;

        public TrayApp(bool quietStart)
        {
            state = AppState.Load();
            box = new QuickSendWindow(state);
            box.SendRequested += OnSendRequested;
            box.OpenReplyRequested += ShowLastReply;
            box.Opened += delegate
            {
                if (bubble != null) bubble.Reposition(); // out of the box's way
            };
            box.Initialise(); // creates the window handle and registers the shortcut

            menu = new Forms.ContextMenuStrip();
            var title = new Forms.ToolStripMenuItem("Claude Quick Send");
            title.Enabled = false;
            var openItem = new Forms.ToolStripMenuItem("Open", null, delegate { box.ToggleVisible(); });
            openItem.ShortcutKeyDisplayString = Settings.HotkeyLabel;
            var replyItem = new Forms.ToolStripMenuItem("Show last reply", null, delegate { ShowLastReply(); });
            var logItem = new Forms.ToolStripMenuItem("Open latest log", null, delegate { OpenLatestLog(); });
            var logsItem = new Forms.ToolStripMenuItem("Open logs folder", null, delegate { OpenLogsFolder(); });
            var allowedItem = new Forms.ToolStripMenuItem("Allowed tools\u2026", null, delegate { OpenAllowedTools(); });
            allowedItem.ToolTipText = "Tools added with the reply panel's Allow button. Delete a line to take one back.";
            startupItem = new Forms.ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            startupItem.Checked = IsStartupEnabled();
            var exitItem = new Forms.ToolStripMenuItem("Exit", null, delegate { TryExit(); });
            menu.Items.AddRange(new Forms.ToolStripItem[]
            {
                title, new Forms.ToolStripSeparator(), openItem, replyItem, logItem, logsItem, allowedItem, startupItem,
                new Forms.ToolStripSeparator(), exitItem
            });

            trayIconHandle = CreateTrayIconHandle();
            trayIcon = Drawing.Icon.FromHandle(trayIconHandle);

            tray = new Forms.NotifyIcon();
            tray.Icon = trayIcon;
            tray.Text = "Claude Quick Send";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) box.ToggleVisible();
            };
            tray.BalloonTipClicked += delegate { OpenLatestLog(); };

            if (!box.HotkeyRegistered)
            {
                tray.ShowBalloonTip(6000, "Shortcut unavailable",
                    Settings.HotkeyLabel + " is already used by another app. Click this tray icon to open the box, " +
                    "or change the shortcut in Settings and rebuild.", Forms.ToolTipIcon.Warning);
            }
            else if (!quietStart)
            {
                tray.ShowBalloonTip(4000, "Claude Quick Send is running",
                    "Press " + Settings.HotkeyLabel + " to send Claude an instruction.", Forms.ToolTipIcon.None);
            }

            worker = new Thread(WorkerLoop);
            worker.IsBackground = true;
            worker.Name = "ClaudeRunner";
            worker.Start();

            UpdateStatus();
        }

        // ---- jobs ---------------------------------------------------------

        private void OnSendRequested(Job job)
        {
            job.Progress = delegate { Post(UpdateStatus); };
            Interlocked.Increment(ref pending);
            queue.Add(job);
            UpdateStatus();
        }

        private void WorkerLoop()
        {
            foreach (Job job in queue.GetConsumingEnumerable())
            {
                current = job;
                Post(UpdateStatus);
                try
                {
                    ClaudeRunner.Run(job);
                }
                catch (Exception)
                {
                    job.ExitCode = -1;
                }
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
                    reply.Headline = "Couldn't find Claude Code on this PC.";
                    reply.Details = "Install it, or set Settings.ClaudePath to the full path of claude.exe and rebuild. " +
                                    "The log has the details.";
                }
                else if (job.Problem == JobProblem.SignIn)
                {
                    lastResult = "Claude Code needs you to sign in. Click Reply.";
                    reply.Format = ReplyFormat.Brief;
                    reply.Headline = "Claude Code needs you to sign in.";
                    reply.Details = "The log has the command to run in PowerShell. Then send the instruction again.";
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
                           : name + ": " + char.ToLowerInvariant(what[0]) + what.Substring(1)) + "\u2026" +
                       (n > 1 ? "  (+" + (n - 1) + " queued)" : "");
                busy = true;
            }
            else if (n > 0)
            {
                text = "Starting\u2026";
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

            string tip = "Claude Quick Send: " + text;
            if (tip.Length > 63) tip = tip.Substring(0, 60) + "...";
            tray.Text = tip;
        }

        private void Post(Action action)
        {
            try
            {
                box.Dispatcher.BeginInvoke(action);
            }
            catch (Exception)
            {
            }
        }

        // ---- replies (IReplyHost) ------------------------------------------

        public AppState State
        {
            get { return state; }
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
            if (lastReply != null) ShowPanel(lastReply);
            else OpenLatestLog();
        }

        public void ShowPanel(Reply reply)
        {
            if (bubble != null) bubble.FadeAway();
            if (panel != null) panel.FadeAway();
            if (box.IsVisible) box.HideAndRestore();
            var shown = new ReplyPanel(reply, this);
            panel = shown;
            shown.Closed += delegate
            {
                if (panel == shown) panel = null;
            };
            shown.Open();
        }

        public void OpenLog(Reply reply)
        {
            OpenLogFile(reply != null && reply.LogPath != null ? reply.LogPath : lastLog);
        }

        // An option or a suggested next step, sent as a new instruction in the
        // same folder and session.
        public void SendFollowUp(Reply reply, string instruction)
        {
            if (reply.Folder == null || !Directory.Exists(reply.Folder))
            {
                box.SetStatus("That folder no longer exists.", false, true);
                return;
            }
            var job = new Job();
            job.Folder = reply.Folder;
            job.Text = instruction;
            job.Continue = true;
            OnSendRequested(job);
        }

        public void AnswerInBox(Reply reply)
        {
            box.ShowFor(reply.Folder);
        }

        public bool TryGetBoxRect(out Native.RECT rect)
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
                Process.Start("notepad.exe", "\"" + Permissions.FilePath + "\"");
            }
            catch (Exception)
            {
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
            try
            {
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch (Exception)
            {
            }
        }

        private static void OpenLogsFolder()
        {
            try
            {
                Directory.CreateDirectory(Paths.LogDir);
                Process.Start("explorer.exe", "\"" + Paths.LogDir + "\"");
            }
            catch (Exception)
            {
            }
        }

        // ---- startup and exit ---------------------------------------------

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Settings.RunKeyPath, false))
                {
                    return key != null && key.GetValue(Settings.RunValueName) != null;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void ToggleStartup()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Settings.RunKeyPath))
                {
                    if (key.GetValue(Settings.RunValueName) != null)
                    {
                        key.DeleteValue(Settings.RunValueName, false);
                    }
                    else
                    {
                        string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue(Settings.RunValueName, "\"" + exe + "\" --startup");
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't change the startup setting: " + ex.Message,
                    "Claude Quick Send", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            startupItem.Checked = IsStartupEnabled();
        }

        private void TryExit()
        {
            if (pending > 0)
            {
                MessageBoxResult answer = MessageBox.Show(
                    "Claude is still working on an instruction. If you exit now, the current one carries on " +
                    "in the background but anything queued after it is dropped, and you won't be notified.\n\nExit anyway?",
                    "Claude Quick Send", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;
            }
            queue.CompleteAdding();
            box.SaveState();
            box.Shutdown();
            tray.Visible = false;
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            trayIcon.Dispose();
            if (trayIconHandle != IntPtr.Zero)
            {
                Native.DestroyIcon(trayIconHandle);
            }
        }

        // An orange rounded square with a glassy rim and a white "send" arrow.
        private static IntPtr CreateTrayIconHandle()
        {
            int w = Math.Max(16, Forms.SystemInformation.SmallIconSize.Width);
            using (var bmp = new Drawing.Bitmap(w, w))
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                var r = new Drawing.RectangleF(0.5f, 0.5f, w - 1.5f, w - 1.5f);
                using (Drawing.Drawing2D.GraphicsPath path = RoundedRect(r, w * 0.26f))
                {
                    using (var fill = new Drawing.Drawing2D.LinearGradientBrush(r,
                        Drawing.Color.FromArgb(240, 150, 118), Drawing.Color.FromArgb(196, 98, 68), 90f))
                    {
                        g.FillPath(fill, path);
                    }
                    using (var rim = new Drawing.Pen(Drawing.Color.FromArgb(170, 255, 255, 255), Math.Max(1f, w / 16f)))
                    {
                        g.DrawPath(rim, path);
                    }
                }
                Drawing.PointF[] arrow =
                {
                    new Drawing.PointF(w * 0.28f, w * 0.25f),
                    new Drawing.PointF(w * 0.79f, w * 0.50f),
                    new Drawing.PointF(w * 0.28f, w * 0.75f),
                    new Drawing.PointF(w * 0.39f, w * 0.50f)
                };
                g.FillPolygon(Drawing.Brushes.White, arrow);
                return bmp.GetHicon();
            }
        }

        private static Drawing.Drawing2D.GraphicsPath RoundedRect(Drawing.RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new Drawing.Drawing2D.GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // -----------------------------------------------------------------------
    // Colours, fonts and glass brushes
    // -----------------------------------------------------------------------
    internal static class Theme
    {
        public static readonly FontFamily TextFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static readonly Color AccentColor = Color.FromRgb(217, 119, 87);
        public static readonly Color AccentLight = Color.FromRgb(238, 150, 118);
        public static readonly Color AccentDeep = Color.FromRgb(196, 98, 68);

        public static readonly Brush Fg = Solid(255, 255, 255, 255);
        public static readonly Brush Fg2 = Solid(190, 255, 255, 255);
        public static readonly Brush Fg3 = Solid(120, 255, 255, 255);
        public static readonly Brush Accent = Solid(255, 217, 119, 87);
        public static readonly Brush ErrorText = Solid(255, 255, 145, 135);
        public static readonly Brush Bead = Solid(34, 255, 255, 255);
        public static readonly Brush Well = Solid(85, 0, 0, 0);
        public static readonly Brush Divider = Solid(34, 255, 255, 255);
        // Nearly opaque, so the page you're reading doesn't show through the text.
        public static readonly Brush Smoked = Solid(240, 30, 30, 38);

        // Segoe Fluent Icons, written as escapes so the source stays plain ASCII.
        public const string GlyphFolder = "\uE8B7";
        public const string GlyphFolderOpen = "\uE838";
        public const string GlyphChevron = "\uE70D";
        public const string GlyphClose = "\uE711";
        public const string GlyphSend = "\uE725";
        public const string GlyphLog = "\uE8A5";
        public const string GlyphReply = "\uE8BD";
        public const string GlyphCheck = "\uE73E";

        public static SolidColorBrush Solid(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush Gradient(Point start, Point end, params object[] stops)
        {
            var brush = new LinearGradientBrush();
            brush.StartPoint = start;
            brush.EndPoint = end;
            for (int i = 0; i + 1 < stops.Length; i += 2)
            {
                brush.GradientStops.Add(new GradientStop((Color)stops[i], (double)stops[i + 1]));
            }
            brush.Freeze();
            return brush;
        }

        private static Color White(byte alpha)
        {
            return Color.FromArgb(alpha, 255, 255, 255);
        }

        // Outer rim: bright along the top where the light hits, fainter at the
        // sides, and a softer bounce of light along the bottom.
        public static Brush OuterRim()
        {
            return Gradient(new Point(0.2, 0), new Point(0.8, 1),
                White(235), 0.0, White(60), 0.35, White(30), 0.65, White(150), 1.0);
        }

        // Inner rim, one pixel in, gives the edge some thickness.
        public static Brush InnerRim()
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                White(70), 0.0, White(0), 0.3, White(0), 0.75, White(45), 1.0);
        }

        public static Brush Sheen()
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                White(62), 0.0, White(10), 0.45, White(0), 0.6, White(16), 1.0);
        }

        // A warm glow from the top-left corner, in the accent colour.
        public static Brush Tint()
        {
            return Gradient(new Point(0, 0), new Point(1, 1),
                Color.FromArgb(70, 217, 119, 87), 0.0, Color.FromArgb(0, 217, 119, 87), 0.65);
        }

        // The rim of a small glass bead (a button).
        public static Brush BeadRim()
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                White(150), 0.0, White(24), 0.55, White(70), 1.0);
        }

        public static Brush AccentFill()
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                Color.FromRgb(234, 140, 107), 0.0, Color.FromRgb(214, 114, 82), 0.5, Color.FromRgb(186, 88, 58), 1.0);
        }

        public static Brush AccentRim()
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                White(190), 0.0, White(40), 0.45, White(20), 0.7, White(90), 1.0);
        }

        // The glossy top half of a glass button, with a faint bounce of light
        // along the bottom.
        public static Brush Gloss(byte strength)
        {
            return Gradient(new Point(0, 0), new Point(0, 1),
                White(strength), 0.0, White((byte)(strength / 6)), 0.5, White(0), 0.62, White(18), 1.0);
        }

        public static TextBlock Label(string text, double size, FontWeight weight, Brush brush)
        {
            var t = new TextBlock();
            t.Text = text;
            t.FontFamily = size >= 15 ? DisplayFont : TextFont;
            t.FontSize = size;
            t.FontWeight = weight;
            t.Foreground = brush;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.TextWrapping = TextWrapping.NoWrap;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        public static TextBlock Glyph(string glyph, double size, Brush brush)
        {
            var t = new TextBlock();
            t.Text = glyph;
            t.FontFamily = IconFont;
            t.FontSize = size;
            t.Foreground = brush;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        // An icon followed by a word, centred: the inside of a button.
        public static FrameworkElement IconText(string glyph, string text, Brush iconBrush, Brush textBrush, bool bold)
        {
            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.VerticalAlignment = VerticalAlignment.Center;
            TextBlock icon = Glyph(glyph, 13, iconBrush);
            icon.Margin = new Thickness(0, 1, 8, 0);
            row.Children.Add(icon);
            TextBlock word = Label(text, 13, bold ? FontWeights.SemiBold : FontWeights.Normal, textBrush);
            word.Margin = new Thickness(0, 0, 0, 1);
            row.Children.Add(word);
            return row;
        }
    }

    internal static class Anim
    {
        public static void To(IAnimatable target, DependencyProperty property, double to, int ms, IEasingFunction ease)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
            a.EasingFunction = ease;
            target.BeginAnimation(property, a);
        }

        public static void FromTo(IAnimatable target, DependencyProperty property, double from, double to, int ms, IEasingFunction ease)
        {
            var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms));
            a.EasingFunction = ease;
            target.BeginAnimation(property, a);
        }

        public static void Tint(SolidColorBrush brush, Color to, int ms)
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)));
        }

        public static IEasingFunction EaseOut()
        {
            var e = new CubicEase();
            e.EasingMode = EasingMode.EaseOut;
            return e;
        }

        public static IEasingFunction Back(double amplitude)
        {
            var e = new BackEase();
            e.Amplitude = amplitude;
            e.EasingMode = EasingMode.EaseOut;
            return e;
        }

        public static IEasingFunction Spring()
        {
            var e = new ElasticEase();
            e.Oscillations = 2;
            e.Springiness = 6;
            e.EasingMode = EasingMode.EaseOut;
            return e;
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
        private readonly DropShadowEffect halo; // accent buttons only
        private readonly double pressScale;
        private bool pressed;

        // width may be double.NaN to stretch.
        public GlassButton(UIElement content, double width, double height, ButtonLook look)
        {
            if (!double.IsNaN(width)) Width = width;
            Height = height;
            var radius = new CornerRadius(height / 2);
            CornerRadius = radius;
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            Focusable = false;
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = scale;
            // Wide buttons squish less, or the movement looks exaggerated.
            pressScale = double.IsNaN(width) || width > 140 ? 0.97 : (width > 60 ? 0.92 : 0.86);

            // From the bottom up: halo (accent only) -> fill -> gloss -> hover
            // glow -> rim -> content.
            var layers = new Grid();
            if (look == ButtonLook.Accent)
            {
                // A soft glow of the accent colour spilling out underneath.
                halo = new DropShadowEffect();
                halo.Color = Theme.AccentColor;
                halo.BlurRadius = 16;
                halo.ShadowDepth = 3;
                halo.Direction = 270;
                halo.Opacity = 0.5;
                var under = new Border();
                under.CornerRadius = radius;
                under.Margin = new Thickness(3, 2, 3, 0);
                under.Background = Theme.Accent;
                under.IsHitTestVisible = false;
                under.Effect = halo;
                layers.Children.Add(under);
            }
            if (look != ButtonLook.Plain)
            {
                var face = new Border();
                face.CornerRadius = radius;
                face.Background = look == ButtonLook.Accent ? Theme.AccentFill() : Theme.Bead;
                layers.Children.Add(face);
                var gloss = new Border();
                gloss.CornerRadius = radius;
                gloss.Background = Theme.Gloss(look == ButtonLook.Accent ? (byte)95 : (byte)50);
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
                rim.BorderBrush = look == ButtonLook.Accent ? Theme.AccentRim() : Theme.BeadRim();
                rim.IsHitTestVisible = false;
                layers.Children.Add(rim);
            }
            layers.Children.Add(content);
            Child = layers;

            byte hoverAlpha = look == ButtonLook.Accent ? (byte)24 : (byte)30;
            MouseEnter += delegate
            {
                Anim.Tint(glow, Color.FromArgb(hoverAlpha, 255, 255, 255), 140);
                if (halo != null)
                {
                    Anim.To(halo, DropShadowEffect.OpacityProperty, 0.85, 180, Anim.EaseOut());
                    Anim.To(halo, DropShadowEffect.BlurRadiusProperty, 22, 180, Anim.EaseOut());
                }
            };
            MouseLeave += delegate
            {
                Anim.Tint(glow, Color.FromArgb(0, 255, 255, 255), 200);
                if (halo != null)
                {
                    Anim.To(halo, DropShadowEffect.OpacityProperty, 0.5, 240, Anim.EaseOut());
                    Anim.To(halo, DropShadowEffect.BlurRadiusProperty, 16, 240, Anim.EaseOut());
                }
            };
            MouseLeftButtonDown += OnDown;
            MouseLeftButtonUp += OnUp;
            LostMouseCapture += delegate
            {
                if (pressed)
                {
                    pressed = false;
                    Spring();
                }
            };
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            pressed = true;
            CaptureMouse();
            Anim.To(scale, ScaleTransform.ScaleXProperty, pressScale, 90, Anim.EaseOut());
            Anim.To(scale, ScaleTransform.ScaleYProperty, pressScale, 90, Anim.EaseOut());
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!pressed) return;
            pressed = false;
            ReleaseMouseCapture();
            Spring();
            Point p = e.GetPosition(this);
            if (p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight && Click != null) Click();
        }

        private void Spring()
        {
            Anim.To(scale, ScaleTransform.ScaleXProperty, 1, 520, Anim.Spring());
            Anim.To(scale, ScaleTransform.ScaleYProperty, 1, 520, Anim.Spring());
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
            Cursor = Cursors.Hand;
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

            label = Theme.Label(text, 13, FontWeights.Normal, Theme.Fg2);
            label.Margin = new Thickness(9, 0, 0, 1);

            var row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.Children.Add(track);
            row.Children.Add(label);
            Child = row;

            MouseEnter += delegate { if (!on) Anim.Tint(trackEdge, Color.FromArgb(170, 255, 255, 255), 140); };
            MouseLeave += delegate { if (!on) Anim.Tint(trackEdge, Color.FromArgb(110, 255, 255, 255), 200); };
            MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                pressed = true;
                CaptureMouse();
                // The knob stretches while pressed, like the Windows 11 switch.
                Anim.To(knob, WidthProperty, KnobSize + 4, 120, Anim.EaseOut());
                if (on) Anim.To(knobMove, TranslateTransform.XProperty, Travel - 4, 120, Anim.EaseOut());
            };
            MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (!pressed) return;
                pressed = false;
                ReleaseMouseCapture();
                Point p = e.GetPosition(this);
                bool inside = p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight;
                if (inside) on = !on;
                Apply();
            };
            LostMouseCapture += delegate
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
            Anim.To(knob, WidthProperty, KnobSize, 160, Anim.EaseOut());
            Anim.To(knobMove, TranslateTransform.XProperty, on ? Travel : 0, 260, Anim.Back(0.45));
            Anim.Tint(trackFill, on ? Theme.AccentColor : Color.FromArgb(26, 255, 255, 255), 180);
            Anim.Tint(trackEdge, on ? Theme.AccentLight : Color.FromArgb(110, 255, 255, 255), 180);
            Anim.Tint(knobFill, on ? Colors.White : Color.FromArgb(215, 255, 255, 255), 180);
            label.Foreground = on ? Theme.Fg : Theme.Fg2;
        }
    }

    // -----------------------------------------------------------------------
    // The floating box
    // -----------------------------------------------------------------------
    internal sealed class QuickSendWindow : Window
    {
        public event Action<Job> SendRequested;
        public event Action OpenReplyRequested;
        public event Action Opened;

        // Sizes in pixels at 100% scaling.
        private const double BoxW = 392, BoxH = 236, Radius = 22;
        // Room around the glass for its shadow.
        private const double PadSide = 30, PadTop = 18, PadBottom = 46;
        private const double WinW = BoxW + 2 * PadSide, WinH = PadTop + BoxH + PadBottom;
        // Gap between the box and the edge of the screen in the corners.
        private const double EdgeGap = 20;
        // Room around the folder menu for its shadow.
        private const double MenuPad = 18;
        // How see-through Send is while there's nothing to send.
        private const double EmptySendOpacity = 0.55;

        private const int HotkeyId = 0x5153;

        private readonly AppState state;
        private IntPtr hwnd;
        private IntPtr previousWindow;
        private IntPtr placedMonitor;
        private bool hotkeyRegistered, dragging, hiding, shuttingDown;
        private int visibilityToken;

        private ScaleTransform hostScale;
        private TranslateTransform hostShift;
        private GlassButton folderChip, sendButton;
        private bool sendLooksEmpty = true;
        private TextBlock chipName, chipParent;
        private TextBox input;
        private TextBlock placeholder;
        private SolidColorBrush fieldEdge;
        private ToggleSwitch newSession;
        private Shapes.Ellipse statusDot;
        private TextBlock statusText;
        private Popup folderMenu;
        private DateTime menuClosedAt;

        public QuickSendWindow(AppState state)
        {
            this.state = state;
            Title = "Claude Quick Send";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = WinW;
            Height = WinH;
            Left = -32000;
            Top = -32000;
            FontFamily = Theme.TextFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            Content = BuildVisuals();
            UpdateFolderChip();

            SourceInitialized += OnSourceInitialized;
            PreviewKeyDown += OnPreviewKeyDown;
            // Moving to a display with different scaling changes the window's
            // size in pixels; put it back exactly where it belongs.
            DpiChanged += delegate
            {
                if (dragging || !IsVisible || placedMonitor == IntPtr.Zero) return;
                Dispatcher.BeginInvoke(new Action(delegate { PlaceOn(placedMonitor); }));
            };
        }

        public bool HotkeyRegistered
        {
            get { return hotkeyRegistered; }
        }

        // Creates the window handle (and so the shortcut) without showing anything.
        public void Initialise()
        {
            new WindowInteropHelper(this).EnsureHandle();
        }

        public void Shutdown()
        {
            shuttingDown = true;
            if (hotkeyRegistered)
            {
                Native.UnregisterHotKey(hwnd, HotkeyId);
                hotkeyRegistered = false;
            }
            CloseFolderMenu();
            Close();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(hwnd, Native.WS_EX_TOOLWINDOW); // keep out of Alt+Tab
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            hotkeyRegistered = Native.RegisterHotKey(hwnd, HotkeyId,
                Settings.HotkeyModifiers | Native.MOD_NOREPEAT, Settings.HotkeyKey);
        }

        private IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                ToggleVisible();
            }
            return IntPtr.Zero;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Alt+F4 hides the box rather than closing it for good.
            if (!shuttingDown)
            {
                e.Cancel = true;
                HideAndRestore();
            }
            base.OnClosing(e);
        }

        // ---- building the glass -------------------------------------------

        private UIElement BuildVisuals()
        {
            var root = new Grid();

            var host = new Grid();
            host.Width = BoxW;
            host.Height = BoxH;
            host.HorizontalAlignment = HorizontalAlignment.Left;
            host.VerticalAlignment = VerticalAlignment.Top;
            host.Margin = new Thickness(PadSide, PadTop, 0, 0);
            host.RenderTransformOrigin = new Point(0.5, 1);
            hostScale = new ScaleTransform(1, 1);
            hostShift = new TranslateTransform();
            var transforms = new TransformGroup();
            transforms.Children.Add(hostScale);
            transforms.Children.Add(hostShift);
            host.RenderTransform = transforms;

            var shadow = new Border();
            shadow.CornerRadius = new CornerRadius(Radius);
            shadow.Margin = new Thickness(2);
            shadow.Background = Brushes.Black;
            shadow.IsHitTestVisible = false;
            var shadowEffect = new DropShadowEffect();
            shadowEffect.BlurRadius = 34;
            shadowEffect.ShadowDepth = 10;
            shadowEffect.Direction = 270;
            shadowEffect.Opacity = 0.45;
            shadowEffect.Color = Colors.Black;
            shadow.Effect = shadowEffect;

            // From the bottom up: smoked glass -> warm tint -> top sheen ->
            // content -> double rim highlight.
            var glass = new Grid();
            glass.Clip = new RectangleGeometry(new Rect(0, 0, BoxW, BoxH), Radius, Radius);
            glass.Background = Theme.Smoked; // hit-testable everywhere, so any gap drags the box
            glass.MouseLeftButtonDown += OnGlassMouseDown;
            glass.Children.Add(Layer(Theme.Tint(), null, 0));
            glass.Children.Add(Layer(Theme.Sheen(), null, 0));
            glass.Children.Add(BuildContent());
            Border inner = Layer(null, Theme.InnerRim(), Radius - 1);
            inner.Margin = new Thickness(1);
            glass.Children.Add(inner);
            glass.Children.Add(Layer(null, Theme.OuterRim(), Radius));

            host.Children.Add(shadow);
            host.Children.Add(glass);
            root.Children.Add(host);
            return root;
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

        private UIElement BuildContent()
        {
            var g = new Grid();
            g.Margin = new Thickness(16, 14, 16, 11);
            foreach (double h in new double[] { 32, 10, -1, 12, 34, 9, 18 })
            {
                g.RowDefinitions.Add(new RowDefinition
                {
                    Height = h < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(h)
                });
            }

            // Row 0: folder chip and hide button
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderChip = BuildFolderChip();
            top.Children.Add(folderChip);
            var hide = new GlassButton(Theme.Glyph(Theme.GlyphClose, 10, Theme.Fg2), 32, 32, ButtonLook.Plain);
            hide.ToolTip = "Hide (Esc)";
            hide.Click += HideAndRestore;
            Grid.SetColumn(hide, 2);
            top.Children.Add(hide);
            g.Children.Add(top);

            // Row 2: the text field
            UIElement field = BuildField();
            Grid.SetRow(field, 2);
            g.Children.Add(field);

            // Row 4: new-session switch, Log and Send
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            newSession = new ToggleSwitch("New session");
            newSession.HorizontalAlignment = HorizontalAlignment.Left;
            newSession.VerticalAlignment = VerticalAlignment.Center;
            newSession.Margin = new Thickness(2, 0, 0, 0);
            newSession.ToolTip = "Send this one without --continue, so Claude starts with a fresh context.\n" +
                                 "Cheaper once a session has got long. Switches itself off after sending.";
            bar.Children.Add(newSession);

            var reply = new GlassButton(Theme.IconText(Theme.GlyphReply, "Reply", Theme.Fg2, Theme.Fg, false), 86, 34, ButtonLook.Bead);
            reply.ToolTip = "Show Claude's last reply: its summary, the before and after of each edit, and the log.";
            reply.Click += delegate
            {
                Action handler = OpenReplyRequested;
                if (handler != null) handler();
            };
            Grid.SetColumn(reply, 1);
            bar.Children.Add(reply);

            sendButton = new GlassButton(Theme.IconText(Theme.GlyphSend, "Send", Theme.Fg, Theme.Fg, true), 100, 34, ButtonLook.Accent);
            sendButton.ToolTip = "Send (Enter)";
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
            statusDot = new Shapes.Ellipse();
            statusDot.Width = 6;
            statusDot.Height = 6;
            statusDot.Fill = Theme.Fg3;
            statusDot.VerticalAlignment = VerticalAlignment.Center;
            statusDot.Margin = new Thickness(0, 1, 8, 0);
            statusText = Theme.Label("Ready", 12, FontWeights.Normal, Theme.Fg2);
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
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock icon = Theme.Glyph(Theme.GlyphFolder, 14, Theme.Accent);
            icon.Margin = new Thickness(0, 1, 0, 0);
            content.Children.Add(icon);

            chipName = Theme.Label("", 13, FontWeights.SemiBold, Theme.Fg);
            chipName.Margin = new Thickness(9, 0, 0, 1);
            chipName.MaxWidth = 170;
            Grid.SetColumn(chipName, 1);
            content.Children.Add(chipName);

            chipParent = Theme.Label("", 12, FontWeights.Normal, Theme.Fg3);
            chipParent.Margin = new Thickness(8, 0, 8, 1);
            Grid.SetColumn(chipParent, 2);
            content.Children.Add(chipParent);

            TextBlock caret = Theme.Glyph(Theme.GlyphChevron, 9, Theme.Fg2);
            caret.Margin = new Thickness(0, 2, 0, 0);
            Grid.SetColumn(caret, 3);
            content.Children.Add(caret);

            var chip = new GlassButton(content, double.NaN, 32, ButtonLook.Bead);
            chip.HorizontalAlignment = HorizontalAlignment.Stretch;
            chip.ToolTip = "Folder Claude works in. Click to switch or choose another.";
            chip.Click += ShowFolderMenu;
            return chip;
        }

        private UIElement BuildField()
        {
            fieldEdge = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            var field = new Border();
            field.CornerRadius = new CornerRadius(14);
            field.Background = Theme.Well;
            field.BorderBrush = fieldEdge;
            field.BorderThickness = new Thickness(1);
            field.Cursor = Cursors.IBeam;
            // A click in the field's padding goes to the text, not to dragging.
            field.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                input.Focus();
                input.CaretIndex = input.Text.Length;
            };

            var inner = new Grid();
            inner.Margin = new Thickness(12, 9, 12, 9);

            input = new TextBox();
            input.Background = Brushes.Transparent;
            input.BorderThickness = new Thickness(0);
            input.Padding = new Thickness(0);
            input.Foreground = Theme.Fg;
            input.CaretBrush = Theme.Fg;
            input.SelectionBrush = Theme.Accent;
            input.SelectionOpacity = 0.5;
            input.FontFamily = Theme.TextFont;
            input.FontSize = 14;
            input.TextWrapping = TextWrapping.Wrap;
            input.AcceptsReturn = true;   // Shift+Enter; plain Enter sends (see OnInputKeyDown)
            input.AcceptsTab = false;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            input.FocusVisualStyle = null;
            input.TextChanged += delegate
            {
                bool empty = input.Text.Trim().Length == 0;
                placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (sendButton != null && empty != sendLooksEmpty)
                {
                    sendLooksEmpty = empty;
                    Anim.To(sendButton, OpacityProperty, empty ? EmptySendOpacity : 1, 180, Anim.EaseOut());
                }
            };
            input.GotKeyboardFocus += delegate { Anim.Tint(fieldEdge, Color.FromArgb(200, 217, 119, 87), 160); };
            input.LostKeyboardFocus += delegate { Anim.Tint(fieldEdge, Color.FromArgb(40, 255, 255, 255), 220); };
            input.PreviewKeyDown += OnInputKeyDown;

            placeholder = new TextBlock();
            placeholder.IsHitTestVisible = false;
            placeholder.TextWrapping = TextWrapping.Wrap;
            placeholder.Margin = new Thickness(2, 0, 0, 0);
            var hint = new Run("Tell Claude what to change");
            hint.FontSize = 14;
            hint.Foreground = Theme.Fg3;
            var keys = new Run("Enter sends \u00B7 Shift+Enter adds a line \u00B7 Esc hides");
            keys.FontSize = 11.5;
            keys.Foreground = Theme.Fg3;
            placeholder.Inlines.Add(hint);
            placeholder.Inlines.Add(new LineBreak());
            placeholder.Inlines.Add(keys);

            inner.Children.Add(placeholder);
            inner.Children.Add(input);
            field.Child = inner;
            return field;
        }

        // ---- showing, hiding and where the box goes -----------------------

        public void ToggleVisible()
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr foreground = Native.GetForegroundWindow();
            bool shown = IsVisible && !hiding;
            if (shown && foreground == hwnd)
            {
                HideAndRestore();
                return;
            }
            if (foreground != hwnd && foreground != IntPtr.Zero)
            {
                previousWindow = foreground;
            }

            // Open on the display you're working on: the one with the window you
            // were in, or the mouse if that was the desktop or the taskbar.
            IntPtr monitor = ActiveMonitor(foreground);
            if (!shown || monitor != placedMonitor)
            {
                PlaceOn(monitor);
            }
            visibilityToken++;
            hiding = false;
            if (!IsVisible)
            {
                Opacity = 0;
                Show();
                PlaceOn(monitor); // again, now that the window knows the display's scaling
            }
            Activate();
            Native.SetForegroundWindow(hwnd);
            input.Focus();
            Keyboard.Focus(input);
            input.CaretIndex = input.Text.Length;
            if (!shown)
            {
                PlayShowAnimation();
                Action handler = Opened;
                if (handler != null) handler();
            }
        }

        // Opens the box to answer a reply from the given folder, switching to
        // that folder if another one is chosen.
        public void ShowFor(string folder)
        {
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder) &&
                !string.Equals(folder, state.CurrentFolder, StringComparison.OrdinalIgnoreCase))
            {
                UseFolder(folder);
            }
            if (IsVisible && !hiding && Native.GetForegroundWindow() == hwnd)
            {
                input.Focus();
                return;
            }
            ToggleVisible();
        }

        // Where the glass is on screen, in pixels, while the box is showing.
        public bool TryGetGlassRect(out Native.RECT rect)
        {
            rect = new Native.RECT();
            Native.RECT win;
            if (hwnd == IntPtr.Zero || !IsVisible || hiding || !Native.GetWindowRect(hwnd, out win)) return false;
            double s = Native.MonitorScale(Native.MonitorOfWindow(hwnd));
            rect.Left = win.Left + Px(PadSide, s);
            rect.Top = win.Top + Px(PadTop, s);
            rect.Right = rect.Left + Px(BoxW, s);
            rect.Bottom = rect.Top + Px(BoxH, s);
            return true;
        }

        public void HideAndRestore()
        {
            if (!IsVisible || hiding) return;
            CloseFolderMenu();
            RememberPlace();
            state.Save();
            hiding = true;
            int token = ++visibilityToken;
            if (previousWindow != IntPtr.Zero && Native.IsWindow(previousWindow))
            {
                Native.SetForegroundWindow(previousWindow);
            }
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
            fade.Completed += delegate
            {
                if (token != visibilityToken) return; // shown again meanwhile
                Hide();
                hiding = false;
            };
            BeginAnimation(OpacityProperty, fade);
            Anim.To(hostScale, ScaleTransform.ScaleXProperty, 0.97, 110, Anim.EaseOut());
            Anim.To(hostScale, ScaleTransform.ScaleYProperty, 0.97, 110, Anim.EaseOut());
        }

        public void SaveState()
        {
            RememberPlace();
            state.Save();
        }

        private void PlayShowAnimation()
        {
            Anim.FromTo(this, OpacityProperty, 0, 1, 140, null);
            Anim.FromTo(hostScale, ScaleTransform.ScaleXProperty, 0.94, 1, 340, Anim.Back(0.5));
            Anim.FromTo(hostScale, ScaleTransform.ScaleYProperty, 0.94, 1, 340, Anim.Back(0.5));
            Anim.FromTo(hostShift, TranslateTransform.YProperty, 10, 0, 300, Anim.EaseOut());
        }

        private static IntPtr ActiveMonitor(IntPtr foreground)
        {
            if (foreground != IntPtr.Zero && !Native.IsShellWindow(foreground))
            {
                return Native.MonitorOfWindow(foreground);
            }
            Native.POINT p;
            Native.GetCursorPos(out p);
            return Native.MonitorAt(p.X, p.Y);
        }

        private static int Px(double dips, double scale)
        {
            return (int)Math.Round(dips * scale);
        }

        // Puts the box on the given display, at the remembered spot.
        private void PlaceOn(IntPtr monitor)
        {
            if (hwnd == IntPtr.Zero || monitor == IntPtr.Zero) return;
            double s = Native.MonitorScale(monitor);
            Native.RECT work = Native.MonitorInfo(monitor).rcWork;
            int gap = Px(EdgeGap, s);
            int freeX = Math.Max(0, work.Width - Px(BoxW, s) - 2 * gap);
            int freeY = Math.Max(0, work.Height - Px(BoxH, s) - 2 * gap);
            int boxX = work.Left + gap + (int)Math.Round(state.PlaceX * freeX);
            int boxY = work.Top + gap + (int)Math.Round(state.PlaceY * freeY);
            Native.SetWindowPos(hwnd, IntPtr.Zero, boxX - Px(PadSide, s), boxY - Px(PadTop, s),
                Px(WinW, s), Px(WinH, s), Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            placedMonitor = monitor;
        }

        // Remembers where the box is on its display, as fractions, so it goes
        // to the same spot on whichever display it opens on next.
        private void RememberPlace()
        {
            if (hwnd == IntPtr.Zero || !IsVisible) return;
            Native.RECT win;
            if (!Native.GetWindowRect(hwnd, out win)) return;
            IntPtr monitor = Native.MonitorOfWindow(hwnd);
            double s = Native.MonitorScale(monitor);
            Native.RECT work = Native.MonitorInfo(monitor).rcWork;
            int gap = Px(EdgeGap, s);
            int freeX = work.Width - Px(BoxW, s) - 2 * gap;
            int freeY = work.Height - Px(BoxH, s) - 2 * gap;
            int boxX = win.Left + Px(PadSide, s);
            int boxY = win.Top + Px(PadTop, s);
            state.PlaceX = freeX > 0 ? AppState.Clamp01((boxX - work.Left - gap) / (double)freeX) : 0.5;
            state.PlaceY = freeY > 0 ? AppState.Clamp01((boxY - work.Top - gap) / (double)freeY) : 0.5;
            placedMonitor = monitor;
        }

        private void OnGlassMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.Handled || e.ChangedButton != MouseButton.Left) return;
            CloseFolderMenu();
            dragging = true;
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
            dragging = false;
            RememberPlace();
            state.Save();
            input.Focus();
        }

        // ---- keys and sending ---------------------------------------------

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (folderMenu != null) CloseFolderMenu();
                else HideAndRestore();
            }
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                SendNow();
            }
        }

        private void SendNow()
        {
            string text = input.Text.Trim();
            if (text.Length == 0)
            {
                input.Focus();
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
            input.Clear();

            Action<Job> handler = SendRequested;
            if (handler != null) handler(job);

            if (Settings.HideAfterSend)
            {
                HideAndRestore();
            }
            else
            {
                input.Focus();
            }
        }

        public void SetStatus(string text, bool busy, bool error)
        {
            statusText.Text = text;
            statusText.Foreground = error ? Theme.ErrorText : busy ? Theme.Fg : Theme.Fg2;
            statusDot.Fill = error ? Theme.ErrorText : busy ? Theme.Accent : Theme.Fg3;
            if (busy)
            {
                var pulse = new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(750));
                pulse.AutoReverse = true;
                pulse.RepeatBehavior = RepeatBehavior.Forever;
                pulse.EasingFunction = new SineEase();
                statusDot.BeginAnimation(OpacityProperty, pulse);
            }
            else
            {
                statusDot.BeginAnimation(OpacityProperty, null);
                statusDot.Opacity = 1;
            }
        }

        // ---- folders ------------------------------------------------------

        private void UpdateFolderChip()
        {
            string folder = state.CurrentFolder;
            if (string.IsNullOrEmpty(folder))
            {
                chipName.Text = "Choose a folder";
                chipName.Foreground = Theme.Fg2;
                chipParent.Text = "";
            }
            else
            {
                chipName.Text = Paths.FolderName(folder);
                chipName.Foreground = Theme.Fg;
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
            if (folderMenu != null || (DateTime.UtcNow - menuClosedAt).TotalMilliseconds < 250) return;

            double width = folderChip.ActualWidth;
            FrameworkElement content = BuildFolderMenu(width);
            content.Measure(new Size(width + 2 * MenuPad, double.PositiveInfinity));
            double height = content.DesiredSize.Height;

            // Below the chip if there's room on this display, otherwise above it.
            bool below = true;
            try
            {
                Point chipBottom = folderChip.PointToScreen(new Point(0, folderChip.ActualHeight));
                Native.RECT work = Native.MonitorInfo(Native.MonitorOfWindow(hwnd)).rcWork;
                double s = Native.MonitorScale(Native.MonitorOfWindow(hwnd));
                below = chipBottom.Y + (height - MenuPad) * s < work.Bottom;
            }
            catch (InvalidOperationException)
            {
            }

            folderMenu = new Popup();
            folderMenu.AllowsTransparency = true;
            folderMenu.StaysOpen = false;
            folderMenu.PopupAnimation = PopupAnimation.Fade;
            folderMenu.PlacementTarget = folderChip;
            folderMenu.Placement = PlacementMode.Relative;
            folderMenu.HorizontalOffset = -MenuPad;
            folderMenu.VerticalOffset = below
                ? folderChip.ActualHeight + 6 - 4
                : -(height - MenuPad - 8) - 6;
            folderMenu.Child = content;
            Popup opened = folderMenu;
            folderMenu.Closed += delegate
            {
                menuClosedAt = DateTime.UtcNow;
                if (folderMenu == opened) folderMenu = null;
                if (IsVisible && !hiding) input.Focus();
            };
            folderMenu.IsOpen = true;
        }

        private void CloseFolderMenu()
        {
            if (folderMenu != null)
            {
                Popup menu = folderMenu;
                folderMenu = null;
                menu.IsOpen = false;
            }
        }

        // A small sheet of the same glass, listing recent folders.
        private FrameworkElement BuildFolderMenu(double width)
        {
            var outer = new Grid();
            outer.Width = width + 2 * MenuPad;

            var panel = new Grid();
            panel.Margin = new Thickness(MenuPad, 4, MenuPad, MenuPad + 8);

            var shadow = new Border();
            shadow.CornerRadius = new CornerRadius(16);
            shadow.Margin = new Thickness(2);
            shadow.Background = Brushes.Black;
            var shadowEffect = new DropShadowEffect();
            shadowEffect.BlurRadius = 26;
            shadowEffect.ShadowDepth = 8;
            shadowEffect.Direction = 270;
            shadowEffect.Opacity = 0.45;
            shadow.Effect = shadowEffect;
            panel.Children.Add(shadow);

            var face = new Border();
            face.CornerRadius = new CornerRadius(16);
            face.Background = Theme.Smoked;
            var sheen = new Border();
            sheen.CornerRadius = new CornerRadius(16);
            sheen.Background = Theme.Sheen();
            var rim = new Border();
            rim.CornerRadius = new CornerRadius(16);
            rim.BorderThickness = new Thickness(1);
            rim.BorderBrush = Theme.OuterRim();
            face.Child = sheen;
            sheen.Child = rim;

            var list = new StackPanel();
            list.Margin = new Thickness(5);
            foreach (string recent in state.Recent)
            {
                string folder = recent;
                bool current = string.Equals(folder, state.CurrentFolder, StringComparison.OrdinalIgnoreCase);
                list.Children.Add(MenuRow(current ? Theme.GlyphCheck : "", Theme.Accent,
                    Paths.FolderName(folder), Paths.ShortParent(folder, 3), delegate { UseFolder(folder); }));
            }
            var divider = new Border();
            divider.Height = 1;
            divider.Background = Theme.Divider;
            divider.Margin = new Thickness(10, 4, 10, 4);
            list.Children.Add(divider);
            list.Children.Add(MenuRow(Theme.GlyphFolderOpen, Theme.Fg2, "Choose another folder\u2026", null, BrowseForFolder));
            rim.Child = list;

            panel.Children.Add(face);
            outer.Children.Add(panel);
            TextOptions.SetTextFormattingMode(outer, TextFormattingMode.Display);
            return outer;
        }

        private Border MenuRow(string glyph, Brush glyphBrush, string title, string detail, Action action)
        {
            var hover = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
            var row = new Border();
            row.CornerRadius = new CornerRadius(11);
            row.Background = hover;
            row.Padding = new Thickness(8, 6, 12, 7);
            row.Cursor = Cursors.Hand;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock icon = Theme.Glyph(glyph, 12, glyphBrush);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(2, 1, 0, 0);
            g.Children.Add(icon);

            var text = new StackPanel();
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Children.Add(Theme.Label(title, 13, FontWeights.SemiBold, Theme.Fg));
            if (!string.IsNullOrEmpty(detail))
            {
                TextBlock sub = Theme.Label(detail, 11.5, FontWeights.Normal, Theme.Fg3);
                sub.Margin = new Thickness(0, 1, 0, 0);
                text.Children.Add(sub);
            }
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            row.Child = g;

            row.MouseEnter += delegate { Anim.Tint(hover, Color.FromArgb(32, 255, 255, 255), 120); };
            row.MouseLeave += delegate { Anim.Tint(hover, Color.FromArgb(0, 255, 255, 255), 180); };
            row.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseFolderMenu();
                Dispatcher.BeginInvoke(action);
            };
            return row;
        }

        private void BrowseForFolder()
        {
            string start = state.CurrentFolder;
            if (start == null || !Directory.Exists(start))
            {
                start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
            string chosen = FolderPicker.Pick(hwnd, start, "Choose the folder with your document");
            if (chosen != null)
            {
                UseFolder(chosen);
            }
            input.Focus();
        }

        private void UseFolder(string folder)
        {
            state.UseFolder(folder);
            UpdateFolderChip();
            SetStatus("Folder: " + folder, false, false);
            input.Focus();
        }
    }

    // -----------------------------------------------------------------------
    // The modern Windows folder picker (falls back to the old one if needed)
    // -----------------------------------------------------------------------
    internal static class FolderPicker
    {
        public static string Pick(IntPtr owner, string startFolder, string title)
        {
            try
            {
                return PickModern(owner, startFolder, title);
            }
            catch (Exception)
            {
                using (var dialog = new Forms.FolderBrowserDialog())
                {
                    dialog.Description = title;
                    dialog.SelectedPath = startFolder;
                    dialog.ShowNewFolderButton = true;
                    return dialog.ShowDialog(new OwnerWindow(owner)) == Forms.DialogResult.OK ? dialog.SelectedPath : null;
                }
            }
        }

        private sealed class OwnerWindow : Forms.IWin32Window
        {
            private readonly IntPtr handle;

            public OwnerWindow(IntPtr handle)
            {
                this.handle = handle;
            }

            public IntPtr Handle
            {
                get { return handle; }
            }
        }

        private static string PickModern(IntPtr owner, string startFolder, string title)
        {
            var dialog = (IFileDialog)new FileOpenDialogCoClass();
            try
            {
                dialog.SetOptions(FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder))
                {
                    IShellItem folder;
                    Guid iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref iid, out folder) == 0 && folder != null)
                    {
                        dialog.SetFolder(folder);
                        Marshal.ReleaseComObject(folder);
                    }
                }

                int hr = dialog.Show(owner);
                if (hr != 0) return null; // cancelled

                IShellItem result;
                dialog.GetResult(out result);
                IntPtr namePtr;
                result.GetDisplayName(SIGDN_FILESYSPATH, out namePtr);
                try
                {
                    return Marshal.PtrToStringUni(namePtr);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(namePtr);
                    Marshal.ReleaseComObject(result);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }

        private const uint FOS_PICKFOLDERS = 0x00000020;
        private const uint FOS_FORCEFILESYSTEM = 0x00000040;
        private const uint FOS_PATHMUSTEXIST = 0x00000800;
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCoClass
        {
        }

        // Only the methods up to GetResult are used; the order must match the
        // COM vtable exactly (IModalWindow::Show first, then IFileDialog).
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }

    // -----------------------------------------------------------------------
    // Win32
    // -----------------------------------------------------------------------
    internal static class Native
    {
        public const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;
        public const int WM_HOTKEY = 0x0312;

        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOOLWINDOW = 0x00000080;

        public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
            public POINT(int x, int y) { X = x; Y = y; }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong32(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong32(IntPtr hWnd, int index, int value);

        public static void AddExStyle(IntPtr hwnd, long flags)
        {
            if (IntPtr.Size == 8)
            {
                long style = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(style | flags));
            }
            else
            {
                int style = GetWindowLong32(hwnd, GWL_EXSTYLE);
                SetWindowLong32(hwnd, GWL_EXSTYLE, style | (int)flags);
            }
        }

        public static IntPtr MonitorAt(int x, int y)
        {
            return MonitorFromPoint(new POINT(x, y), MONITOR_DEFAULTTONEAREST);
        }

        public static IntPtr MonitorOfWindow(IntPtr hwnd)
        {
            return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        }

        public static MONITORINFO MonitorInfo(IntPtr monitor)
        {
            var info = new MONITORINFO();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            GetMonitorInfo(monitor, ref info);
            return info;
        }

        public static double MonitorScale(IntPtr monitor)
        {
            uint dx, dy;
            try
            {
                if (GetDpiForMonitor(monitor, 0, out dx, out dy) == 0 && dx > 0) return dx / 96.0;
            }
            catch (Exception)
            {
            }
            return 1.0;
        }

        // The desktop, the taskbar and the tray overflow: windows that don't say
        // which display you're working on.
        public static bool IsShellWindow(IntPtr hwnd)
        {
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            string name = cls.ToString();
            return name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd" ||
                   name == "Shell_SecondaryTrayWnd" || name == "NotifyIconOverflowWindow" ||
                   name == "TopLevelWindowForOverflowXamlIsland";
        }
    }
}
