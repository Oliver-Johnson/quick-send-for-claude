// ---------------------------------------------------------------------------
// The parts of Quick Send that don't depend on the platform: paths, the
// allow-list, remembered state, and running Claude Code for each instruction.
// Shared by the Windows build (build.bat) and the Linux build (linux/), so it
// stays C# 5 with nothing Windows- or Linux-specific. What does differ (how
// to start Claude Code, what the log says when it's missing or signed out)
// comes from each build's Platform class.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeQuickSend
{
    internal static class Paths
    {
        // %APPDATA%\ClaudeQuickSend on Windows, ~/.config/ClaudeQuickSend on
        // Linux. QUICK_SEND_DATA_DIR moves it, so a test copy of the app can
        // run without touching your own settings and logs.
        public static readonly string DataDir = DataDirectory();
        public static readonly string LogDir = Path.Combine(DataDir, "logs");
        public static readonly string StateFile = Path.Combine(DataDir, "state.txt");
        public static readonly string CostsFile = Path.Combine(DataDir, "session-costs.txt");
        public static readonly string ErrorLog = Path.Combine(DataDir, "errors.log");

        private static string DataDirectory()
        {
            string chosen = Environment.GetEnvironmentVariable("QUICK_SEND_DATA_DIR");
            if (!string.IsNullOrEmpty(chosen)) return chosen;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeQuickSend");
        }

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
            string sep = Path.DirectorySeparatorChar.ToString();
            string[] parts = parent.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= keep + 1) return parent;
            return "\u2026" + sep + string.Join(sep, parts, parts.Length - keep, keep);
        }

        // Whether two paths name the same folder: letter case counts on Linux
        // but not on Windows.
        public static bool SameFolder(string a, string b)
        {
            if (a == null || b == null) return a == b;
            StringComparison how = Path.DirectorySeparatorChar == '\\'
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), how);
        }
    }

    // -----------------------------------------------------------------------
    // Tools Claude may use without asking: Settings.AllowedTools, plus rules
    // added with the reply panel's Allow button, kept one per line in
    // allowed-tools.txt in Paths.DataDir (read on every run).
    // -----------------------------------------------------------------------
    internal static class Permissions
    {
        public static readonly string FilePath = Path.Combine(Paths.DataDir, "allowed-tools.txt");

        // A rule that fits in the comma-separated --allowedTools argument: a
        // tool name, optionally with a pattern in brackets, without spaces,
        // commas or quotes.
        private static readonly Regex RuleRx = new Regex(@"^[A-Za-z_][\w-]*(\([^\s,""'()]+\))?$");

        private static readonly string Header = string.Join(Environment.NewLine, new[]
        {
            "# Extra tools Claude may use without asking, one rule per line. The reply",
            "# panel's Allow button adds them here; delete a line to take one back.",
            "# They're added to the built-in list (Settings.AllowedTools) on every run.",
            "# Bash(python:*) lets Claude run any python command, so only allow what",
            "# you're happy for it to run without asking.",
            "", ""
        });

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
                    sb.Append(rule).Append(Environment.NewLine);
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
    // Remembered folders and where the box sits (state.txt in Paths.DataDir)
    // -----------------------------------------------------------------------
    internal sealed class AppState
    {
        public readonly List<string> Recent = new List<string>();

        // At most this many boxes at once.
        public const int MaxBoxes = 6;

        // The file it's kept in: each box has its own.
        private readonly string file;

        public AppState(string file)
        {
            this.file = file;
        }

        // Where the box sits on a display, as a fraction of the free space across
        // and down: 1,1 is the bottom-right corner. The same spot is used on
        // whichever display you're working on.
        public double PlaceX = 1, PlaceY = 1;

        // The reply panel shows edits as one text with tracked changes rather
        // than the old text above the new.
        public bool TrackChanges;

        // How big the box, bubble and panel are drawn, in percent, on top of
        // the display's own scale (Linux; see linux/Hyprland.cs).
        public int SizePercent = 100;

        public string CurrentFolder
        {
            get { return Recent.Count > 0 ? Recent[0] : null; }
        }

        // state.txt for the first box, as before there could be more than
        // one, then state-2.txt and so on.
        public static string FileFor(int slot)
        {
            return slot == 1 ? Paths.StateFile : Path.Combine(Paths.DataDir, "state-" + slot + ".txt");
        }

        // The first box there is. The first one ever opened may be closed.
        public static AppState Load()
        {
            for (int slot = 1; slot <= MaxBoxes; slot++)
            {
                if (File.Exists(FileFor(slot))) return Load(FileFor(slot));
            }
            return Load(FileFor(1));
        }

        public static AppState Load(string file)
        {
            var state = new AppState(file);
            try
            {
                if (!File.Exists(file)) return state;
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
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
                    else if (key == "size")
                    {
                        int size;
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out size) &&
                            size >= 50 && size <= 300)
                        {
                            state.SizePercent = size;
                        }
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
                if (SizePercent != 100) sb.AppendLine("size=" + SizePercent.ToString(CultureInfo.InvariantCulture));
                foreach (string folder in Recent)
                {
                    sb.AppendLine("folder=" + folder);
                }
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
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

        // Lists a folder chosen in another box, without switching to it.
        public void Remember(string folder)
        {
            if (Recent.Count == 0 || IndexOf(Recent, folder) >= 0) return;
            Recent.Insert(1, folder);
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
                if (Paths.SameFolder(list[i], folder))
                {
                    return i;
                }
            }
            return -1;
        }
    }

    // -----------------------------------------------------------------------
    // Where boxes go when there are several. Spots are in pixels from the
    // top-left corner of the room there is for a box on the display; w and h
    // are a box's size with the gap beside it.
    // -----------------------------------------------------------------------
    internal struct Spot
    {
        public double X, Y;

        public Spot(double x, double y)
        {
            X = x;
            Y = y;
        }

        public static bool IsClear(double x, double y, List<Spot> taken, double w, double h)
        {
            foreach (Spot t in taken)
            {
                // A pixel or two of leeway, as places are kept rounded.
                if (Math.Abs(t.X - x) < w - 2 && Math.Abs(t.Y - y) < h - 2) return false;
            }
            return true;
        }

        // A spot next to a box, clear of all of them: to its right if there's
        // room, then left, above, below or diagonally. If the display is full,
        // a little down and across from it.
        public static Spot Beside(Spot from, List<Spot> taken, double w, double h, double freeX, double freeY)
        {
            int[,] steps = { { 1, 0 }, { -1, 0 }, { 0, -1 }, { 0, 1 }, { 1, -1 }, { -1, -1 }, { 1, 1 }, { -1, 1 }, { 2, 0 }, { -2, 0 } };
            for (int i = 0; i < steps.GetLength(0); i++)
            {
                double x = from.X + steps[i, 0] * w, y = from.Y + steps[i, 1] * h;
                if (x < 0 || y < 0 || x > freeX || y > freeY) continue;
                if (IsClear(x, y, taken, w, h)) return new Spot(x, y);
            }
            return new Spot(from.X + (from.X > freeX / 2 ? -1 : 1) * w / 12, from.Y + (from.Y > freeY / 2 ? -1 : 1) * w / 12);
        }

        // The nearest spot to the wanted one that's clear of the others, or
        // the wanted one if the display is too full.
        public static Spot Nearest(Spot wanted, List<Spot> taken, double w, double h, double freeX, double freeY)
        {
            var xs = new List<double> { wanted.X };
            var ys = new List<double> { wanted.Y };
            foreach (Spot t in taken)
            {
                xs.Add(t.X - w);
                xs.Add(t.X + w);
                ys.Add(t.Y - h);
                ys.Add(t.Y + h);
            }
            Spot best = wanted;
            double bestMove = double.MaxValue;
            foreach (double x in xs)
            {
                foreach (double y in ys)
                {
                    if (x != wanted.X && (x < 0 || x > freeX)) continue;
                    if (y != wanted.Y && (y < 0 || y > freeY)) continue;
                    double move = Math.Abs(x - wanted.X) + Math.Abs(y - wanted.Y);
                    if (move >= bestMove || !IsClear(x, y, taken, w, h)) continue;
                    best = new Spot(x, y);
                    bestMove = move;
                }
            }
            return best;
        }
    }

    // -----------------------------------------------------------------------
    // What each request cost (session-costs.txt in Paths.DataDir). When it
    // continues a session, Claude Code reports the session's running total
    // rather than the cost of the run, so a request's own cost is the rise
    // since the last request in that session. Boxes working in different
    // folders share the file, so counting is done one request at a time.
    // -----------------------------------------------------------------------
    internal static class SessionCosts
    {
        private const int Keep = 100;   // sessions remembered, newest first
        private static readonly object gate = new object();

        // Sets reply.RequestCostUsd and reply.SessionCostUsd from reply.CostUsd.
        public static void Count(Reply reply, bool newSession)
        {
            if (reply.CostUsd < 0) return;
            lock (gate) CountLocked(reply, newSession);
        }

        private static void CountLocked(Reply reply, bool newSession)
        {
            List<string[]> rows = Load();
            int i = string.IsNullOrEmpty(reply.SessionId) ? -1 : rows.FindIndex(r => r[0] == reply.SessionId);
            double lastReported, lastTotal;
            if (i >= 0 && !newSession && Number(rows[i][1], out lastReported) && Number(rows[i][2], out lastTotal))
            {
                // A smaller figure means Claude Code started counting again
                // from nothing, so all of it is this request's.
                reply.RequestCostUsd = reply.CostUsd >= lastReported ? reply.CostUsd - lastReported : reply.CostUsd;
                reply.SessionCostUsd = lastTotal + reply.RequestCostUsd;
            }
            else
            {
                // A new session costs what this request did; a continued one
                // seen here for the first time has no earlier total to go on.
                if (newSession) reply.RequestCostUsd = reply.CostUsd;
                reply.SessionCostUsd = reply.CostUsd;
            }
            if (string.IsNullOrEmpty(reply.SessionId)) return;

            if (i >= 0) rows.RemoveAt(i);
            rows.Insert(0, new[] { reply.SessionId, Text(reply.CostUsd), Text(reply.SessionCostUsd) });
            if (rows.Count > Keep) rows.RemoveRange(Keep, rows.Count - Keep);
            Save(rows);
        }

        // Each line: session id, Claude Code's last reported figure, our total.
        private static List<string[]> Load()
        {
            var rows = new List<string[]>();
            try
            {
                if (!File.Exists(Paths.CostsFile)) return rows;
                foreach (string line in File.ReadAllLines(Paths.CostsFile, Encoding.UTF8))
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length == 3 && parts[0].Length > 0) rows.Add(parts);
                }
            }
            catch (Exception)
            {
            }
            return rows;
        }

        private static void Save(List<string[]> rows)
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                var sb = new StringBuilder();
                foreach (string[] row in rows) sb.AppendLine(string.Join(" ", row));
                File.WriteAllText(Paths.CostsFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        private static string Text(double usd)
        {
            return usd.ToString("R", CultureInfo.InvariantCulture);
        }

        private static bool Number(string text, out double usd)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out usd) && usd >= 0;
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
        public string Text;                // what Claude is sent
        public string Instruction;         // what you typed or clicked, if Text adds to it (History shows this)
        public string Follows;             // for an option or next step: the file name of the log it answered
        public bool Continue;
        public bool FellBackToNewSession;
        public string LogPath;
        public string ClaudePath;
        public int ExitCode;
        public JobProblem Problem;
        public Reply Reply;                // what Claude sent back, once it's finished
        public volatile string Activity;   // what Claude is doing now, e.g. "Editing intro.tex"
        public volatile bool Running;      // started, and not yet finished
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

        // Held while writing a file that runs in different folders share.
        private static readonly object files = new object();

        private static readonly Dictionary<string, object> folders = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        // Lock this while running an instruction in the folder. Two runs at
        // once in one folder would both continue the same session.
        public static object FolderLock(string folder)
        {
            string key = (folder ?? "").TrimEnd('\\', '/');
            lock (folders)
            {
                object found;
                if (!folders.TryGetValue(key, out found))
                {
                    found = new object();
                    folders[key] = found;
                }
                return found;
            }
        }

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
            job.Reply.Instruction = job.Instruction ?? job.Text;
            job.Reply.Follows = job.Follows;
            SessionCosts.Count(job.Reply, !job.Continue || job.FellBackToNewSession);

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
            lock (files) WriteLog(job, started, output, errors); // it picks an unused name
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
                errors = Platform.NotFoundMessage;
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
                string prompt;
                lock (files) prompt = ReplyFormats.WritePromptFile();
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

            ProcessStartInfo psi = Platform.ClaudeStartInfo(claude, args);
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
                if (!string.IsNullOrEmpty(job.Follows)) sb.AppendLine("Follows:  " + job.Follows);
                sb.AppendLine("Output:   " + (job.Mode ?? ""));
                if (reply.Turns > 0 && reply.SessionCostUsd >= 0)
                {
                    sb.AppendLine("Usage:    " + reply.Turns + (reply.Turns == 1 ? " turn" : " turns") +
                                  " (costs are estimates at API prices)");
                    sb.AppendLine("This request cost: " + (reply.RequestCostUsd >= 0 ? Dollars(reply.RequestCostUsd)
                                  : "not known, as Quick Send has no earlier total for this session"));
                    sb.AppendLine("Session total:     " + Dollars(reply.SessionCostUsd));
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
                string[] help = job.Problem == JobProblem.NotFound ? Platform.NotFoundHelp()
                              : job.Problem == JobProblem.SignIn ? Platform.SignInHelp(job.ClaudePath)
                              : new string[0];
                if (help.Length > 0)
                {
                    sb.AppendLine();
                    foreach (string line in help) sb.AppendLine(line);
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception)
            {
            }
        }

        private static string Dollars(double usd)
        {
            return "$" + usd.ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static bool Has(string text, string what)
        {
            return text != null && text.IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
