// ---------------------------------------------------------------------------
// One box: its window, its queue of instructions and the worker that runs
// them, and its bubble and panel. There can be several, each with its own
// folder, so Claude can work in more than one at once; TrayApp looks after
// them. A port of the Windows SendBox.
// ---------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Threading;

namespace ClaudeQuickSend
{
    internal sealed class SendBox : IReplyHost
    {
        public readonly int Slot;          // which state file it has

        private readonly TrayApp app;
        private readonly AppState state;
        private readonly QuickSendWindow box;
        private readonly BlockingCollection<Job> queue = new BlockingCollection<Job>();

        private int pending;               // queued + running
        private volatile Job current;      // the one running now
        private string lastResult;
        private bool lastResultIsError;
        private string lastLog;
        private Reply lastReply;
        private ReplyBubble bubble;
        private ReplyPanel panel;
        private bool closed;

        public SendBox(TrayApp app, AppState state, int slot)
        {
            this.app = app;
            this.state = state;
            Slot = slot;
            StatusText = "Ready";
            box = new QuickSendWindow(state);
            box.SendRequested += OnSendRequested;
            box.OpenReplyRequested += ShowLastReply;
            box.OpenHistoryRequested += delegate(Reply reply) { ShowPanel(reply); };
            box.Pending = app.PendingJobs;
            box.Shown += delegate
            {
                if (bubble != null) bubble.Reposition(); // out of the box's way
            };
            box.FolderUsed += delegate(string folder) { app.FolderUsed(this, folder); };
            box.NextBoxRequested += delegate { app.Next(this); };
            box.AnotherBoxRequested += delegate { app.OpenAnother(this); };
            box.CloseBoxRequested += delegate { app.CloseBox(this); };
            box.CanOpenAnother = delegate { return app.CanOpenAnother; };
            box.CanCloseBox = delegate { return app.Boxes.Count > 1; };

            var worker = new Thread(WorkerLoop);
            worker.IsBackground = true;
            worker.Name = "ClaudeRunner" + slot;
            worker.Start();

            UpdateStatus();
        }

        public int PendingCount
        {
            get { return pending; }
        }

        public string StatusText { get; private set; }

        public void Close()
        {
            closed = true;
            queue.CompleteAdding();
            if (bubble != null) bubble.Close();
            if (panel != null) panel.Close();
            box.Shutdown();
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

        // Adds what's running now, then what's queued, in order.
        public void AddPending(List<Job> list)
        {
            Job running = current;
            if (running != null) list.Add(running);
            foreach (Job job in queue.ToArray())
            {
                if (job != running) list.Add(job);
            }
        }

        private void WorkerLoop()
        {
            foreach (Job job in queue.GetConsumingEnumerable())
            {
                current = job;
                object folder = ClaudeRunner.FolderLock(job.Folder);
                bool entered = false;
                try
                {
                    Monitor.TryEnter(folder, ref entered);
                    if (!entered)
                    {
                        job.Activity = "Waiting for another box";
                        Post(UpdateStatus);
                        Monitor.Enter(folder, ref entered);
                        job.Activity = null;
                    }
                    job.Running = true;
                    Post(UpdateStatus);
                    ClaudeRunner.Run(job);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                    job.ExitCode = -1;
                }
                finally
                {
                    if (entered) Monitor.Exit(folder);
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
            if (job.LogPath != null)
            {
                lastLog = job.LogPath;
                app.LatestLog = job.LogPath;
            }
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
            if (job.ExitCode != 0 || Settings.NotifyWhenDone) ShowBubble(reply);
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            if (closed) return;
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
            StatusText = text;
            app.UpdateTip();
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

        public void ShowLastReply()
        {
            Reply reply = lastReply;
            if (reply == null)
            {
                // After a restart, the newest log: with several boxes, the
                // newest from this one's folder.
                if (app.Boxes.Count == 1)
                {
                    reply = History.Newest();
                }
                else
                {
                    List<Reply> newest = History.For(state.CurrentFolder, 1);
                    if (newest.Count == 0)
                    {
                        box.SetStatus("No replies in this folder yet.", false, false);
                        box.ShowBox();
                        return;
                    }
                    reply = newest[0];
                }
            }
            if (reply != null) ShowPanel(reply);
            else TrayApp.OpenLogFile(lastLog);
        }

        public void ShowPanel(Reply reply)
        {
            ShowPanel(reply, null);
        }

        // Shows a reply in the panel. Stepping from one panel to the next
        // keeps it where you moved it.
        public void ShowPanel(Reply reply, ReplyPanel replacing)
        {
            if (bubble != null) bubble.FadeAway();
            if (panel != null && panel != replacing) panel.FadeAway();
            if (box.IsShowing) box.HideAndRestore();
            var shown = new ReplyPanel(reply, this);
            if (replacing != null) shown.TakePlaceOf(replacing);
            panel = shown;
            shown.Closed += delegate
            {
                if (panel == shown) panel = null;
            };
            shown.Open();
            // Only once the new one has the keyboard, so it doesn't go back
            // to what you were reading in between.
            if (replacing != null) replacing.Close();
        }

        public void OpenLog(Reply reply)
        {
            TrayApp.OpenLogFile(reply != null && reply.LogPath != null ? reply.LogPath : lastLog);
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
    }
}
