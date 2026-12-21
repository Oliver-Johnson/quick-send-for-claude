# Contributing

Bug reports, ideas and pull requests are all welcome.

## Reporting a bug or suggesting a feature

Open an issue and pick a template: [new issue](https://github.com/Oliver-Johnson/quick-send-for-claude/issues/new/choose). The forms ask for what's needed to reproduce a problem, such as your Windows version and the log. Logs can contain your instructions and parts of your documents, so remove anything private before pasting one.

For a security problem, don't open an issue: report it privately as described in [SECURITY.md](SECURITY.md).

If the problem also happens when you run `claude` in a terminal, it's a Claude Code problem rather than a Quick Send one: report it at [anthropics/claude-code](https://github.com/anthropics/claude-code/issues).

## Building and trying a change

On Windows:

1. Exit the running app (tray icon > **Exit**). Windows locks the `.exe` while it runs, so the build can't replace it.
2. Run `build.bat`. It uses the C# compiler built into Windows; there's no IDE or SDK to install.
3. Start `ClaudeQuickSend.exe` and try your change. Settings, logs and allowed tools live in `%APPDATA%\ClaudeQuickSend`.

On Linux:

1. Install the .NET 10 SDK (`sudo apt install dotnet-sdk-10.0`, or see [dot.net](https://dotnet.microsoft.com/download)).
2. In `linux`, run `dotnet run -- --toggle` to try a change, or `./build.sh` and `dist/linux-x64/install.sh` to install it. Settings, logs and allowed tools live in `~/.config/ClaudeQuickSend`.

The Linux project also builds and runs on Windows (`dotnet run` in `linux`), which is handy for working on the windows themselves; the shortcut, tray menu details and desktop files only work on Linux. To keep a test copy away from your own settings and logs, set `QUICK_SEND_DATA_DIR` to another folder first. To try a run without Claude Code, point `QUICK_SEND_CLAUDE` at a stand-in program that prints Claude Code's `stream-json` output.

## Where things are

Shared by both versions:

| File | What's in it |
|---|---|
| `Core.cs` | Paths, the allow-list, remembered folders, where boxes go, running Claude Code for each instruction and writing its log |
| `Replies.cs` | The reply-format instructions given to Claude, reading Claude Code's stream-json output, the edits and their word-level diffs |
| `History.cs` | The History list: reading replies back from the logs, which options have been sent, and the note an option from an older reply goes with |
| `Maths.cs` | Reading LaTeX maths and laying it out, including `\ce{...}` and `\SI{...}{...}` |

Windows (WPF, built by `build.bat`):

| File | What's in it |
|---|---|
| `ClaudeQuickSend.cs` | Settings, finding Claude Code, the tray icon and shortcut (`TrayApp`), each box's queue and replies (`SendBox`), the box's window, the folder picker |
| `ReplyViews.cs` | The bubble and the panel, and the Markdown they show |
| `MathsWpf.cs` | Drawing the maths, with Cambria Math |

Linux (Avalonia, in `linux`):

| File | What's in it |
|---|---|
| `Program.cs` | Settings, starting up, commands passed to the running copy, finding Claude Code |
| `Desktop.cs` | X11 (the shortcut, which window you're in), opening files, start at login, the GNOME shortcut |
| `TrayApp.cs` | The tray icon, the shortcut and the list of boxes |
| `SendBox.cs` | One box's queue of instructions, and what happens when one finishes |
| `Theme.cs` | Colours, icons, animations, the glass and its buttons |
| `QuickSendWindow.cs` | The box |
| `ReplyViews.cs` | The bubble, the panel and the Markdown they show |
| `MathsView.cs` | Choosing a maths font and drawing the maths |
| `build.sh`, `install.sh` | Building, and installing for one user |
| `smoke-test.sh` | Starting a build on a virtual X11 display and checking the shortcut, the box, a run and exiting |

The Linux files follow the Windows ones closely, so a change to how something looks or behaves usually needs making in both. A change to the shared files reaches both at once. GitHub builds both versions for every pull request, and runs `smoke-test.sh` on the Linux builds.

## Code conventions

- **C# 5 and .NET Framework 4.8** for the Windows files and the shared ones. That's what the compiler built into Windows supports, and it's why nothing needs installing. Newer syntax won't build: no `$"..."` strings, `?.`, `=>` members, `out var`, tuples or `when` clauses. The files in `linux` are built with .NET 10 and may use newer C#, but keep to the same plain style.
- **Nothing platform-specific in the shared files.** Anything that differs (how to start Claude Code, what the log says when it's missing) goes in each version's `Platform` class.
- **WPF and Avalonia in code, no XAML.**
- **ASCII-only source files.** Write other characters as escapes, for example `"\u2026"` for an ellipsis, so the files survive any editor and encoding.
- Comments say why, in plain words.

## Pull requests

- Keep each one to a single change, and say what it changes and why.
- Say how you checked it. For anything visible, a before and after screenshot helps a lot.
- `build.bat` must still build with no errors, and so must `linux/build.sh` if you changed the Linux or shared files.

By contributing, you agree that your contribution is released under the [MIT licence](LICENSE).
