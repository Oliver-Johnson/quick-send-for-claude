// ---------------------------------------------------------------------------
// History: the messages you've sent from a folder and Claude's replies to
// them, read back from the logs. There's no separate store: each log ends
// with the reply's data as one line of JSON (ReplyLog.AppendData), so a reply
// reopens just as it was first shown. A log from before that was added is
// read back from its text as well as it can be.
//
// It also keeps track of which options and next steps have been sent from a
// reply, so they can be shown as sent, and words an option sent from an
// older reply so Claude knows which question it answers.
//
// Nothing here draws anything; the box lists History.For(folder), and the
// reply panel steps through it.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ClaudeQuickSend
{
    internal static class History
    {
        public const int MaxShown = 50;   // rows in the History list

        // What's known about one log file, kept while the file is unchanged.
        private sealed class Known
        {
            public long Length;
            public DateTime Written;      // UTC
            public string Folder;
            public string Follows;        // the log an option or next step answered
            public string Sent;           // ... and the option or step itself
            public DateTime Finished;
            public Reply Reply;           // read the first time it's needed
        }

        private static readonly object gate = new object();
        private static readonly Dictionary<string, Known> known = new Dictionary<string, Known>(StringComparer.Ordinal);
        // Options and next steps sent from replies, by the file name of the
        // reply's log, with when they were sent.
        private static readonly Dictionary<string, Dictionary<string, DateTime>> sent =
            new Dictionary<string, Dictionary<string, DateTime>>(StringComparer.OrdinalIgnoreCase);
        // Instructions queued or running, by folder.
        private static readonly Dictionary<string, int> pending = new Dictionary<string, int>(StringComparer.Ordinal);
        // The logs folder as last listed, newest first, and each folder's
        // share of it; listed again once a log is added or deleted.
        private static List<string> listed;
        private static DateTime listedAt;
        private static readonly Dictionary<string, List<string>> byFolder = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // The folder's messages, newest first, at most max of them.
        public static List<Reply> For(string folder, int max)
        {
            var list = new List<Reply>();
            lock (gate)
            {
                foreach (string path in LogsFor(folder))
                {
                    Reply r = Load(path);
                    if (r != null) list.Add(r);
                    if (list.Count >= max) break;
                }
            }
            return list;
        }

        // How many messages the folder has.
        public static int Count(string folder)
        {
            lock (gate)
            {
                return LogsFor(folder).Count;
            }
        }

        // The newest message from any folder, or null (Reply after a restart).
        public static Reply Newest()
        {
            lock (gate)
            {
                foreach (string path in AllLogs())
                {
                    Reply r = Load(path);
                    if (r != null) return r;
                }
            }
            return null;
        }

        // The message before (step -1) or after (step +1) this one in its
        // folder, or null.
        public static Reply Step(Reply reply, int step)
        {
            if (reply == null || reply.LogPath == null) return null;
            lock (gate)
            {
                List<string> logs = LogsFor(reply.Folder);
                int at = IndexOf(logs, reply.LogPath);
                if (at < 0) return null;
                int to = at - step; // newest first
                return to >= 0 && to < logs.Count ? Load(logs[to]) : null;
            }
        }

        // Where this message is in its folder's history: "3 of 12", or "".
        public static string Position(Reply reply)
        {
            if (reply == null || reply.LogPath == null) return "";
            lock (gate)
            {
                List<string> logs = LogsFor(reply.Folder);
                int at = IndexOf(logs, reply.LogPath);
                return at < 0 ? "" : (logs.Count - at) + " of " + logs.Count;
            }
        }

        // Whether nothing has been sent in this reply's folder since it came:
        // an option clicked now answers it with no need to say which.
        public static bool IsLatest(Reply reply)
        {
            if (reply == null || reply.LogPath == null) return true;
            lock (gate)
            {
                int waiting;
                if (pending.TryGetValue(FolderKey(reply.Folder), out waiting) && waiting > 0) return false;
                List<string> logs = LogsFor(reply.Folder);
                return logs.Count == 0 || SamePath(logs[0], reply.LogPath);
            }
        }

        // Whether this option or next step has already been sent from the
        // reply, and when.
        public static bool WasSent(Reply reply, string instruction, out DateTime when)
        {
            when = DateTime.MinValue;
            if (reply == null || reply.LogPath == null || instruction == null) return false;
            lock (gate)
            {
                LogsFor(reply.Folder); // reads which options the folder's later logs sent
                Dictionary<string, DateTime> s;
                return sent.TryGetValue(Path.GetFileName(reply.LogPath), out s) &&
                       s.TryGetValue(instruction.Trim(), out when);
            }
        }

        // For a question: "answered" once one of its options has been sent,
        // "needs your answer" while it's the latest thing in its folder, and
        // just "question" once the folder has moved on.
        public static string QuestionState(Reply reply)
        {
            DateTime when;
            foreach (string option in reply.Options)
            {
                if (WasSent(reply, option, out when)) return "answered";
            }
            return IsLatest(reply) ? "needs your answer" : "question";
        }

        // The line under a message in the History list: "Yesterday 14:32 \u00B7
        // 2 edits", or "14:05 \u00B7 answered" for a question.
        public static string ListMeta(Reply r)
        {
            var parts = new List<string>();
            parts.Add(TimeLabel(r.Finished));
            if (r.RunFailed) parts.Add("didn't finish");
            else if (r.Format == ReplyFormat.Question) parts.Add(QuestionState(r));
            else if (r.Status == ReplyStatus.Blocked) parts.Add("blocked");
            else if (r.Status == ReplyStatus.Partial) parts.Add("partly done");
            if (r.Format == ReplyFormat.Findings && r.Findings.Count > 0)
            {
                parts.Add(r.Findings.Count + (r.Findings.Count == 1 ? " finding" : " findings"));
            }
            string edits = r.EditSummary();
            if (edits.Length > 0) parts.Add(edits);
            return string.Join("  \u00B7  ", parts.ToArray());
        }

        // An instruction has been queued. Call Done when it has finished.
        public static void Queued(Job job)
        {
            lock (gate)
            {
                string key = FolderKey(job.Folder);
                int n;
                pending.TryGetValue(key, out n);
                pending[key] = n + 1;
                if (!string.IsNullOrEmpty(job.Follows))
                {
                    NoteSent(job.Follows, job.Instruction ?? job.Text, DateTime.Now);
                }
            }
        }

        public static void Done(Job job)
        {
            lock (gate)
            {
                string key = FolderKey(job.Folder);
                int n;
                if (pending.TryGetValue(key, out n)) pending[key] = Math.Max(0, n - 1);
            }
        }

        // An option or next step from an earlier reply, worded so Claude knows
        // what it answers, though the session has moved on since.
        public static string WithContext(Reply earlier, string choice)
        {
            bool question = earlier.Format == ReplyFormat.Question &&
                            Picks.Split(choice).TrueForAll(delegate(string c) { return earlier.Options.Contains(c); });
            var sb = new StringBuilder();
            sb.Append(choice.Trim());
            sb.Append("\n\n(");
            sb.Append(question ? "This answers the question in an earlier reply of yours, from "
                               : "This follows on from an earlier reply of yours, from ");
            sb.Append(WhenInWords(earlier.Finished));
            sb.Append(", not your latest one.");
            if (earlier.Instruction.Trim().Length > 0)
            {
                sb.Append(" I had asked: ").Append(Quoted(Clip(earlier.Instruction, 400)));
            }
            // For a question, the question and what Claude said about it.
            string said = earlier.Headline;
            if (question && earlier.Details.Trim().Length > 0) said = (said + " " + earlier.Details).Trim();
            if (said.Trim().Length > 0)
            {
                sb.Append(question ? " You asked: " : " You replied: ").Append(Quoted(Clip(said, 800)));
            }
            sb.Append(" The files may have changed since then, so check them before you edit anything.)");
            return sb.ToString();
        }

        // "In quotes", ending the sentence unless the quote already does.
        private static string Quoted(string text)
        {
            char last = text.Length > 0 ? text[text.Length - 1] : ' ';
            bool ends = last == '.' || last == '?' || last == '!' || last == '\u2026';
            return "\"" + text + "\"" + (ends ? "" : ".");
        }

        // "14:32", "Yesterday 14:32", "Tue 15 Dec 14:32" or "15 Dec 2025 14:32".
        public static string TimeLabel(DateTime t)
        {
            DateTime today = DateTime.Today;
            CultureInfo c = CultureInfo.InvariantCulture;
            if (t.Date == today) return t.ToString("HH:mm", c);
            if (t.Date == today.AddDays(-1)) return "Yesterday " + t.ToString("HH:mm", c);
            if (t.Date > today.AddDays(-7)) return t.ToString("ddd d MMM HH:mm", c);
            if (t.Year == today.Year) return t.ToString("d MMM HH:mm", c);
            return t.ToString("d MMM yyyy HH:mm", c);
        }

        private static string WhenInWords(DateTime t)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            if (t.Date == DateTime.Today) return t.ToString("HH:mm", c);
            if (t.Date == DateTime.Today.AddDays(-1)) return "yesterday at " + t.ToString("HH:mm", c);
            return t.ToString("ddd d MMM", c) + " at " + t.ToString("HH:mm", c);
        }

        private static string Clip(string text, int max)
        {
            string s = text.Replace("\r\n", " ").Replace('\n', ' ').Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length <= max ? s : s.Substring(0, max).TrimEnd() + "\u2026";
        }

        // ---- the logs -------------------------------------------------------

        // A reply that has just finished and been saved to its log.
        public static void Saved(Reply reply)
        {
            if (reply == null || reply.LogPath == null) return;
            lock (gate)
            {
                listed = null;
                Known k = Look(reply.LogPath);
                if (k != null) k.Reply = reply;
            }
        }

        // Every log, newest first. Logs are named by when they started, and
        // instructions in a folder run one at a time, so within a folder that's
        // also the order they ended.
        private static List<string> AllLogs()
        {
            DateTime changed = DateTime.MinValue;
            try
            {
                if (Directory.Exists(Paths.LogDir)) changed = Directory.GetLastWriteTimeUtc(Paths.LogDir);
            }
            catch (Exception)
            {
            }
            if (listed != null && changed == listedAt && changed != DateTime.MinValue) return listed;

            var files = new List<string>();
            try
            {
                if (Directory.Exists(Paths.LogDir)) files.AddRange(Directory.GetFiles(Paths.LogDir, "*.log"));
            }
            catch (Exception)
            {
            }
            files.Sort(delegate(string a, string b)
            {
                return string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a));
            });
            listed = files;
            listedAt = changed;
            byFolder.Clear();
            return files;
        }

        // The folder's logs, newest first. Reading them also notes the
        // options and next steps they sent.
        private static List<string> LogsFor(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return new List<string>();
            List<string> all = AllLogs();
            string key = FolderKey(folder);
            List<string> list;
            if (byFolder.TryGetValue(key, out list)) return list;
            list = new List<string>();
            foreach (string path in all)
            {
                Known k = Look(path);
                if (k != null && Paths.SameFolder(k.Folder, folder)) list.Add(path);
            }
            byFolder[key] = list;
            return list;
        }

        private static Reply Load(string path)
        {
            Known k = Look(path);
            if (k == null) return null;
            if (k.Reply == null) k.Reply = ReplyLog.Read(path);
            return k.Reply;
        }

        // What's known about a log, read again if it has changed.
        private static Known Look(string path)
        {
            long length;
            DateTime written;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                length = info.Length;
                written = info.LastWriteTimeUtc;
            }
            catch (Exception)
            {
                return null;
            }
            Known k;
            if (known.TryGetValue(path, out k) && k.Length == length && k.Written == written) return k;

            k = new Known();
            k.Length = length;
            k.Written = written;
            ReplyLog.ReadHead(path, out k.Folder, out k.Follows, out k.Sent, out k.Finished);
            known[path] = k;
            if (!string.IsNullOrEmpty(k.Follows) && !string.IsNullOrEmpty(k.Sent))
            {
                NoteSent(k.Follows, k.Sent, k.Finished);
            }
            return k;
        }

        private static void NoteSent(string log, string instruction, DateTime when)
        {
            Dictionary<string, DateTime> s;
            if (!sent.TryGetValue(log, out s))
            {
                s = new Dictionary<string, DateTime>(StringComparer.Ordinal);
                sent[log] = s;
            }
            foreach (string key in Picks.Split(instruction))
            {
                DateTime before;
                if (!s.TryGetValue(key, out before) || when < before) s[key] = when;
            }
        }

        private static int IndexOf(List<string> logs, string path)
        {
            for (int i = 0; i < logs.Count; i++)
            {
                if (SamePath(logs[i], path)) return i;
            }
            return -1;
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string FolderKey(string folder)
        {
            string key = (folder ?? "").TrimEnd('\\', '/');
            return Path.DirectorySeparatorChar == '\\' ? key.ToLowerInvariant() : key;
        }
    }

    // -----------------------------------------------------------------------
    // A reply in its log: written once the run has finished, and read back.
    // -----------------------------------------------------------------------
    internal static class ReplyLog
    {
        public const string DataHeading = "--- Reply data, for History ---";

        private const string YouHeading = "--- You ---";
        private const string ClaudeHeading = "--- Claude ---";
        private const string ShownHeading = "--- Reply as shown ---";
        private static readonly string[] EndHeadings =
        {
            "--- End of Claude Code's output ---", "--- Errors ---", DataHeading
        };

        // Adds the reply, as it was shown, to the end of its log.
        public static void AppendData(Reply reply)
        {
            if (reply == null || reply.LogPath == null) return;
            try
            {
                if (!File.Exists(reply.LogPath)) return;
                string nl = Environment.NewLine;
                File.AppendAllText(reply.LogPath, nl + DataHeading + nl + ToJson(reply) + nl, new UTF8Encoding(false));
                History.Saved(reply);
            }
            catch (Exception)
            {
            }
        }

        public static Reply Read(string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");
            }
            catch (Exception)
            {
                return null;
            }
            Reply r = null;
            string heading = "\n" + DataHeading + "\n";
            int at = text.LastIndexOf(heading, StringComparison.Ordinal);
            if (at >= 0)
            {
                try
                {
                    r = FromJson(Json.Parse(text.Substring(at + heading.Length)) as Dictionary<string, object>);
                }
                catch (Exception)
                {
                    r = null;
                }
            }
            if (r == null) r = FromText(text);
            r.LogPath = path;
            return r;
        }

        // The top of a log: its folder and when it finished, and for an
        // option or next step, the log it answered and what it sent.
        public static void ReadHead(string path, out string folder, out string follows, out string sentText, out DateTime finished)
        {
            folder = null;
            follows = null;
            sentText = null;
            finished = DateTime.MinValue;
            try
            {
                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    string line;
                    bool inYou = false;
                    var you = new StringBuilder();
                    for (int n = 0; n < 400 && (line = reader.ReadLine()) != null; n++)
                    {
                        if (inYou)
                        {
                            // An option or next step is one line, or several
                            // options a line each; anything after a blank line
                            // is what was added to it.
                            if (line.Length == 0 || line == ClaudeHeading) break;
                            if (you.Length > 0) you.Append('\n');
                            you.Append(line);
                            continue;
                        }
                        if (line == YouHeading)
                        {
                            if (follows == null) break;
                            inYou = true;
                            continue;
                        }
                        string value;
                        if (Field(line, "Folder", out value)) folder = value;
                        else if (Field(line, "Follows", out value)) follows = value;
                        else if (Field(line, "Finished", out value)) finished = ParseTime(value);
                    }
                    if (follows != null) sentText = you.ToString().Trim();
                }
            }
            catch (Exception)
            {
            }
        }

        private static bool Field(string line, string name, out string value)
        {
            value = null;
            if (!line.StartsWith(name + ":", StringComparison.Ordinal)) return false;
            value = line.Substring(name.Length + 1).Trim();
            return true;
        }

        private static DateTime ParseTime(string text)
        {
            DateTime t;
            if (DateTime.TryParseExact((text ?? "").Trim(), new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
            {
                return t;
            }
            return DateTime.MinValue;
        }

        // ---- the data, as JSON ---------------------------------------------

        private static string ToJson(Reply r)
        {
            var sb = new StringBuilder();
            sb.Append("{\"v\":1");
            Prop(sb, "folder", Q(r.Folder));
            Prop(sb, "instruction", Q(r.Instruction));
            if (!string.IsNullOrEmpty(r.Follows)) Prop(sb, "follows", Q(r.Follows));
            Prop(sb, "finished", Q(r.Finished.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)));
            Prop(sb, "structured", r.Structured ? "true" : "false");
            Prop(sb, "format", Q(r.Format.ToString()));
            Prop(sb, "status", Q(r.Status.ToString()));
            Prop(sb, "headline", Q(r.Headline));
            Prop(sb, "details", Q(r.Details));
            Prop(sb, "text", Q(r.Text));

            var groups = new List<string>();
            foreach (ChangeGroup g in r.Changelog)
            {
                groups.Add("{\"name\":" + Q(g.Name) + ",\"items\":" + Strings(g.Items) + "}");
            }
            Prop(sb, "changelog", "[" + string.Join(",", groups.ToArray()) + "]");

            var findings = new List<string>();
            foreach (Finding f in r.Findings)
            {
                findings.Add("{\"level\":" + Q(f.Level) + ",\"where\":" + Q(f.Where) + ",\"text\":" + Q(f.Text) + "}");
            }
            Prop(sb, "findings", "[" + string.Join(",", findings.ToArray()) + "]");
            Prop(sb, "options", Strings(r.Options));
            if (r.PickMany) Prop(sb, "pickMany", "true");
            Prop(sb, "suggestions", Strings(r.Suggestions));

            var denied = new List<string>();
            foreach (Denial d in r.Denied)
            {
                denied.Add("{\"text\":" + Q(d.Text) + ",\"rules\":" + Strings(d.Rules) + "}");
            }
            Prop(sb, "denied", "[" + string.Join(",", denied.ToArray()) + "]");

            var edits = new List<string>();
            foreach (FileEdit e in r.Edits)
            {
                var eb = new StringBuilder();
                eb.Append("{\"kind\":").Append(Q(e.Kind.ToString()));
                Prop(eb, "path", Q(e.FullPath));
                Prop(eb, "short", Q(e.ShortPath));
                Prop(eb, "before", Q(e.Before));
                Prop(eb, "after", Q(e.After));
                Prop(eb, "line", e.Line.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(e.Section)) Prop(eb, "section", Q(e.Section));
                if (e.EveryOccurrence) Prop(eb, "every", "true");
                eb.Append('}');
                edits.Add(eb.ToString());
            }
            Prop(sb, "edits", "[" + string.Join(",", edits.ToArray()) + "]");

            Prop(sb, "costUsd", Num(r.CostUsd));
            Prop(sb, "requestCostUsd", Num(r.RequestCostUsd));
            Prop(sb, "sessionCostUsd", Num(r.SessionCostUsd));
            Prop(sb, "durationMs", Num(r.DurationMs));
            Prop(sb, "turns", r.Turns.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(r.SessionId)) Prop(sb, "sessionId", Q(r.SessionId));
            Prop(sb, "streamRead", r.StreamRead ? "true" : "false");
            Prop(sb, "gotResult", r.GotResult ? "true" : "false");
            Prop(sb, "isError", r.IsError ? "true" : "false");
            sb.Append('}');
            return sb.ToString();
        }

        private static void Prop(StringBuilder sb, string name, string json)
        {
            sb.Append(",\"").Append(name).Append("\":").Append(json);
        }

        private static string Num(double d)
        {
            return d.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string Strings(List<string> items)
        {
            var quoted = new List<string>();
            foreach (string s in items) quoted.Add(Q(s));
            return "[" + string.Join(",", quoted.ToArray()) + "]";
        }

        // A JSON string. Control characters and surrogates are escaped, so
        // the line reads back exactly whatever the log's encoding does to them.
        private static string Q(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || char.IsSurrogate(c) || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static Reply FromJson(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var r = new Reply();
            r.Folder = Json.Str(d, "folder");
            r.Instruction = Json.Str(d, "instruction") ?? "";
            r.Follows = Json.Str(d, "follows");
            DateTime finished = ParseTime(Json.Str(d, "finished"));
            if (finished != DateTime.MinValue) r.Finished = finished;
            r.Structured = Json.Bool(d, "structured", false);
            r.Format = ParseEnum(Json.Str(d, "format"), ReplyFormat.Brief);
            r.Status = ParseEnum(Json.Str(d, "status"), ReplyStatus.Done);
            r.Headline = Json.Str(d, "headline") ?? "";
            r.Details = Json.Str(d, "details") ?? "";
            r.Text = Json.Str(d, "text") ?? "";

            foreach (Dictionary<string, object> g in Objects(d, "changelog"))
            {
                var group = new ChangeGroup();
                group.Name = Json.Str(g, "name") ?? "";
                group.Items.AddRange(StringList(g, "items"));
                r.Changelog.Add(group);
            }
            foreach (Dictionary<string, object> f in Objects(d, "findings"))
            {
                var finding = new Finding();
                finding.Level = Json.Str(f, "level") ?? "note";
                finding.Where = Json.Str(f, "where") ?? "";
                finding.Text = Json.Str(f, "text") ?? "";
                r.Findings.Add(finding);
            }
            r.Options.AddRange(StringList(d, "options"));
            r.PickMany = Json.Bool(d, "pickMany", false);
            r.Suggestions.AddRange(StringList(d, "suggestions"));
            foreach (Dictionary<string, object> x in Objects(d, "denied"))
            {
                var denial = new Denial();
                denial.Text = Json.Str(x, "text") ?? "";
                denial.Rules.AddRange(StringList(x, "rules"));
                r.Denied.Add(denial);
            }
            foreach (Dictionary<string, object> x in Objects(d, "edits"))
            {
                var e = new FileEdit();
                e.Kind = ParseEnum(Json.Str(x, "kind"), EditKind.Edit);
                e.FullPath = Json.Str(x, "path") ?? "";
                e.ShortPath = Json.Str(x, "short") ?? Path.GetFileName(e.FullPath);
                e.Before = Json.Str(x, "before") ?? "";
                e.After = Json.Str(x, "after") ?? "";
                e.Line = (int)Json.Num(x, "line", 0);
                e.Section = Json.Str(x, "section");
                e.EveryOccurrence = Json.Bool(x, "every", false);
                EditList.Measure(e);
                r.Edits.Add(e);
            }

            r.CostUsd = Json.Num(d, "costUsd", -1);
            r.RequestCostUsd = Json.Num(d, "requestCostUsd", -1);
            r.SessionCostUsd = Json.Num(d, "sessionCostUsd", -1);
            r.DurationMs = Json.Num(d, "durationMs", -1);
            r.Turns = (int)Json.Num(d, "turns", -1);
            r.SessionId = Json.Str(d, "sessionId");
            r.StreamRead = Json.Bool(d, "streamRead", false);
            r.GotResult = Json.Bool(d, "gotResult", false);
            r.IsError = Json.Bool(d, "isError", false);
            return r;
        }

        private static T ParseEnum<T>(string text, T fallback) where T : struct
        {
            T value;
            return text != null && Enum.TryParse(text, true, out value) ? value : fallback;
        }

        private static List<Dictionary<string, object>> Objects(Dictionary<string, object> d, string key)
        {
            var list = new List<Dictionary<string, object>>();
            List<object> items = Json.List(d, key);
            if (items == null) return list;
            foreach (object o in items)
            {
                var obj = o as Dictionary<string, object>;
                if (obj != null) list.Add(obj);
            }
            return list;
        }

        private static List<string> StringList(Dictionary<string, object> d, string key)
        {
            var list = new List<string>();
            List<object> items = Json.List(d, key);
            if (items == null) return list;
            foreach (object o in items)
            {
                var s = o as string;
                if (s != null) list.Add(s);
            }
            return list;
        }

        // ---- logs from before the data was added ----------------------------

        // Reads a reply back from the log's own text: the header, what you
        // sent, and the "Reply as shown" section (ReplyText.Render). Edits of
        // more than 60 lines were cut short there, and stay so.
        private static Reply FromText(string text)
        {
            var r = new Reply();
            string[] lines = text.Split('\n');

            int i = 0;
            DateTime started = DateTime.MinValue;
            int exitCode = 0;
            for (; i < lines.Length && lines[i].Trim().Length > 0; i++)
            {
                string value;
                string line = lines[i];
                if (Field(line, "Folder", out value)) r.Folder = value;
                else if (Field(line, "Follows", out value)) r.Follows = value;
                else if (Field(line, "Started", out value)) started = ParseTime(value);
                else if (Field(line, "Finished", out value))
                {
                    DateTime t = ParseTime(value);
                    if (t != DateTime.MinValue) r.Finished = t;
                }
                else if (Field(line, "Session", out value))
                {
                    int comma = value.LastIndexOf(", ", StringComparison.Ordinal);
                    string id = comma >= 0 ? value.Substring(comma + 2).Trim() : "";
                    if (id.Length >= 32 && id.IndexOf(' ') < 0) r.SessionId = id;
                }
                else if (Field(line, "Usage", out value)) r.Turns = LeadingInt(value, -1);
                else if (Field(line, "This request cost", out value)) r.RequestCostUsd = Dollars(value);
                else if (Field(line, "Session total", out value)) r.SessionCostUsd = Dollars(value);
                else if (Field(line, "Exit code", out value)) exitCode = LeadingInt(value, 0);
            }
            if (started != DateTime.MinValue && r.Finished >= started)
            {
                r.DurationMs = (r.Finished - started).TotalMilliseconds;
            }

            int you = Find(lines, YouHeading, i);
            int claude = Find(lines, ClaudeHeading, you + 1);
            int shown = Find(lines, ShownHeading, claude + 1);
            int end = lines.Length;
            foreach (string heading in EndHeadings)
            {
                int at = Find(lines, heading, Math.Max(shown, claude) + 1);
                if (at >= 0 && at < end) end = at;
            }

            if (you >= 0 && claude > you)
            {
                string sent = Join(lines, you + 1, claude).Trim();
                if (!string.IsNullOrEmpty(r.Follows))
                {
                    int blank = sent.IndexOf("\n\n", StringComparison.Ordinal);
                    if (blank > 0) sent = sent.Substring(0, blank).Trim();
                }
                r.Instruction = sent;
            }
            if (claude >= 0)
            {
                string said = Join(lines, claude + 1, shown > claude ? shown : end).Trim();
                if (said == "(no reply)" || said == "(Everything Claude said is in the reply below.)") said = "";
                r.Text = said;
            }

            if (shown >= 0)
            {
                ReadShown(lines, shown + 1, end, r);
            }
            else
            {
                r.Details = r.Text;
                r.Headline = ResponseBlock.FirstSentence(r.Text);
            }

            if (exitCode != 0)
            {
                r.Status = ReplyStatus.Failed;
                r.Options.Clear();
                r.Suggestions.Clear();
                if (exitCode == ClaudeRunner.NotFoundCode)
                {
                    r.Format = ReplyFormat.Brief;
                    r.Headline = "Couldn't find Claude Code.";
                }
                else if (!r.Structured || r.Headline.Length == 0)
                {
                    r.Headline = "The instruction in " + Paths.FolderName(r.Folder) + " didn't finish cleanly.";
                }
            }
            if (r.Headline.Length == 0) r.Headline = "Claude finished without a reply.";
            return r;
        }

        // The reply as ReplyText.Render wrote it: the headline, "(format,
        // status)", then the details or changelog, findings, options, next
        // steps, refusals and edits.
        private static void ReadShown(string[] lines, int from, int to, Reply r)
        {
            while (to > from && lines[to - 1].Trim().Length == 0) to--;
            if (from >= to) return;
            r.Headline = lines[from].Trim();
            int i = from + 1;
            if (i < to && lines[i].StartsWith("(", StringComparison.Ordinal) && lines[i].EndsWith(")", StringComparison.Ordinal))
            {
                string meta = lines[i].Substring(1, lines[i].Length - 2);
                r.Structured = meta.IndexOf("didn't choose a format", StringComparison.Ordinal) < 0;
                int semi = meta.IndexOf(';');
                if (semi >= 0) meta = meta.Substring(0, semi);
                int comma = meta.LastIndexOf(", ", StringComparison.Ordinal);
                if (comma >= 0)
                {
                    r.Format = FormatFromName(meta.Substring(0, comma));
                    r.Status = StatusFromName(meta.Substring(comma + 2));
                }
                i++;
            }

            // Split the rest at its headings, each after a blank line.
            var parts = new List<KeyValuePair<string, List<string>>>();
            string current = "";
            var body = new List<string>();
            for (; i < to; i++)
            {
                string line = lines[i];
                string heading = current.StartsWith("Edits", StringComparison.Ordinal) ? null : HeadingOf(line);
                if (heading != null && i > from && lines[i - 1].Trim().Length == 0)
                {
                    parts.Add(new KeyValuePair<string, List<string>>(current, body));
                    current = heading;
                    body = new List<string>();
                    continue;
                }
                body.Add(line);
            }
            parts.Add(new KeyValuePair<string, List<string>>(current, body));

            foreach (KeyValuePair<string, List<string>> part in parts)
            {
                switch (part.Key)
                {
                    case "": ReadDetails(part.Value, r); break;
                    case "Findings:": ReadFindings(part.Value, r); break;
                    case "Options:": ReadItems(part.Value, r.Options, true); break;
                    case Picks.LogHeading:
                        ReadItems(part.Value, r.Options, true);
                        r.PickMany = true;
                        break;
                    case "Suggested next:": ReadItems(part.Value, r.Suggestions, false); break;
                    case "Claude wasn't allowed to:": ReadDenied(part.Value, r); break;
                    default: ReadEdits(part.Value, r); break;
                }
            }
            if (!r.Structured && r.Details.Length == 0) r.Details = r.Text;
        }

        private static string HeadingOf(string line)
        {
            string l = line.TrimEnd();
            if (l == "Findings:" || l == "Options:" || l == Picks.LogHeading || l == "Suggested next:" || l == "Claude wasn't allowed to:") return l;
            if (l.StartsWith("Edits (", StringComparison.Ordinal) && l.EndsWith("):", StringComparison.Ordinal)) return "Edits";
            return null;
        }

        // The details, then for a changelog its groups: each a name followed
        // by "  - " lines.
        private static void ReadDetails(List<string> lines, Reply r)
        {
            var paragraphs = new List<List<string>>();
            var para = new List<string>();
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0)
                {
                    if (para.Count > 0) paragraphs.Add(para);
                    para = new List<string>();
                }
                else
                {
                    para.Add(line);
                }
            }
            if (para.Count > 0) paragraphs.Add(para);

            int groupsFrom = paragraphs.Count;
            if (r.Format == ReplyFormat.Changelog)
            {
                while (groupsFrom > 0 && IsGroup(paragraphs[groupsFrom - 1])) groupsFrom--;
            }
            var details = new List<string>();
            for (int p = 0; p < groupsFrom; p++)
            {
                if (details.Count > 0) details.Add("");
                details.AddRange(paragraphs[p]);
            }
            r.Details = string.Join("\n", details.ToArray()).Trim();
            for (int p = groupsFrom; p < paragraphs.Count; p++)
            {
                var g = new ChangeGroup();
                g.Name = paragraphs[p][0].Trim();
                for (int k = 1; k < paragraphs[p].Count; k++) g.Items.Add(paragraphs[p][k].Substring(4).Trim());
                r.Changelog.Add(g);
            }
        }

        private static bool IsGroup(List<string> para)
        {
            if (para.Count < 2 || para[0].StartsWith(" ", StringComparison.Ordinal)) return false;
            for (int k = 1; k < para.Count; k++)
            {
                if (!para[k].StartsWith("  - ", StringComparison.Ordinal)) return false;
            }
            return true;
        }

        // "  [error] results.tex, line 88: Figure 4 is never referenced."
        private static void ReadFindings(List<string> lines, Reply r)
        {
            Finding last = null;
            foreach (string line in lines)
            {
                if (line.StartsWith("  [", StringComparison.Ordinal))
                {
                    int close = line.IndexOf(']');
                    if (close > 3)
                    {
                        var f = new Finding();
                        f.Level = line.Substring(3, close - 3).Trim();
                        string rest = line.Substring(close + 1).Trim();
                        int colon = rest.IndexOf(": ", StringComparison.Ordinal);
                        if (colon > 0 && colon <= 80)
                        {
                            f.Where = rest.Substring(0, colon);
                            rest = rest.Substring(colon + 2);
                        }
                        f.Text = rest;
                        r.Findings.Add(f);
                        last = f;
                        continue;
                    }
                }
                if (last != null && line.Trim().Length > 0) last.Text += "\n" + line;
            }
        }

        // "  1. Add a column" or "  - Do the same for the conclusion".
        private static void ReadItems(List<string> lines, List<string> into, bool numbered)
        {
            foreach (string line in lines)
            {
                string l = line.Trim();
                if (l.Length == 0) continue;
                if (numbered)
                {
                    int dot = l.IndexOf(". ", StringComparison.Ordinal);
                    if (dot > 0 && LeadingInt(l, -1) >= 0) l = l.Substring(dot + 2);
                }
                else if (l.StartsWith("- ", StringComparison.Ordinal))
                {
                    l = l.Substring(2);
                }
                into.Add(l.Trim());
            }
        }

        // "  - Bash: python fit.py  (would need Bash(python:*))"
        private static void ReadDenied(List<string> lines, Reply r)
        {
            foreach (string line in lines)
            {
                string l = line.Trim();
                if (!l.StartsWith("- ", StringComparison.Ordinal)) continue;
                l = l.Substring(2);
                var d = new Denial();
                int need = l.LastIndexOf("  (would need ", StringComparison.Ordinal);
                if (need >= 0 && l.EndsWith(")", StringComparison.Ordinal))
                {
                    string rules = l.Substring(need + 14, l.Length - need - 15);
                    foreach (string rule in rules.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)) d.Rules.Add(rule.Trim());
                    l = l.Substring(0, need);
                }
                d.Text = l.Trim();
                r.Denied.Add(d);
            }
        }

        //
        //   intro.tex (Introduction - line 12)
        //     Before:
        //       ...6-space indented lines...
        //     After:
        //       ...
        private static void ReadEdits(List<string> lines, Reply r)
        {
            FileEdit e = null;
            StringBuilder into = null;
            var before = new StringBuilder();
            var after = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                bool fileLine = line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal);
                if (fileLine)
                {
                    Finish(e, before, after, r);
                    e = new FileEdit();
                    before.Length = 0;
                    after.Length = 0;
                    into = null;
                    ReadFileLine(line.Substring(2), r.Folder, e);
                    continue;
                }
                if (e == null) continue;
                string t = line.Trim();
                if (line.StartsWith("    ", StringComparison.Ordinal) && !line.StartsWith("      ", StringComparison.Ordinal))
                {
                    if (t == "Before:") { e.Kind = EditKind.Edit; into = before; continue; }
                    if (t == "After:") { into = after; continue; }
                    if (t == "New file:") { e.Kind = EditKind.NewFile; into = after; continue; }
                    if (t == "Wrote the whole file:") { e.Kind = EditKind.WholeFile; into = after; continue; }
                }
                if (into == null) continue;
                // A blank line just before the next file is the gap between them.
                if (line.Length == 0 && i + 1 < lines.Count && lines[i + 1].StartsWith("  ", StringComparison.Ordinal) &&
                    !lines[i + 1].StartsWith("   ", StringComparison.Ordinal))
                {
                    continue;
                }
                if (into.Length > 0) into.Append('\n');
                into.Append(line.Length >= 6 ? line.Substring(6) : line.TrimStart());
            }
            Finish(e, before, after, r);
        }

        private static void Finish(FileEdit e, StringBuilder before, StringBuilder after, Reply r)
        {
            if (e == null) return;
            e.Before = before.ToString();
            e.After = after.ToString();
            if (e.Before == "(nothing)") e.Before = "";
            if (e.After == "(removed)") e.After = "";
            EditList.Measure(e);
            r.Edits.Add(e);
        }

        // "chapters/intro.tex (Introduction \u00B7 line 12 \u00B7 every occurrence)"
        private static void ReadFileLine(string text, string folder, FileEdit e)
        {
            text = text.TrimEnd();
            string path = text, where = "";
            if (text.EndsWith(")", StringComparison.Ordinal))
            {
                // The first " (" that leaves a file that's there, or else the first.
                int first = text.IndexOf(" (", StringComparison.Ordinal);
                int split = first;
                for (int at = first; at >= 0; at = text.IndexOf(" (", at + 2, StringComparison.Ordinal))
                {
                    if (folder != null && File.Exists(Combine(folder, text.Substring(0, at))))
                    {
                        split = at;
                        break;
                    }
                }
                if (split >= 0)
                {
                    path = text.Substring(0, split);
                    where = text.Substring(split + 2, text.Length - split - 3);
                }
            }
            e.ShortPath = path;
            e.FullPath = folder != null ? Combine(folder, path) : path;
            var section = new List<string>();
            foreach (string part in where.Split(new[] { " \u00B7 " }, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = part.Trim();
                if (p == "every occurrence") e.EveryOccurrence = true;
                else if (p.StartsWith("line ", StringComparison.Ordinal) && LeadingInt(p.Substring(5), -1) > 0) e.Line = LeadingInt(p.Substring(5), 0);
                else section.Add(p);
            }
            if (section.Count > 0) e.Section = string.Join(" \u00B7 ", section.ToArray());
        }

        private static string Combine(string folder, string path)
        {
            try
            {
                return Path.Combine(folder, path);
            }
            catch (ArgumentException)
            {
                return path;
            }
        }

        private static ReplyFormat FormatFromName(string name)
        {
            foreach (ReplyFormat f in Enum.GetValues(typeof(ReplyFormat)))
            {
                if (ReplyText.FormatName(f) == name.Trim()) return f;
            }
            return ReplyFormat.Brief;
        }

        private static ReplyStatus StatusFromName(string name)
        {
            foreach (ReplyStatus s in Enum.GetValues(typeof(ReplyStatus)))
            {
                if (ReplyText.StatusName(s) == name.Trim()) return s;
            }
            return ReplyStatus.Done;
        }

        private static int Find(string[] lines, string heading, int from)
        {
            if (from < 0) return -1;
            for (int i = from; i < lines.Length; i++)
            {
                if (lines[i].TrimEnd() == heading) return i;
            }
            return -1;
        }

        private static string Join(string[] lines, int from, int to)
        {
            var sb = new StringBuilder();
            for (int i = from; i < to && i < lines.Length; i++)
            {
                if (i > from) sb.Append('\n');
                sb.Append(lines[i]);
            }
            return sb.ToString();
        }

        private static int LeadingInt(string text, int fallback)
        {
            int n = 0, digits = 0;
            foreach (char c in (text ?? "").TrimStart())
            {
                if (c < '0' || c > '9') break;
                n = n * 10 + (c - '0');
                if (++digits > 9) break;
            }
            return digits > 0 ? n : fallback;
        }

        private static double Dollars(string text)
        {
            double d;
            string t = (text ?? "").Trim();
            if (t.StartsWith("$", StringComparison.Ordinal) &&
                double.TryParse(t.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                return d;
            }
            return -1;
        }
    }
}
