// ---------------------------------------------------------------------------
// Claude's replies: what Claude is asked to send back, reading the run's
// output, the <response> block Claude ends with, and the edits it made.
// Nothing here draws anything; ReplyViews.cs shows a Reply on screen.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeQuickSend
{
    // -----------------------------------------------------------------------
    // The instructions added to Claude's system prompt on every run
    // (--append-system-prompt-file). Claude picks the format that suits each
    // reply and ends with a <response> block the app reads.
    // -----------------------------------------------------------------------
    internal static class ReplyFormats
    {
        public const string Prompt =
@"# Replying through Claude Quick Send

This instruction came from Claude Quick Send, a small box the user types into while reading their document. They don't see a terminal. When you finish, the app shows your reply as a small bubble over what they're reading, and for most formats a panel they can open from it. Text outside the block below only goes into a log file, so put everything the user needs inside it.

End your final message with exactly one block like this:

<response format=""FORMAT"" status=""STATUS"">
<headline>What you did or found, as one plain sentence of at most about 90 characters.</headline>
...the parts your chosen format needs...
</response>

STATUS is one of:
- done: you did what was asked.
- partial: you did some of it. Say what's left in <details>.
- blocked: you couldn't do it. The headline says why.

FORMAT is whichever of these fits the reply best:

brief
  A small change or a quick confirmation, where the headline says it all. Add <details> only if there's something worth reading later.
  Suits: ""fix the typo on line 40"", ""compile it"".

changes
  You edited a few passages and the user will want to compare the wording before and after. The app shows the exact before and after of every edit you made, so don't repeat the text. Add <details> only for reasons the edits themselves don't show.
  Suits: ""tighten this paragraph"", ""rephrase the abstract"".

changelog
  Many edits, or edits spread over several sections or files, where a grouped list is quicker to take in than every before and after. One short line per change saying where it was, under whichever of these headings apply: ### Added, ### Changed, ### Fixed, ### Removed. The user can still open each edit's before and after.
  <changelog>
  ### Fixed
  - Spelling of ""modelling"" made consistent (intro.tex, methods.tex)
  ### Changed
  - Abstract cut to 150 words (main.tex)
  </changelog>
  Suits: ""use British spelling throughout"", ""work through the reviewer's comments"".

answer
  The user asked a question or wanted something explained, and the answer matters more than any edit. Put it in <details> as short Markdown (paragraphs, ""-"" lists, **bold**, `code`) that reads well in a narrow panel.
  Suits: ""what does equation 3 say?"", ""is this citation right?"".

findings
  You checked or reviewed something and have a list of points, each tied to a place. Don't fix them unless you were asked to. One tag per point, most serious first:
  <finding level=""error"" where=""results.tex, line 88"">Figure 4 is never referenced in the text.</finding>
  level is error (wrong or broken), warning (probably a problem) or note (a suggestion).
  Suits: ""proofread section 2 but don't change it"", ""why won't it compile?"".

question
  You need the user to decide before you go on, because the instruction is ambiguous or a wrong guess would be costly to undo. Make no edits yet. Ask in <details>, then give 2 to 4 options, each a complete instruction they can send back with one click:
  <option>Tighten the paragraph that starts ""In this work""</option>
  When the options don't rule each other out and the user may well want several, add select=""many"" to the response tag: <response format=""question"" status=""done"" select=""many"">. The user then ticks any number of them and sends them together. Give 2 to 6 options, each one separate piece of work that makes sense alone or with any of the others, and don't add an ""all of these"" option. Leave select out when only one can be right.
  Suits one choice: ""tighten the paragraph"" when there are two it could be. Suits several: ""improve the introduction"" when there are four separate things you could do.

For every format:
- Keep the headline plain text, with no Markdown or LaTeX.
- When there's an obvious next step, you may add up to two <suggest> tags, each an instruction worded as the user would send it. Most replies need none.
- Write tag contents as plain text without escaping anything. LaTeX is fine.
- In <details>, findings and changelog lines, maths in $...$ or $$...$$ is typeset, and so are \ce{...} and \SI{...}{...}. Use it where an equation, symbol or unit reads better than plain text. Put LaTeX source the user should paste into their document in a ``` block, which is shown exactly as written.
- Write the block once, at the very end of your final message.
";

        // Writes the prompt where Claude Code can read it, and returns the path
        // (null if it couldn't be written).
        public static string WritePromptFile()
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                string path = Path.Combine(Paths.DataDir, "reply-formats.md");
                string text = Prompt.Replace("\r\n", "\n");
                if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != text)
                {
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                }
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    // -----------------------------------------------------------------------
    // What a finished run sent back
    // -----------------------------------------------------------------------
    internal enum ReplyFormat
    {
        Brief, Changes, Changelog, Answer, Findings, Question
    }

    internal enum ReplyStatus
    {
        Done, Partial, Blocked, Failed
    }

    internal enum EditKind
    {
        Edit,      // part of a file changed: Before and After hold the changed lines
        NewFile,   // a file Claude created: After holds what it wrote
        WholeFile  // a file Claude wrote over, with no record of what was there
    }

    internal sealed class FileEdit
    {
        public EditKind Kind;
        public string FullPath;
        public string ShortPath;          // relative to the folder Claude worked in
        public string Before = "";
        public string After = "";
        public int Line;                  // where it is now (from 1), 0 if unknown
        public string Section;            // the nearest heading above it, or null
        public bool EveryOccurrence;      // replace_all
        public List<DiffPiece> Diff = new List<DiffPiece>();
        public int WordsAdded, WordsRemoved;

        public string Location
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(Section)) parts.Add(Section);
                if (Line > 0) parts.Add("line " + Line);
                if (EveryOccurrence) parts.Add("every occurrence");
                return string.Join(" \u00B7 ", parts.ToArray());
            }
        }
    }

    // A tool call Claude Code refused because it isn't on the allow-list.
    internal sealed class Denial
    {
        public string Text;                                       // "Bash: latexmk -pdf main.tex"
        public readonly List<string> Rules = new List<string>();  // what would allow it, e.g. Bash(latexmk:*)
    }

    internal sealed class Finding
    {
        public string Level = "note";     // error, warning or note
        public string Where = "";
        public string Text = "";
    }

    internal sealed class ChangeGroup
    {
        public string Name;
        public readonly List<string> Items = new List<string>();
    }

    internal sealed class Reply
    {
        public string Folder;
        public DateTime Finished = DateTime.Now;
        public string LogPath;
        public string Instruction = "";   // what you typed, or the option or next step you clicked
        public string Follows;            // for an option or next step: the file name of the log it answered

        public bool Structured;           // Claude ended with a <response> block
        public ReplyFormat Format = ReplyFormat.Brief;
        public ReplyStatus Status = ReplyStatus.Done;
        public string Headline = "";
        public string Details = "";
        public readonly List<ChangeGroup> Changelog = new List<ChangeGroup>();
        public readonly List<Finding> Findings = new List<Finding>();
        public readonly List<string> Options = new List<string>();
        public bool PickMany;             // a question where several options can be sent together
        public readonly HashSet<string> Picked = new HashSet<string>(StringComparer.Ordinal); // ... those ticked but not sent yet
        public readonly List<string> Suggestions = new List<string>();

        public readonly List<FileEdit> Edits = new List<FileEdit>();
        public readonly List<Denial> Denied = new List<Denial>();  // what Claude asked to do but wasn't allowed

        // The allow-list rules that would let every refused call run.
        public List<string> RulesToAllow()
        {
            var rules = new List<string>();
            foreach (Denial d in Denied)
            {
                foreach (string rule in d.Rules)
                {
                    if (!rules.Contains(rule)) rules.Add(rule);
                }
            }
            return rules;
        }

        public string Text = "";          // Claude's final message, without the block
        public bool StreamRead;           // the output was read as stream-json
        public bool GotResult;            // ... and it ended with a result message
        public bool IsError;
        public double CostUsd = -1;        // as Claude Code reports it: the session's running total
        public double RequestCostUsd = -1; // what this request alone cost, if known (SessionCosts)
        public double SessionCostUsd = -1; // what the whole session has cost so far
        public double DurationMs = -1;
        public int Turns = -1;
        public string SessionId;

        public int FileCount
        {
            get
            {
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (FileEdit e in Edits) files.Add(e.FullPath);
                return files.Count;
            }
        }

        // The run failed, or Claude couldn't do it. A question isn't a failure,
        // whatever status Claude gave it, unless the run itself failed.
        public bool Failed
        {
            get
            {
                return Status == ReplyStatus.Failed ||
                       (Status == ReplyStatus.Blocked && Format != ReplyFormat.Question);
            }
        }

        public bool RunFailed
        {
            get { return Status == ReplyStatus.Failed; }
        }

        // "3 edits in 2 files", "1 edit", or "" when nothing changed.
        public string EditSummary()
        {
            if (Edits.Count == 0) return "";
            string s = Edits.Count + (Edits.Count == 1 ? " edit" : " edits");
            int files = FileCount;
            if (files > 1) s += " in " + files + " files";
            return s;
        }
    }

    // -----------------------------------------------------------------------
    // Reading `claude -p --output-format stream-json --verbose`, one line at a
    // time as it arrives: what Claude is doing now, the edits that went
    // through, and the final result.
    // -----------------------------------------------------------------------
    internal sealed class ClaudeStream
    {
        private sealed class ToolCall
        {
            public string Name;
            public Dictionary<string, object> Input;
        }

        private readonly string folder;
        private readonly Action<string> activity;
        private readonly Dictionary<string, ToolCall> calls = new Dictionary<string, ToolCall>();
        private readonly Reply reply = new Reply();
        private string lastText;
        private string resultText;

        public ClaudeStream(string folder, Action<string> activity)
        {
            this.folder = folder;
            this.activity = activity;
            reply.Folder = folder;
        }

        public void Feed(string line)
        {
            if (line == null) return;
            line = line.Trim();
            if (line.Length < 2 || line[0] != '{') return;
            Dictionary<string, object> msg;
            try
            {
                msg = Json.Parse(line) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return;
            }
            if (msg == null) return;
            reply.StreamRead = true;
            // Messages from inside a subagent aren't part of the main conversation.
            if (Json.Get(msg, "parent_tool_use_id") != null) return;
            switch (Json.Str(msg, "type"))
            {
                case "assistant": OnAssistant(msg); break;
                case "user": OnUser(msg); break;
                case "result": OnResult(msg); break;
            }
        }

        // Call once the process has exited. rawOutput is everything it wrote,
        // used as the reply when the output wasn't stream-json.
        public Reply Finish(string rawOutput)
        {
            string text = resultText ?? (reply.StreamRead ? lastText : rawOutput);
            try
            {
                EditList.Tidy(reply, folder);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
            ResponseBlock.Read(text ?? "", reply);
            return reply;
        }

        private void OnAssistant(Dictionary<string, object> msg)
        {
            List<object> content = Json.List(Json.Dict(msg, "message"), "content");
            if (content == null) return;
            var text = new StringBuilder();
            bool usedTool = false;
            foreach (object o in content)
            {
                var block = o as Dictionary<string, object>;
                if (block == null) continue;
                string type = Json.Str(block, "type");
                if (type == "text")
                {
                    text.Append(Json.Str(block, "text"));
                }
                else if (type == "tool_use")
                {
                    var call = new ToolCall();
                    call.Name = Json.Str(block, "name") ?? "";
                    call.Input = Json.Dict(block, "input") ?? new Dictionary<string, object>();
                    string id = Json.Str(block, "id");
                    if (id != null) calls[id] = call;
                    Report(Describe(call));
                    usedTool = true;
                }
            }
            if (text.Length > 0)
            {
                lastText = text.ToString();
                if (!usedTool) Report("Writing the reply");
            }
        }

        private void OnUser(Dictionary<string, object> msg)
        {
            List<object> content = Json.List(Json.Dict(msg, "message"), "content");
            if (content == null) return;
            var results = new List<Dictionary<string, object>>();
            foreach (object o in content)
            {
                var block = o as Dictionary<string, object>;
                if (block != null && Json.Str(block, "type") == "tool_result") results.Add(block);
            }
            if (results.Count == 0) return;

            // The tool's own record of what it did (for Edit: the patch and the
            // file as it was). Only clear-cut when the message holds one result.
            object record = results.Count == 1 ? Json.Get(msg, "tool_use_result") : null;
            foreach (Dictionary<string, object> result in results)
            {
                string id = Json.Str(result, "tool_use_id");
                ToolCall call;
                if (id == null || !calls.TryGetValue(id, out call)) continue;
                calls.Remove(id);
                if (!IsEditTool(call.Name)) continue;
                if (Json.Bool(result, "is_error", false) || record is string) continue; // the edit didn't happen
                try
                {
                    CaptureEdit(call, record as Dictionary<string, object>);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
            }
            Report("Thinking");
        }

        private void OnResult(Dictionary<string, object> msg)
        {
            reply.GotResult = true;
            resultText = Json.Str(msg, "result");
            reply.IsError = Json.Bool(msg, "is_error", false);
            reply.CostUsd = Json.Num(msg, "total_cost_usd", -1);
            reply.DurationMs = Json.Num(msg, "duration_ms", -1);
            reply.Turns = (int)Json.Num(msg, "num_turns", -1);
            reply.SessionId = Json.Str(msg, "session_id");
            List<object> denials = Json.List(msg, "permission_denials");
            if (denials == null) return;
            foreach (object o in denials)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                string tool = Json.Str(d, "tool_name") ?? "a tool";
                Dictionary<string, object> input = Json.Dict(d, "tool_input");
                string what = DescribeDenial(tool, input);
                if (reply.Denied.Exists(x => x.Text == what)) continue;
                var denial = new Denial();
                denial.Text = what;
                denial.Rules.AddRange(Permissions.RulesFor(tool, input));
                reply.Denied.Add(denial);
            }
        }

        private void Report(string what)
        {
            if (activity == null) return;
            try
            {
                activity(what);
            }
            catch (Exception)
            {
            }
        }

        private static bool IsEditTool(string name)
        {
            return name == "Edit" || name == "MultiEdit" || name == "Write";
        }

        // ---- edits ---------------------------------------------------------

        private void CaptureEdit(ToolCall call, Dictionary<string, object> record)
        {
            string path = (record != null ? Json.Str(record, "filePath") : null) ?? Json.Str(call.Input, "file_path");
            if (string.IsNullOrEmpty(path)) return;
            bool every = Json.Bool(call.Input, "replace_all", false);
            bool isWrite = call.Name == "Write";

            if (record != null)
            {
                bool created = isWrite && (Json.Str(record, "type") == "create" ||
                                           (record.ContainsKey("originalFile") && record["originalFile"] == null));
                if (created)
                {
                    Add(EditKind.NewFile, path, "", Json.Str(record, "content") ?? Json.Str(call.Input, "content"), 0, false);
                    return;
                }
                List<object> patch = Json.List(record, "structuredPatch");
                if (patch != null && patch.Count > 0)
                {
                    AddHunks(path, patch, every);
                    return;
                }
                if (patch != null && isWrite) return; // wrote the same text back
                string oldString = Json.Str(record, "oldString");
                if (oldString != null)
                {
                    Add(EditKind.Edit, path, oldString, Json.Str(record, "newString"), 0, every);
                    return;
                }
            }

            // No record from the tool: go by what Claude asked it to do.
            if (isWrite)
            {
                Add(EditKind.WholeFile, path, "", Json.Str(call.Input, "content"), 0, false);
                return;
            }
            List<object> edits = Json.List(call.Input, "edits");
            if (edits != null)
            {
                foreach (object o in edits)
                {
                    var e = o as Dictionary<string, object>;
                    if (e == null) continue;
                    Add(EditKind.Edit, path, Json.Str(e, "old_string"), Json.Str(e, "new_string"), 0,
                        Json.Bool(e, "replace_all", false));
                }
                return;
            }
            Add(EditKind.Edit, path, Json.Str(call.Input, "old_string"), Json.Str(call.Input, "new_string"), 0, every);
        }

        // A patch hunk mixes unchanged lines (" "), removed ("-") and added
        // ("+"). Each unbroken run of removed and added lines becomes one edit,
        // so a word changed mid-paragraph shows its whole line or paragraph.
        private void AddHunks(string path, List<object> patch, bool every)
        {
            foreach (object o in patch)
            {
                var hunk = o as Dictionary<string, object>;
                List<object> lines = Json.List(hunk, "lines");
                if (lines == null) continue;
                int newLine = (int)Json.Num(hunk, "newStart", 0);
                var before = new List<string>();
                var after = new List<string>();
                int startLine = 0;
                foreach (object l in lines)
                {
                    string line = (l as string ?? "").TrimEnd('\r');
                    char mark = line.Length > 0 ? line[0] : ' ';
                    string body = line.Length > 0 ? line.Substring(1) : "";
                    if (mark == '-' || mark == '+')
                    {
                        if (before.Count == 0 && after.Count == 0) startLine = newLine;
                        if (mark == '-')
                        {
                            before.Add(body);
                        }
                        else
                        {
                            after.Add(body);
                            newLine++;
                        }
                    }
                    else if (mark == '\\')
                    {
                        // "\ No newline at end of file"
                    }
                    else
                    {
                        Flush(path, before, after, startLine, every);
                        newLine++;
                    }
                }
                Flush(path, before, after, startLine, every);
            }
        }

        private void Flush(string path, List<string> before, List<string> after, int line, bool every)
        {
            if (before.Count == 0 && after.Count == 0) return;
            Add(EditKind.Edit, path, string.Join("\n", before.ToArray()), string.Join("\n", after.ToArray()), line, every);
            before.Clear();
            after.Clear();
        }

        private void Add(EditKind kind, string path, string before, string after, int line, bool every)
        {
            var e = new FileEdit();
            e.Kind = kind;
            e.FullPath = path.Replace('/', Path.DirectorySeparatorChar);
            e.Before = (before ?? "").Replace("\r\n", "\n");
            e.After = (after ?? "").Replace("\r\n", "\n");
            e.Line = line;
            e.EveryOccurrence = every;
            reply.Edits.Add(e);
        }

        // ---- describing what Claude is doing --------------------------------

        private static string Describe(ToolCall call)
        {
            string file = FileName(Json.Str(call.Input, "file_path") ?? Json.Str(call.Input, "notebook_path"));
            switch (call.Name)
            {
                case "Read": return "Reading " + file;
                case "Edit":
                case "MultiEdit": return "Editing " + file;
                case "Write": return "Writing " + file;
                case "Glob":
                case "Grep": return "Searching";
                case "Bash":
                case "PowerShell": return "Running " + FirstWord(Json.Str(call.Input, "command"));
                case "TodoWrite": return "Planning";
                case "WebFetch":
                case "WebSearch": return "Looking online";
                default: return "Working";
            }
        }

        private static string DescribeDenial(string tool, Dictionary<string, object> input)
        {
            string detail = Json.Str(input, "command") ?? Json.Str(input, "file_path") ?? Json.Str(input, "url");
            if (string.IsNullOrEmpty(detail)) return tool;
            detail = detail.Replace("\r", " ").Replace("\n", " ").Trim();
            if (detail.Length > 90) detail = detail.Substring(0, 87) + "...";
            return tool + ": " + detail;
        }

        private static string FileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "a file";
            try
            {
                return Path.GetFileName(path.TrimEnd('\\', '/'));
            }
            catch (ArgumentException)
            {
                return path;
            }
        }

        private static string FirstWord(string command)
        {
            if (string.IsNullOrEmpty(command)) return "a command";
            string first = command.Trim().Split(new[] { ' ', '\t', '\n' }, 2)[0].Trim('"', '\'', '&');
            try
            {
                first = Path.GetFileNameWithoutExtension(first);
            }
            catch (ArgumentException)
            {
            }
            return first.Length > 0 ? first : "a command";
        }
    }

    // -----------------------------------------------------------------------
    // The <response> block at the end of Claude's final message. Read
    // leniently: tag contents are taken as written (LaTeX and & included),
    // and a reply without a block still gets a headline.
    // -----------------------------------------------------------------------
    internal static class ResponseBlock
    {
        private static readonly Regex OpeningRx = new Regex(@"<response(?=[\s>])", RegexOptions.IgnoreCase);
        private static readonly Regex ClosingRx = new Regex(@"</response\s*>", RegexOptions.IgnoreCase);
        private static readonly Regex AttrRx = new Regex("([A-Za-z_][\\w-]*)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')");

        public static void Read(string text, Reply reply)
        {
            text = (text ?? "").Replace("\r\n", "\n");
            MatchCollection openings = OpeningRx.Matches(text);
            Match opening = openings.Count > 0 ? openings[openings.Count - 1] : null;
            int openEnd = opening != null ? text.IndexOf('>', opening.Index) : -1;
            if (opening == null || openEnd < 0)
            {
                ReadUnstructured(text, reply);
                return;
            }

            Match closing = ClosingRx.Match(text, openEnd);
            string attrs = text.Substring(opening.Index + opening.Length, openEnd - opening.Index - opening.Length);
            string inner = closing.Success
                ? text.Substring(openEnd + 1, closing.Index - openEnd - 1)
                : text.Substring(openEnd + 1);

            // Whatever Claude wrote around the block (minus a code fence it may
            // have put the block in) is kept for the log.
            string before = Regex.Replace(text.Substring(0, opening.Index), "```[A-Za-z]*\\s*$", "");
            string after = closing.Success ? Regex.Replace(text.Substring(closing.Index + closing.Length), "^\\s*```", "") : "";
            reply.Text = (before.TrimEnd() + "\n\n" + after.Trim()).Trim();

            reply.Structured = true;
            Dictionary<string, string> a = Attributes(attrs);
            string format, status, select;
            a.TryGetValue("format", out format);
            a.TryGetValue("status", out status);
            a.TryGetValue("select", out select);
            reply.Status = ParseStatus(status);

            reply.Headline = OneLine(Tag(inner, "headline"));
            reply.Details = Tag(inner, "details");
            ReadChangelog(Tag(inner, "changelog"), reply);
            foreach (Match m in Tags(inner, "finding"))
            {
                var f = new Finding();
                Dictionary<string, string> fa = Attributes(m.Groups[1].Value);
                string level, where;
                if (fa.TryGetValue("level", out level)) f.Level = NormaliseLevel(level);
                if (fa.TryGetValue("where", out where)) f.Where = Unescape(where);
                f.Text = Clean(m.Groups[2].Value);
                if (f.Text.Length > 0) reply.Findings.Add(f);
            }
            foreach (Match m in Tags(inner, "option"))
            {
                string option = OneLine(Clean(m.Groups[2].Value));
                if (option.Length > 0) reply.Options.Add(option);
            }
            reply.PickMany = reply.Options.Count > 1 && Picks.IsMany(select);
            foreach (Match m in Tags(inner, "suggest"))
            {
                string s = OneLine(Clean(m.Groups[2].Value));
                if (s.Length > 0 && reply.Suggestions.Count < 2) reply.Suggestions.Add(s);
            }

            reply.Format = ParseFormat(format, reply);
            if (reply.Headline.Length == 0)
            {
                reply.Headline = FirstSentence(reply.Details.Length > 0 ? reply.Details : reply.Text);
            }
            if (reply.Headline.Length == 0) reply.Headline = DefaultHeadline(reply);
        }

        private static void ReadUnstructured(string text, Reply reply)
        {
            reply.Text = text.Trim();
            reply.Details = reply.Text;
            reply.Headline = FirstSentence(reply.Text);
            if (reply.Headline.Length == 0) reply.Headline = DefaultHeadline(reply);
            reply.Format = reply.Edits.Count > 0 ? ReplyFormat.Changes
                         : reply.Text.Length > 240 ? ReplyFormat.Answer
                         : ReplyFormat.Brief;
        }

        private static string DefaultHeadline(Reply reply)
        {
            if (reply.Edits.Count > 0) return "Made " + reply.EditSummary() + ".";
            return "Claude finished without a reply.";
        }

        private static ReplyFormat ParseFormat(string format, Reply reply)
        {
            switch ((format ?? "").Trim().ToLowerInvariant())
            {
                case "brief":
                case "summary":
                case "note": return ReplyFormat.Brief;
                case "changes":
                case "change":
                case "diff":
                case "before-after":
                case "beforeafter": return ReplyFormat.Changes;
                case "changelog":
                case "list": return ReplyFormat.Changelog;
                case "answer":
                case "explanation": return ReplyFormat.Answer;
                case "findings":
                case "review":
                case "issues": return ReplyFormat.Findings;
                case "question":
                case "choice": return ReplyFormat.Question;
            }
            // No format, or one we don't know: go by what the block holds.
            if (reply.Options.Count > 0) return ReplyFormat.Question;
            if (reply.Findings.Count > 0) return ReplyFormat.Findings;
            if (reply.Changelog.Count > 0) return ReplyFormat.Changelog;
            if (reply.Edits.Count > 0) return ReplyFormat.Changes;
            return reply.Details.Length > 240 ? ReplyFormat.Answer : ReplyFormat.Brief;
        }

        private static ReplyStatus ParseStatus(string status)
        {
            switch ((status ?? "").Trim().ToLowerInvariant())
            {
                case "partial": return ReplyStatus.Partial;
                case "blocked":
                case "failed":
                case "error": return ReplyStatus.Blocked;
                default: return ReplyStatus.Done;
            }
        }

        private static string NormaliseLevel(string level)
        {
            string l = (level ?? "").Trim().ToLowerInvariant();
            if (l.StartsWith("err") || l == "high" || l == "critical") return "error";
            if (l.StartsWith("warn") || l == "medium") return "warning";
            return "note";
        }

        private static void ReadChangelog(string text, Reply reply)
        {
            if (text.Length == 0) return;
            ChangeGroup group = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#"))
                {
                    group = new ChangeGroup();
                    group.Name = line.TrimStart('#').Trim().TrimEnd(':').Trim();
                    reply.Changelog.Add(group);
                    continue;
                }
                bool bullet = line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("\u2022");
                string item = bullet ? line.Substring(line.StartsWith("\u2022") ? 1 : 2).Trim() : line;
                if (group == null)
                {
                    group = new ChangeGroup();
                    group.Name = "Changed";
                    reply.Changelog.Add(group);
                }
                if (!bullet && group.Items.Count > 0)
                {
                    group.Items[group.Items.Count - 1] += " " + item; // a wrapped line
                }
                else
                {
                    group.Items.Add(item);
                }
            }
            reply.Changelog.RemoveAll(g => g.Items.Count == 0);
        }

        // ---- tags ----------------------------------------------------------

        private static MatchCollection Tags(string inner, string name)
        {
            return Regex.Matches(inner, "<" + name + "(\\s[^>]*)?>(.*?)</" + name + "\\s*>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
        }

        // The first <name>...</name>, or to the end of the line if it was
        // never closed. "" if there isn't one.
        private static string Tag(string inner, string name)
        {
            MatchCollection all = Tags(inner, name);
            if (all.Count > 0) return Clean(all[0].Groups[2].Value);
            Match open = Regex.Match(inner, "<" + name + "(\\s[^>]*)?>([^\\n<]*)", RegexOptions.IgnoreCase);
            return open.Success ? Clean(open.Groups[2].Value) : "";
        }

        private static Dictionary<string, string> Attributes(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in AttrRx.Matches(text ?? ""))
            {
                result[m.Groups[1].Value] = m.Groups[2].Success && m.Groups[2].Length > 0 ? m.Groups[2].Value : m.Groups[3].Value;
            }
            return result;
        }

        // Trims, removes the indentation the block was written with, and undoes
        // the few escapes Claude might use despite being asked not to.
        private static string Clean(string text)
        {
            string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            int indent = int.MaxValue;
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0) continue;
                int n = 0;
                while (n < line.Length && (line[n] == ' ' || line[n] == '\t')) n++;
                indent = Math.Min(indent, n);
            }
            if (indent == int.MaxValue) indent = 0;
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (i > 0) sb.Append('\n');
                sb.Append(line.Length >= indent ? line.Substring(indent).TrimEnd() : line.Trim());
            }
            return Unescape(sb.ToString().Trim('\n', ' ', '\t'));
        }

        private static string Unescape(string text)
        {
            return text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");
        }

        private static string OneLine(string text)
        {
            return Regex.Replace(text ?? "", "\\s+", " ").Trim();
        }

        // A headline for a reply that didn't give one: its first sentence,
        // without Markdown, cut at a word if it's long.
        public static string FirstSentence(string text)
        {
            foreach (string raw in MarkdownTable.Flatten(text).Replace("\r\n", "\n").Split('\n'))
            {
                string line = Regex.Replace(raw, "[*_`#>]+", "").Trim();
                if (line.StartsWith("- ")) line = line.Substring(2);
                if (line.Length == 0) continue;
                int stop = -1;
                for (int i = 20; i < line.Length - 1 && i < 140; i++)
                {
                    if ((line[i] == '.' || line[i] == '!' || line[i] == '?') && line[i + 1] == ' ')
                    {
                        stop = i + 1;
                        break;
                    }
                }
                if (stop > 0) line = line.Substring(0, stop);
                if (line.Length > 120)
                {
                    int cut = line.LastIndexOf(' ', 110);
                    line = line.Substring(0, cut > 60 ? cut : 110).TrimEnd(',', ';', ':') + "\u2026";
                }
                return line;
            }
            return "";
        }
    }

    // -----------------------------------------------------------------------
    // Tidying the captured edits once the run is over: folding an edit of an
    // edit into one, then finding where each one is now and what changed.
    // -----------------------------------------------------------------------
    internal static class EditList
    {
        private const int MaxFileBytes = 8 * 1024 * 1024;

        public static void Tidy(Reply reply, string folder)
        {
            var merged = new List<FileEdit>();
            foreach (FileEdit e in reply.Edits)
            {
                // Claude often edits the same passage twice; show it once, from
                // the first version to the last.
                if (e.Kind == EditKind.Edit && e.Before.Length > 0)
                {
                    FileEdit host = null;
                    for (int i = merged.Count - 1; i >= 0 && host == null; i--)
                    {
                        FileEdit m = merged[i];
                        if (m.Kind != EditKind.WholeFile &&
                            string.Equals(m.FullPath, e.FullPath, StringComparison.OrdinalIgnoreCase) &&
                            m.After.Contains(e.Before))
                        {
                            host = m;
                        }
                    }
                    if (host != null)
                    {
                        host.After = ReplaceFirst(host.After, e.Before, e.After);
                        continue;
                    }
                }
                merged.Add(e);
            }
            merged.RemoveAll(m => m.Kind == EditKind.Edit && m.Before == m.After);

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var fileOrder = new List<string>();
            foreach (FileEdit e in merged)
            {
                e.ShortPath = ShortPath(e.FullPath, folder);
                string content;
                if (!files.TryGetValue(e.FullPath, out content))
                {
                    content = ReadText(e.FullPath);
                    files[e.FullPath] = content;
                    fileOrder.Add(e.FullPath.ToLowerInvariant());
                }
                if (content != null && e.Kind == EditKind.Edit)
                {
                    int pos = e.After.Length > 0 ? content.IndexOf(e.After, StringComparison.Ordinal) : -1;
                    if (pos >= 0) e.Line = LineAt(content, pos);
                    else if (e.Line > 0) pos = OffsetOfLine(content, e.Line);
                    if (pos >= 0) e.Section = Sections.At(content, pos, e.FullPath);
                }

                Measure(e);
            }

            // In the order you'd read them: file by file (first edited first),
            // then down each file.
            var sorted = new List<KeyValuePair<int, FileEdit>>();
            for (int i = 0; i < merged.Count; i++) sorted.Add(new KeyValuePair<int, FileEdit>(i, merged[i]));
            sorted.Sort(delegate(KeyValuePair<int, FileEdit> a, KeyValuePair<int, FileEdit> b)
            {
                int order = fileOrder.IndexOf(a.Value.FullPath.ToLowerInvariant())
                    .CompareTo(fileOrder.IndexOf(b.Value.FullPath.ToLowerInvariant()));
                if (order == 0 && a.Value.Line > 0 && b.Value.Line > 0) order = a.Value.Line.CompareTo(b.Value.Line);
                return order != 0 ? order : a.Key.CompareTo(b.Key);
            });
            reply.Edits.Clear();
            foreach (KeyValuePair<int, FileEdit> pair in sorted) reply.Edits.Add(pair.Value);
        }

        // The word-level diff of an edit and how many words it added and cut.
        // Also used for an edit read back from a log, which keeps only the
        // text before and after.
        public static void Measure(FileEdit e)
        {
            if (e.Kind == EditKind.Edit)
            {
                // Prose is compared as paragraphs, so the source's line
                // wrapping (and any change to it) doesn't show.
                bool prose = Prose.IsProse(e.FullPath);
                e.Diff = prose ? WordDiff.Compute(Prose.Reflow(e.Before), Prose.Reflow(e.After), true)
                               : WordDiff.Compute(e.Before, e.After, false);
                e.WordsAdded = WordDiff.CountWords(e.Diff, DiffKind.Added);
                e.WordsRemoved = WordDiff.CountWords(e.Diff, DiffKind.Removed);
            }
            else
            {
                e.Diff = new List<DiffPiece> { new DiffPiece(DiffKind.Added, e.After) };
                e.WordsAdded = WordDiff.CountWords(e.Diff, DiffKind.Added);
                e.WordsRemoved = 0;
            }
        }

        private static string ReplaceFirst(string text, string find, string with)
        {
            int at = text.IndexOf(find, StringComparison.Ordinal);
            return at < 0 ? text : text.Substring(0, at) + with + text.Substring(at + find.Length);
        }

        private static string ShortPath(string path, string folder)
        {
            if (!string.IsNullOrEmpty(folder))
            {
                char sep = Path.DirectorySeparatorChar;
                string root = folder.Replace('/', sep).TrimEnd(sep) + sep;
                if (path.StartsWith(root, sep == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return path.Substring(root.Length);
                }
            }
            try
            {
                return Path.GetFileName(path);
            }
            catch (ArgumentException)
            {
                return path;
            }
        }

        private static string ReadText(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxFileBytes) return null;
                return File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n");
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int LineAt(string text, int pos)
        {
            int line = 1;
            for (int i = 0; i < pos && i < text.Length; i++)
            {
                if (text[i] == '\n') line++;
            }
            return line;
        }

        private static int OffsetOfLine(string text, int line)
        {
            int at = 0;
            for (int n = 1; n < line; n++)
            {
                int next = text.IndexOf('\n', at);
                if (next < 0) return -1;
                at = next + 1;
            }
            return at;
        }
    }

    // -----------------------------------------------------------------------
    // A Markdown table in a reply:
    //
    //     | Part  | Needed? |
    //     |-------|:-------:|
    //     | Check | Yes     |
    //
    // The views draw it; this reads it and shares out the width.
    // -----------------------------------------------------------------------
    internal enum ColumnAlign { Left, Centre, Right }

    internal sealed class MarkdownTable
    {
        private static readonly Regex DividerRx = new Regex(@"^\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?$");
        // Where a | belongs to the cell: inside code or maths, or escaped.
        private static readonly Regex KeepRx = new Regex(
            @"`[^`]+`|\$\$.+?\$\$|\\\(.+?\\\)" +
            @"|(?<![\\$])\$(?=[^\s$])(?:\\.|[^$\\])+?(?<=[^\s\\])\$(?!\d)|\\\|");
        private static readonly Regex BreakRx = new Regex(@"`[^`]+`|<br\s*/?>", RegexOptions.IgnoreCase);

        public ColumnAlign[] Aligns;
        public readonly List<string[]> Rows = new List<string[]>();   // the headings first

        // The table starting at line `from`, and the line it ends on. Null if
        // the line doesn't start one.
        public static MarkdownTable Read(string[] lines, int from, out int end)
        {
            end = from;
            if (from + 1 >= lines.Length || lines[from].IndexOf('|') < 0) return null;
            string divider = lines[from + 1].Trim();
            if (divider.IndexOf('|') < 0 || !DividerRx.IsMatch(divider)) return null;
            string[] marks = divider.Trim('|').Split('|');
            string head = lines[from].Trim();
            List<string> cells = Cells(head, marks.Length);
            if (cells.Count != marks.Length) return null;

            var table = new MarkdownTable();
            table.Aligns = new ColumnAlign[marks.Length];
            for (int i = 0; i < marks.Length; i++)
            {
                string mark = marks[i].Trim();
                if (mark.EndsWith(":")) table.Aligns[i] = mark.StartsWith(":") ? ColumnAlign.Centre : ColumnAlign.Right;
            }
            table.Rows.Add(cells.ToArray());
            end = from + 1;
            bool barred = head.StartsWith("|");
            for (int k = from + 2; k < lines.Length; k++)
            {
                string line = lines[k].Trim();
                if (barred ? !line.StartsWith("|") : line.IndexOf('|') < 0 || Regex.IsMatch(line, "^(```|>|#)")) break;
                cells = Cells(line, marks.Length);
                // A short row is filled out with empty cells, a long one cut.
                var row = new string[marks.Length];
                for (int i = 0; i < row.Length; i++) row[i] = i < cells.Count ? cells[i] : "";
                table.Rows.Add(row);
                end = k;
            }
            return table;
        }

        // Splits a row at each | that isn't in code or maths. If that doesn't
        // give the number expected, splits at every | that isn't escaped: a
        // dollar sign may not have been maths after all.
        private static List<string> Cells(string line, int expected)
        {
            List<string> cells = Split(line, true);
            if (cells.Count == expected) return cells;
            List<string> plain = Split(line, false);
            return plain.Count == expected ? plain : cells;
        }

        private static List<string> Split(string line, bool keepSpans)
        {
            var cells = new List<string>();
            var cell = new StringBuilder();
            int at = line.StartsWith("|") ? 1 : 0;
            while (at < line.Length)
            {
                if (keepSpans)
                {
                    Match m = KeepRx.Match(line, at);
                    int bar = line.IndexOf('|', at);
                    if (m.Success && (bar < 0 || m.Index < bar))
                    {
                        cell.Append(line, at, m.Index + m.Length - at);
                        at = m.Index + m.Length;
                        continue;
                    }
                }
                if (line[at] == '\\' && at + 1 < line.Length && line[at + 1] == '|')
                {
                    cell.Append("\\|");
                    at += 2;
                }
                else if (line[at] == '|')
                {
                    cells.Add(Clean(cell));
                    cell.Clear();
                    at++;
                }
                else
                {
                    cell.Append(line[at++]);
                }
            }
            // Nothing is left after a closing |.
            if (cell.ToString().Trim().Length > 0 || !line.EndsWith("|")) cells.Add(Clean(cell));
            return cells;
        }

        private static string Clean(StringBuilder cell)
        {
            string text = cell.ToString().Replace("\\|", "|").Trim();
            return BreakRx.Replace(text, m => m.Value[0] == '`' ? m.Value : "\n");
        }

        // Tables in a text turned into plain lines, for where only a line or
        // two of it is shown.
        public static string Flatten(string text)
        {
            if (text == null || text.IndexOf('|') < 0) return text ?? "";
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            var result = new List<string>();
            bool code = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim().StartsWith("```")) code = !code;
                int end = i;
                MarkdownTable table = code ? null : Read(lines, i, out end);
                if (table == null)
                {
                    result.Add(lines[i]);
                    continue;
                }
                foreach (string[] row in table.Rows)
                {
                    var filled = new List<string>();
                    foreach (string cell in row)
                    {
                        if (cell.Length > 0) filled.Add(cell.Replace('\n', ' '));
                    }
                    result.Add(string.Join(", ", filled.ToArray()) + ";");
                }
                i = end;
            }
            return string.Join("\n", result.ToArray());
        }

        // Column widths that fit the space: each starts at the least it can
        // take, and the rest is shared equally, except that no column gets
        // more than it can use. Wider than the space only if the least widths
        // are.
        public static double[] Fit(double[] least, double[] natural, double available)
        {
            var widths = (double[])least.Clone();
            double spare = available;
            foreach (double w in least) spare -= w;
            while (spare > 0.5)
            {
                int wanting = 0;
                for (int i = 0; i < widths.Length; i++) if (natural[i] - widths[i] > 0.01) wanting++;
                if (wanting == 0) break;
                double share = spare / wanting;
                for (int i = 0; i < widths.Length; i++)
                {
                    double add = Math.Min(share, Math.Max(0, natural[i] - widths[i]));
                    widths[i] += add;
                    spare -= add;
                }
            }
            return widths;
        }
    }

    // The heading an edit sits under, for LaTeX and Markdown files.
    internal static class Sections
    {
        private static readonly Regex TexHeading = new Regex(
            @"\\(?:part|chapter|section|subsection|subsubsection)\*?\s*(?:\[[^\]]*\]\s*)?\{", RegexOptions.Compiled);
        private static readonly Regex TexAbstract = new Regex(@"\\(begin|end)\s*\{abstract\}", RegexOptions.Compiled);
        private static readonly Regex MdHeading = new Regex(@"^#{1,6}[ \t]+(.+?)[ \t#]*$", RegexOptions.Compiled | RegexOptions.Multiline);

        public static string At(string content, int pos, string path)
        {
            string ext;
            try
            {
                ext = Path.GetExtension(path).ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (ext == ".tex" || ext == ".ltx")
            {
                string best = null;
                int bestAt = -1;
                foreach (Match m in TexHeading.Matches(content))
                {
                    if (m.Index > pos) break;
                    best = Braced(content, m.Index + m.Length);
                    bestAt = m.Index;
                }
                // Inside the abstract, which has no \section of its own.
                bool inAbstract = false;
                foreach (Match m in TexAbstract.Matches(content))
                {
                    if (m.Index > pos) break;
                    if (m.Index > bestAt) inAbstract = m.Groups[1].Value == "begin";
                }
                if (inAbstract) return "Abstract";
                return best == null ? null : Tidy(best);
            }
            if (ext == ".md" || ext == ".markdown")
            {
                string best = null;
                foreach (Match m in MdHeading.Matches(content))
                {
                    if (m.Index > pos) break;
                    best = m.Groups[1].Value;
                }
                return best == null ? null : Tidy(best);
            }
            return null;
        }

        private static string Braced(string text, int start)
        {
            int depth = 1;
            var sb = new StringBuilder();
            for (int i = start; i < text.Length && sb.Length < 200; i++)
            {
                char c = text[i];
                if (c == '{') depth++;
                else if (c == '}' && --depth == 0) break;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Tidy(string heading)
        {
            string s = Regex.Replace(heading, @"\\[A-Za-z]+\*?", " ");
            s = s.Replace("{", "").Replace("}", "").Replace("$", "").Replace("~", " ").Replace("\\", "");
            s = Regex.Replace(s, "\\s+", " ").Trim();
            if (s.Length > 48) s = s.Substring(0, 46).TrimEnd() + "\u2026";
            return s.Length > 0 ? s : null;
        }
    }

    // -----------------------------------------------------------------------
    // Word-level differences between two pieces of text
    // -----------------------------------------------------------------------
    internal enum DiffKind
    {
        Same, Removed, Added
    }

    internal struct DiffPiece
    {
        public readonly DiffKind Kind;
        public readonly string Text;

        public DiffPiece(DiffKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }
    }

    // -----------------------------------------------------------------------
    // LaTeX and Markdown source wrapped at a fixed width, joined back into
    // paragraphs for the changes view, the way they come out when typeset.
    // Line breaks that mean something stay: blank lines, \\, comments,
    // \begin and \end, headings, list items, display maths, and everything in
    // a verbatim block, a table or a picture.
    // -----------------------------------------------------------------------
    internal static class Prose
    {
        private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".tex", ".ltx", ".latex", ".md", ".markdown", ".txt", ".rst"
        };

        // A line that ends where it does on purpose.
        private static readonly Regex EndsLineRx = new Regex(
            @"\\\\\*?(\[[^\]]*\])?$" +                                // \\ or \\[2pt]
            @"|(?<!\\)%" +                                            // a comment
            @"|^\\(begin|end)\{" +
            @"|\\(begin|end)\{[^}]*\}(\[[^\]]*\]|\{[^{}]*\})*$" +
            @"|^\\[A-Za-z]+\*?(\[[^\]]*\]|\{[^{}]*\}|\{[^{}]*\{[^{}]*\}[^{}]*\})*$" + // a command on its own: \centering, \label{..}, \section{..}
            @"|^(\\\[|\$\$)|(\\\]|\$\$)$" +
            @"|^(#{1,6}\s|\||```)",
            RegexOptions.Compiled);

        // A line that starts something new.
        private static readonly Regex StartsLineRx = new Regex(
            @"^\\(begin|end|item|part|chapter|section|subsection|subsubsection|paragraph|subparagraph" +
            @"|label|caption|centering|includegraphics|hline|toprule|midrule|bottomrule|cline|noindent|par" +
            @"|newpage|clearpage|bibliography|bibliographystyle|printbibliography|maketitle|tableofcontents" +
            @"|appendix|input|include|vspace|bigskip|medskip|smallskip)(?![A-Za-z])" +
            @"|^(\\\[|\\\]|\$\$|%)" +
            @"|^(#{1,6}\s|>|\||```|[-*+]\s|\d+[.)]\s)",
            RegexOptions.Compiled);

        // Environments shown line by line, as written.
        private static readonly Regex KeepLinesRx = new Regex(
            @"\\begin\{(verbatim|Verbatim|lstlisting|minted|alltt|comment|tikzpicture|axis|tabular\*?|tabularx|longtable)\}",
            RegexOptions.Compiled);

        public static bool IsProse(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && Extensions.Contains(System.IO.Path.GetExtension(path));
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        public static string Reflow(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\n') < 0) return text;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder(lines[0]);
            string blockEnd = BlockEnd(lines[0], null);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (blockEnd == null && !Breaks(lines[i - 1], line))
                {
                    int end = sb.Length;
                    while (end > 0 && (sb[end - 1] == ' ' || sb[end - 1] == '\t')) end--;
                    sb.Length = end;
                    sb.Append(' ');
                    sb.Append(line.TrimStart(' ', '\t'));
                }
                else
                {
                    sb.Append('\n');
                    sb.Append(line);
                }
                blockEnd = BlockEnd(line, blockEnd);
            }
            return sb.ToString();
        }

        private static bool Breaks(string before, string after)
        {
            string a = before.Trim(), b = after.Trim();
            return a.Length == 0 || b.Length == 0 || EndsLineRx.IsMatch(a) || StartsLineRx.IsMatch(b);
        }

        // What closes the block a line opens (or the one it's in), or null if
        // the next line break is an ordinary one.
        private static string BlockEnd(string line, string inside)
        {
            if (inside != null) return line.Contains(inside) ? null : inside;
            if (line.TrimStart().StartsWith("```")) return "```";
            Match m = KeepLinesRx.Match(line);
            if (!m.Success) return null;
            string end = "\\end{" + m.Groups[1].Value + "}";
            return line.IndexOf(end, m.Index, StringComparison.Ordinal) >= 0 ? null : end;
        }
    }

    internal static class WordDiff
    {
        // LaTeX commands, words (with inner apostrophes), line breaks, runs of
        // spaces, and anything else one character at a time.
        private const string TokenPattern =
            @"\\[A-Za-z]+|[\p{L}\p{N}_]+(?:['\u2019][\p{L}\p{N}]+)*|\n|[ \t]+|.";
        private static readonly Regex TokenRx = new Regex(TokenPattern, RegexOptions.Compiled | RegexOptions.Singleline);
        // For prose: each formula is one token as well, so a change inside it
        // shows the old formula and the new one whole, ready to typeset.
        private static readonly Regex ProseTokenRx = new Regex(TexSpans.Pattern + "|" + TokenPattern,
            RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex WordRx = new Regex(@"[\p{L}\p{N}]+", RegexOptions.Compiled);
        private const long MaxCells = 2000000;

        public static List<DiffPiece> Compute(string before, string after, bool prose)
        {
            List<string> a = Tokens(before, prose), b = Tokens(after, prose);
            int pre = 0;
            while (pre < a.Count && pre < b.Count && a[pre] == b[pre]) pre++;
            int suf = 0;
            while (suf < a.Count - pre && suf < b.Count - pre && a[a.Count - 1 - suf] == b[b.Count - 1 - suf]) suf++;

            var raw = new List<DiffPiece>();
            Emit(raw, DiffKind.Same, a, 0, pre);
            int n = a.Count - pre - suf, m = b.Count - pre - suf;
            if ((long)n * m > MaxCells || n == 0 || m == 0)
            {
                Emit(raw, DiffKind.Removed, a, pre, n);
                Emit(raw, DiffKind.Added, b, pre, m);
            }
            else
            {
                // Longest common subsequence of the middle part.
                var len = new int[n + 1, m + 1];
                for (int i = n - 1; i >= 0; i--)
                {
                    for (int j = m - 1; j >= 0; j--)
                    {
                        len[i, j] = a[pre + i] == b[pre + j] ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
                    }
                }
                int x = 0, y = 0;
                while (x < n && y < m)
                {
                    if (a[pre + x] == b[pre + y])
                    {
                        raw.Add(new DiffPiece(DiffKind.Same, a[pre + x]));
                        x++;
                        y++;
                    }
                    else if (len[x + 1, y] >= len[x, y + 1])
                    {
                        raw.Add(new DiffPiece(DiffKind.Removed, a[pre + x]));
                        x++;
                    }
                    else
                    {
                        raw.Add(new DiffPiece(DiffKind.Added, b[pre + y]));
                        y++;
                    }
                }
                Emit(raw, DiffKind.Removed, a, pre + x, n - x);
                Emit(raw, DiffKind.Added, b, pre + y, m - y);
            }
            Emit(raw, DiffKind.Same, a, a.Count - suf, suf);
            return Tidy(raw);
        }

        public static int CountWords(List<DiffPiece> pieces, DiffKind kind)
        {
            int count = 0;
            foreach (DiffPiece p in pieces)
            {
                if (p.Kind != kind) continue;
                // A formula counts as one word, however long its source is.
                string text = p.Text.IndexOf('$') >= 0 || p.Text.IndexOf('\\') >= 0
                    ? TexSpans.Rx.Replace(p.Text, m => TexSpans.IsMaths(m) ? " x " : m.Value)
                    : p.Text;
                count += WordRx.Matches(text).Count;
            }
            return count;
        }

        // Long unchanged stretches cut down to the words either side of a
        // change, so a one-word edit in a long paragraph is easy to spot.
        public static List<DiffPiece> Shorten(List<DiffPiece> pieces, int keep)
        {
            int total = 0;
            foreach (DiffPiece p in pieces) total += p.Text.Length;
            if (total <= 4 * keep + 100) return pieces;
            var result = new List<DiffPiece>();
            for (int i = 0; i < pieces.Count; i++)
            {
                DiffPiece p = pieces[i];
                if (p.Kind != DiffKind.Same || p.Text.Length <= 2 * keep + 40)
                {
                    result.Add(p);
                    continue;
                }
                string t;
                if (pieces.Count == 1) t = Head(p.Text, 2 * keep) + "\u2026";
                else if (i == 0) t = "\u2026" + Tail(p.Text, keep);
                else if (i == pieces.Count - 1) t = Head(p.Text, keep) + "\u2026";
                else t = Head(p.Text, keep) + " \u2026 " + Tail(p.Text, keep);
                result.Add(new DiffPiece(DiffKind.Same, t));
            }
            return result;
        }

        private static string Head(string text, int keep)
        {
            int cut = text.LastIndexOf(' ', Math.Min(keep, text.Length - 1));
            if (cut <= keep / 2) cut = keep;
            return text.Substring(0, TexSpans.OutsideMaths(text, cut, true)).TrimEnd();
        }

        private static string Tail(string text, int keep)
        {
            int from = text.Length - keep;
            int cut = text.IndexOf(' ', from);
            int start = cut >= 0 && cut < from + keep / 2 ? cut + 1 : from;
            return text.Substring(TexSpans.OutsideMaths(text, start, false)).TrimStart();
        }

        private static List<string> Tokens(string text, bool prose)
        {
            var list = new List<string>();
            foreach (Match m in (prose ? ProseTokenRx : TokenRx).Matches(text ?? "")) list.Add(m.Value);
            return list;
        }

        private static void Emit(List<DiffPiece> into, DiffKind kind, List<string> tokens, int start, int count)
        {
            if (count <= 0) return;
            var sb = new StringBuilder();
            for (int i = start; i < start + count; i++) sb.Append(tokens[i]);
            into.Add(new DiffPiece(kind, sb.ToString()));
        }

        private static List<DiffPiece> Tidy(List<DiffPiece> raw)
        {
            List<DiffPiece> pieces = Merge(raw);
            // A space or a lone punctuation mark between two changes reads
            // better as part of one change than as an island of "unchanged".
            var spread = new List<DiffPiece>();
            for (int i = 0; i < pieces.Count; i++)
            {
                DiffPiece p = pieces[i];
                bool between = i > 0 && i < pieces.Count - 1 &&
                               pieces[i - 1].Kind != DiffKind.Same && pieces[i + 1].Kind != DiffKind.Same;
                if (p.Kind == DiffKind.Same && between && IsFiller(p.Text))
                {
                    spread.Add(new DiffPiece(DiffKind.Removed, p.Text));
                    spread.Add(new DiffPiece(DiffKind.Added, p.Text));
                }
                else
                {
                    spread.Add(p);
                }
            }
            // Within each changed stretch: everything removed, then everything added.
            var result = new List<DiffPiece>();
            var removed = new StringBuilder();
            var added = new StringBuilder();
            foreach (DiffPiece p in spread)
            {
                if (p.Kind == DiffKind.Same)
                {
                    FlushChange(result, removed, added);
                    result.Add(p);
                }
                else if (p.Kind == DiffKind.Removed)
                {
                    removed.Append(p.Text);
                }
                else
                {
                    added.Append(p.Text);
                }
            }
            FlushChange(result, removed, added);
            return Merge(result);
        }

        private static bool IsFiller(string text)
        {
            return text.Trim().Length == 0 || (text.Length <= 2 && !char.IsLetterOrDigit(text[0]) && text[0] != '\\');
        }

        // Adds one changed stretch. Spaces the cut and the addition both start
        // or end with are shown as unchanged.
        private static void FlushChange(List<DiffPiece> into, StringBuilder removed, StringBuilder added)
        {
            string r = removed.ToString(), a = added.ToString();
            removed.Clear();
            added.Clear();
            int pre = 0;
            while (pre < r.Length && pre < a.Length && r[pre] == a[pre] && char.IsWhiteSpace(r[pre])) pre++;
            int suf = 0;
            while (suf < r.Length - pre && suf < a.Length - pre &&
                   r[r.Length - 1 - suf] == a[a.Length - 1 - suf] && char.IsWhiteSpace(r[r.Length - 1 - suf])) suf++;
            if (pre > 0) into.Add(new DiffPiece(DiffKind.Same, r.Substring(0, pre)));
            if (r.Length - pre - suf > 0) into.Add(new DiffPiece(DiffKind.Removed, r.Substring(pre, r.Length - pre - suf)));
            if (a.Length - pre - suf > 0) into.Add(new DiffPiece(DiffKind.Added, a.Substring(pre, a.Length - pre - suf)));
            if (suf > 0) into.Add(new DiffPiece(DiffKind.Same, r.Substring(r.Length - suf)));
        }

        private static List<DiffPiece> Merge(List<DiffPiece> pieces)
        {
            var result = new List<DiffPiece>();
            foreach (DiffPiece p in pieces)
            {
                if (p.Text.Length == 0) continue;
                if (result.Count > 0 && result[result.Count - 1].Kind == p.Kind)
                {
                    result[result.Count - 1] = new DiffPiece(p.Kind, result[result.Count - 1].Text + p.Text);
                }
                else
                {
                    result.Add(p);
                }
            }
            return result;
        }
    }

    // -----------------------------------------------------------------------
    // Questions where you can tick several options. They're sent as one
    // instruction: a line saying so, then each option on a line of its own.
    // There's no blank line in it, as in the log that ends what you sent.
    // -----------------------------------------------------------------------
    internal static class Picks
    {
        public const string LogHeading = "Options (pick any):";
        private const string Intro = "Do these:";
        private const string Mark = "\n- ";

        public static bool IsMany(string select)
        {
            switch ((select ?? "").Trim().ToLowerInvariant())
            {
                case "many":
                case "multiple":
                case "multi":
                case "any": return true;
                default: return false;
            }
        }

        // The instruction that sends these options. One on its own is sent as
        // it is, like an option you click.
        public static string Join(List<string> options)
        {
            if (options.Count == 1) return options[0];
            return Intro + Mark + string.Join(Mark, options.ToArray());
        }

        // The options an instruction sent: several if Join made it, otherwise
        // just the instruction.
        public static List<string> Split(string instruction)
        {
            var list = new List<string>();
            string text = (instruction ?? "").Replace("\r\n", "\n").Trim();
            if (!text.StartsWith(Intro + Mark, StringComparison.Ordinal))
            {
                list.Add(text);
                return list;
            }
            foreach (string part in text.Substring(Intro.Length + Mark.Length).Split(new[] { Mark }, StringSplitOptions.None))
            {
                list.Add(part.Trim());
            }
            return list;
        }

        // The options ticked and not sent yet, in the order Claude gave them.
        public static List<string> Ready(Reply reply)
        {
            var list = new List<string>();
            foreach (string option in reply.Options)
            {
                DateTime when;
                if (reply.Picked.Contains(option) && !list.Contains(option) &&
                    !History.WasSent(reply, option, out when)) list.Add(option);
            }
            return list;
        }
    }

    // -----------------------------------------------------------------------
    // A reply as plain text, for the log and the Copy button
    // -----------------------------------------------------------------------
    internal static class ReplyText
    {
        public static string Render(Reply r)
        {
            var sb = new StringBuilder();
            sb.AppendLine(r.Headline);
            sb.AppendLine("(" + FormatName(r.Format) + ", " + StatusName(r.Status) +
                          (r.Structured ? "" : "; Claude didn't choose a format") + ")");
            if (r.Details.Length > 0 && r.Details != r.Text)
            {
                sb.AppendLine();
                sb.AppendLine(r.Details);
            }
            foreach (ChangeGroup g in r.Changelog)
            {
                sb.AppendLine();
                sb.AppendLine(g.Name);
                foreach (string item in g.Items) sb.AppendLine("  - " + item);
            }
            if (r.Findings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Findings:");
                foreach (Finding f in r.Findings)
                {
                    sb.AppendLine("  [" + f.Level + "] " + (f.Where.Length > 0 ? f.Where + ": " : "") + f.Text);
                }
            }
            if (r.Options.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(r.PickMany ? Picks.LogHeading : "Options:");
                for (int i = 0; i < r.Options.Count; i++) sb.AppendLine("  " + (i + 1) + ". " + r.Options[i]);
            }
            if (r.Suggestions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Suggested next:");
                foreach (string s in r.Suggestions) sb.AppendLine("  - " + s);
            }
            if (r.Denied.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Claude wasn't allowed to:");
                foreach (Denial d in r.Denied)
                {
                    sb.AppendLine("  - " + d.Text + (d.Rules.Count > 0 ? "  (would need " + string.Join(", ", d.Rules.ToArray()) + ")" : ""));
                }
            }
            if (r.Edits.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Edits (" + r.EditSummary() + "):");
                foreach (FileEdit e in r.Edits)
                {
                    sb.AppendLine();
                    string where = e.Location;
                    sb.AppendLine("  " + e.ShortPath + (where.Length > 0 ? " (" + where + ")" : ""));
                    if (e.Kind == EditKind.NewFile)
                    {
                        sb.AppendLine("    New file:");
                        AppendIndented(sb, e.After, "      ");
                    }
                    else if (e.Kind == EditKind.WholeFile)
                    {
                        sb.AppendLine("    Wrote the whole file:");
                        AppendIndented(sb, e.After, "      ");
                    }
                    else
                    {
                        sb.AppendLine("    Before:");
                        AppendIndented(sb, e.Before.Length > 0 ? e.Before : "(nothing)", "      ");
                        sb.AppendLine("    After:");
                        AppendIndented(sb, e.After.Length > 0 ? e.After : "(removed)", "      ");
                    }
                }
            }
            return sb.ToString().TrimEnd();
        }

        public static string FormatName(ReplyFormat format)
        {
            switch (format)
            {
                case ReplyFormat.Changes: return "before and after";
                case ReplyFormat.Changelog: return "changelog";
                case ReplyFormat.Answer: return "answer";
                case ReplyFormat.Findings: return "findings";
                case ReplyFormat.Question: return "question";
                default: return "brief";
            }
        }

        public static string StatusName(ReplyStatus status)
        {
            switch (status)
            {
                case ReplyStatus.Partial: return "partly done";
                case ReplyStatus.Blocked: return "blocked";
                case ReplyStatus.Failed: return "failed";
                default: return "done";
            }
        }

        private static void AppendIndented(StringBuilder sb, string text, string indent)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            int shown = 0;
            foreach (string line in lines)
            {
                if (++shown > 60)
                {
                    sb.AppendLine(indent + "... (" + (lines.Length - 60) + " more lines)");
                    break;
                }
                sb.AppendLine(indent + line);
            }
        }
    }

    // -----------------------------------------------------------------------
    // A small JSON reader: objects become Dictionary<string, object>, arrays
    // List<object>, numbers double. Enough for Claude Code's output.
    // -----------------------------------------------------------------------
    internal static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            return ReadValue(text, ref i);
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as string;
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as Dictionary<string, object>;
        }

        public static List<object> List(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as List<object>;
        }

        public static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            object v = Get(d, key);
            return v is double ? (double)v : fallback;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object v = Get(d, key);
            return v is bool ? (bool)v : fallback;
        }

        private static void SkipSpace(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        private static object ReadValue(string s, ref int i)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
            switch (s[i])
            {
                case '{': return ReadObject(s, ref i);
                case '[': return ReadArray(s, ref i);
                case '"': return ReadString(s, ref i);
                case 't': Expect(s, ref i, "true"); return true;
                case 'f': Expect(s, ref i, "false"); return false;
                case 'n': Expect(s, ref i, "null"); return null;
                default: return ReadNumber(s, ref i);
            }
        }

        private static Dictionary<string, object> ReadObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++;
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == '}')
            {
                i++;
                return d;
            }
            while (true)
            {
                SkipSpace(s, ref i);
                string key = ReadString(s, ref i);
                SkipSpace(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':'");
                i++;
                d[key] = ReadValue(s, ref i);
                SkipSpace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (s[i] == '}')
                {
                    i++;
                    return d;
                }
                throw new FormatException("Expected ',' or '}'");
            }
        }

        private static List<object> ReadArray(string s, ref int i)
        {
            var list = new List<object>();
            i++;
            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ']')
            {
                i++;
                return list;
            }
            while (true)
            {
                list.Add(ReadValue(s, ref i));
                SkipSpace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (s[i] == ']')
                {
                    i++;
                    return list;
                }
                throw new FormatException("Expected ',' or ']'");
            }
        }

        private static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new FormatException("Expected a string");
            i++;
            var sb = new StringBuilder();
            int run = i;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '"')
                {
                    sb.Append(s, run, i - run);
                    i++;
                    return sb.ToString();
                }
                if (c != '\\')
                {
                    i++;
                    continue;
                }
                sb.Append(s, run, i - run);
                i++;
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("Bad \\u escape");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
                run = i;
            }
            throw new FormatException("Unterminated string");
        }

        private static object ReadNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == start) throw new FormatException("Unexpected character '" + s[i] + "'");
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void Expect(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException("Expected " + word);
            i += word.Length;
        }
    }
}
