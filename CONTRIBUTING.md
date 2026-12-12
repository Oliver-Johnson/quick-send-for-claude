# Contributing

Bug reports, ideas and pull requests are all welcome.

## Reporting a bug or suggesting a feature

Open an issue and pick a template: [new issue](https://github.com/Oliver-Johnson/quick-send-for-claude/issues/new/choose). The forms ask for what's needed to reproduce a problem, such as your Windows version and the log. Logs can contain your instructions and parts of your documents, so remove anything private before pasting one.

For a security problem, don't open an issue: report it privately as described in [SECURITY.md](SECURITY.md).

If the problem also happens when you run `claude` in a terminal, it's a Claude Code problem rather than a Quick Send one: report it at [anthropics/claude-code](https://github.com/anthropics/claude-code/issues).

## Building and trying a change

1. Exit the running app (tray icon > **Exit**). Windows locks the `.exe` while it runs, so the build can't replace it.
2. Run `build.bat`. It uses the C# compiler built into Windows; there's no IDE or SDK to install.
3. Start `ClaudeQuickSend.exe` and try your change. Settings, logs and allowed tools live in `%APPDATA%\ClaudeQuickSend`.

## Where things are

| File | What's in it |
|---|---|
| `ClaudeQuickSend.cs` | Settings, the tray icon, the box, finding and running Claude Code, logs |
| `Replies.cs` | The reply-format instructions given to Claude, reading Claude Code's stream-json output, the edits and their word-level diffs |
| `ReplyViews.cs` | The bubble and the panel, and the Markdown they show |
| `Maths.cs` | Typesetting LaTeX maths, including `\ce{...}` and `\SI{...}{...}` |

## Code conventions

- **C# 5 and .NET Framework 4.8.** That's what the compiler built into Windows supports, and it's why nothing needs installing. Newer syntax won't build: no `$"..."` strings, `?.`, `=>` members, `out var`, tuples or `when` clauses.
- **WPF in code, no XAML.**
- **ASCII-only source files.** Write other characters as escapes, for example `"\u2026"` for an ellipsis, so the files survive any editor and encoding.
- Comments say why, in plain words.

## Pull requests

- Keep each one to a single change, and say what it changes and why.
- Say how you checked it. For anything visible, a before and after screenshot helps a lot.
- `build.bat` must still build with no errors.

By contributing, you agree that your contribution is released under the [MIT licence](LICENSE).
