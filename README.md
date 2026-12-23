# Quick Send for Claude

A small floating box for sending instructions to Claude Code while you read. Press **Ctrl+Alt+Q**, type something like "tighten the second paragraph of the introduction", and press **Enter**. The box hides and you're back in your PDF. Claude Code then works in the background in the folder you picked, continuing that folder's most recent session (`claude -p --continue`).

![The Quick Send box over a thesis chapter in a PDF viewer, with an instruction typed](docs/screenshots/box.png)

When Claude finishes, a bubble gives the result in one line, and the panel behind it shows exactly what changed:

![The bubble after Claude has finished, over the updated page](docs/screenshots/bubble.png)

It was made for writing LaTeX documents: replies show exactly what changed, with the maths typeset, and Claude can run the LaTeX tools without asking. It works in any folder, though.

It runs on Windows and Linux. The [Linux section](#linux) covers what's different there.

This is an independent project. It isn't made by or affiliated with Anthropic; it runs your own copy of Claude Code.

## What you need

These are for Windows; for Linux, see [Linux](#linux).

- Windows 10 or 11. The .NET Framework 4.8 it uses is part of Windows.
- Claude Code, signed in to your Claude account. Either install it on its own, or use the copy that comes with the Claude desktop app. Runs count toward your normal plan usage.

## Install on Windows

Download `ClaudeQuickSend.exe` from the [latest release](https://github.com/Oliver-Johnson/quick-send-for-claude/releases/latest) and put it in a folder where it can stay, such as `C:\Tools\QuickSend`. Double-click it, and an orange icon appears in the system tray (it may be under the ^ arrow).

The exe isn't code-signed, so the first time you run it Windows may say "Windows protected your PC". Choose **More info**, then **Run anyway**.

To build it yourself instead:

1. Download this repository: **Code → Download ZIP** on GitHub, then extract it to a folder such as `C:\Tools\QuickSend`. Or clone it with git.
2. Double-click `build.bat`. It uses the C# compiler built into Windows, so there's nothing to install. If Windows warns that the file came from the internet, choose **Run** (or, before extracting, right-click the ZIP, choose **Properties** and tick **Unblock**).
3. Double-click the `ClaudeQuickSend.exe` it makes. An orange icon appears in the system tray (it may be under the ^ arrow).

**Before the first use**, Claude Code needs to be signed in for use outside the desktop app.

The app finds Claude Code by itself. It looks on PATH first, then in the usual install folders, then uses the copy that comes with the Claude desktop app. If the first run says Claude Code needs signing in, the log shows the exact command. For the desktop app's copy it looks like this, run in PowerShell:

```powershell
& "C:\Users\<you>\AppData\Local\Claude-Data\<app id>\claude-code\<version>\<build>\claude.exe" auth login
```

If you install Claude Code separately, `claude auth login` does the same job, and the app will use that install instead.

## Using it

| | |
|---|---|
| **Ctrl+Alt+Q** | Show or hide the box (or left-click the tray icon) |
| **Folder chip** (top) | Pick the folder Claude works in. Recent folders are listed, plus "Choose another folder…" |
| **Enter** | Send |
| **Shift+Enter** | New line |
| **Esc** | Hide |
| **New session** | Switch on to send this one without `--continue`, so Claude starts fresh. Switches itself off after sending |
| **Reply** | Show Claude's last reply in full (also **Show last reply** in the tray menu) |
| **History** (clock, top) | List what you've sent from this folder, with Claude's replies (also **Ctrl+H**, or **History…** in the tray menu). See [History](#history) |

- The box opens on the display you're working on: the one with the window you were in, or the one with the mouse if you were on the desktop or taskbar.
- To move the box, drag it by any empty area. It remembers the spot (say, bottom-right) and uses the same spot on whichever display it opens on.
- While Claude works, the status line says what it's doing ("Thesis: editing intro.tex…").
- Instructions sent while one is still running wait in a queue and run in order.
- If a folder has no Claude Code session yet, the first instruction starts one automatically.
- `--continue` picks up the most recent session in that folder, including one you started yourself in a terminal there. Don't send from the box while you're also chatting to that same session in a terminal.

To start the app automatically, right-click the tray icon and tick **Start with Windows** (**Start at login** on Linux).

## Working in two folders at once

On Windows you can have several boxes (up to six), each with its own folder, queue, status line and replies. Claude works in their folders at the same time.

- To open another, click the folder chip and choose **Open another box** (it's in the tray menu too). It appears next to the first, in your most recent folder that no other box is using. Change its folder with the chip as usual.
- **Ctrl+Alt+Q** shows all the boxes, or hides them all if you're in one. **Ctrl+Tab** moves from one box to the next. **Esc** and sending hide only the box you're in.
- Each box's bubble and panel open at that box's spot.
- The boxes, with their folders and places, are still there after a restart. To remove one, choose **Close this box** in its folder menu. Its messages stay in [History](#history).
- Two boxes in the same folder share its session, so their instructions run one at a time.

## Claude's replies

When Claude finishes, a bubble appears at the box's spot (next to the box if it's open). It shows a one-line headline and doesn't take the keyboard from what you're reading. It fades after about 14 seconds, or stays while the mouse is over it.

Claude picks the format that suits each reply, and the bubble's buttons follow from it:

| Format | When Claude uses it | In the bubble |
|---|---|---|
| **Brief** | A small change or a quick confirmation | The headline, and **Read more**, which opens the log |
| **Before / after** | It reworded a few passages | **Before / after** opens the panel at the edits |
| **Changelog** | Many edits, or edits across sections or files | **Changelog**: changes grouped under Added, Changed, Fixed and Removed, with each file's words added and cut |
| **Answer** | You asked a question and nothing needed changing | **Read answer** |
| **Findings** | It checked something (proofreading, a failed compile) and has a list of points | **3 findings**: each with a place and a level (error, warning, note) |
| **Question** | Your instruction was ambiguous, so it asks before editing | Its options as buttons: click one to send it. **Reply…** opens the box to answer in your own words. If the question is too long for the bubble, **Read more** opens the panel with all of it. When several options could apply, each has a tick box: tick the ones you want and click **Send** to send them together |

Claude can also add one or two suggested next steps ("Do the same for the conclusion"); click one to send it.

<p align="center"><img src="docs/screenshots/bubbles.png" width="460" alt="Three bubbles: a brief reply with Read more, a question with two options to click, and findings with a 3 findings button"></p>

The panel (from the bubble, or **Reply** in the box) has the whole reply. Its **Before / after** tab shows every edit Claude made, file by file in reading order, with the section and line it's in now. Cut words are red and added words green. **Stacked** puts the old text above the new; **Track changes** shows one text with the cuts struck through. The panel remembers which you prefer. These edits are read from what Claude Code actually did, not from Claude's description, so they're exact even when Claude's summary is loose. If Claude edits the same passage twice, you see it once, from first version to last. In `.tex`, `.md` and `.txt` files the text is shown as paragraphs rather than as the source's wrapped lines, so a change to where a line breaks doesn't show up as an edit. Line breaks that matter stay, such as `\\`, `\item`, comments, tables and code. Maths in these files is typeset as well, and a changed formula is shown whole, old above new.

<p align="center">
<img src="docs/screenshots/before-after.png" width="49%" alt="The Before / after tab in Stacked view: the old paragraph above the new one, with cut words in red, added words in green, and the old and new equations typeset">
<img src="docs/screenshots/track-changes.png" width="49%" alt="The same edits in Track changes view: one text with cuts struck through and additions highlighted">
</p>

Replies can use Markdown: headings, lists, quotes, tables, code blocks, bold, italic and links. In a table, long columns wrap to fit the panel.

Maths in a reply is typeset: `$...$` and `\(...\)` in the line of text, `$$...$$`, `\[...\]` and `equation` or `align` environments on lines of their own. Fractions, roots, sums and integrals with limits, matrices, cases and aligned equations all work, as do `\ce{...}` for chemistry (`\ce{2H2 + O2 -> 2H2O}`, `\ce{SO4^2-}`) and `\SI{1.13}{\angstrom}`-style units. LaTeX inside a code block is left as written, which is how Claude is asked to give you text to paste into your document. A command the app doesn't know is shown faintly as written, and **Copy** always gives the source.

<p align="center">
<img src="docs/screenshots/answer.png" width="49%" alt="An answer about an Arrhenius plot, with inline and display equations, chemistry and units typeset">
<img src="docs/screenshots/findings.png" width="49%" alt="Proofreading findings, each with a level (error, warning or note) and a file and line">
</p>

If Claude tried something it isn't allowed to (say, running `python`), the panel says so and offers **Allow python**. That adds a rule such as `Bash(python:*)` to the allow-list (see below), and then offers to send "try again".

<p align="center"><img src="docs/screenshots/allow.png" width="70%" alt="A reply saying Python isn't allowed yet, with an Allow python button"></p>

The panel's buttons are **Copy** (the reply as text, Ctrl+C), **Open log**, **Send again…**, which puts your instruction back in the box to change and send, and **New message** (Ctrl+N), which closes the panel and opens the box in the same folder. Esc closes the panel and puts you back where you were.

To keep a reply open while you carry on, click the pin at the top of its panel (or press **Ctrl+P**). A pinned panel stays when you open another reply, send something or press Esc, and you can pin several. The box, the bubble and other replies open beside pinned panels rather than over them, if there's room. Click the pin again to unpin it, or **×** to close it. Pinned panels don't come back after a restart.

How Claude is told about the formats: the app adds instructions to Claude Code's system prompt (`--append-system-prompt-file`). They're in `ReplyFormats.Prompt` in `Replies.cs`, and each run writes them to `reply-formats.md` in the app's folder (`%APPDATA%\ClaudeQuickSend` on Windows, `~/.config/ClaudeQuickSend` on Linux). If an older Claude Code doesn't support this, the app drops back to the plain reply.

## History

The clock next to the folder chip (or **Ctrl+H**) lists what you've sent from the box's folder, newest first: what you asked, the first line of Claude's reply, and when. A question says whether you've answered it, and anything still running or queued is at the top. Click a message, or choose it with the arrow keys and press **Enter**, to open it in the panel.

In the panel, the line under the headline is what you sent; click it to see all of it if it's long. **‹** and **›** at the top (or the **←** and **→** keys) step to the next older or newer message from the same folder.

An option or next step you've already sent is greyed out, with when you sent it. The others still work. Sent from a reply that isn't the latest one, an option goes with a note saying which reply and question it answers, as the conversation has moved on.

History is read from the logs, so there's nothing else to keep or clear: each log ends with the reply's data, and deleting a log takes that message out of the list. Logs from before History was added show too, read back from their text, though an edit of more than 60 lines shows only its first 60.

## What Claude is allowed to do

File edits are accepted without asking (`--permission-mode acceptEdits`). On top of that, Claude can read and search files and run the LaTeX tools: latexmk, pdflatex, xelatex, lualatex, bibtex and biber. Anything else is refused. The reply panel then has an **Allow** button, which adds a rule to `allowed-tools.txt` in the app's folder; the app reads it on every run, so there's nothing to rebuild. **Allowed tools…** in the tray menu opens that file, and deleting a line takes a rule back. `Bash(python:*)` lets Claude run any command starting with `python`, so allow only what you're happy for it to run without asking. Since nothing asks before editing, it's worth keeping each document folder in git so you can undo a change you don't like.

## Live PDF preview

In the document folder, run:

```
latexmk -pvc -pdf main.tex
```

Open the PDF in a viewer that reloads the file when it changes: SumatraPDF on Windows, or Evince, Okular or Zathura on Linux. Each edit then appears in the document you're reading.

## Tweaks

The `Settings` section at the top of `ClaudeQuickSend.cs` (`linux/Program.cs` on Linux) controls:
- the shortcut
- where Claude Code is (`ClaudePath`, empty means find it automatically)
- the allowed tools (rules added with the Allow button go in `allowed-tools.txt` instead)
- extra arguments (for example `--model sonnet`)
- whether the box hides after sending
- whether the bubble appears on success (`NotifyWhenDone`), and how long it stays (`BubbleSeconds`)
- whether Claude is asked to choose a reply format (`AskForReplyFormat`). With it off, the bubble shows the first sentence of Claude's reply, and the before/after still works

To change how Claude is told to reply, edit `ReplyFormats.Prompt` in `Replies.cs`. Rebuild after changing anything.

Logs and remembered folders are kept in `%APPDATA%\ClaudeQuickSend` (`~/.config/ClaudeQuickSend` on Linux). Each log gives what that request cost and what its session has cost so far, both estimated at API prices; `session-costs.txt` keeps the running totals this needs. If the box itself ever misbehaves, `errors.log` in the same folder records what went wrong.

The box is drawn with WPF as smoked glass with a bright rim and springy buttons. It's all built in code (no XAML), so `build.bat` still needs nothing installed.

## If something goes wrong

- **"Claude Code not found":** there's no Claude Code on PATH, in the usual install folders or in the desktop app. Set `ClaudePath` to the full path of `claude.exe` and rebuild. (On Linux, set `QUICK_SEND_CLAUDE` instead: see [Linux](#linux).) The log's `Claude:` line shows which copy each run used.
- **"Sign in to Claude Code":** run the `auth login` command shown in the log, then send again.
- **"Shortcut unavailable":** another app already uses Ctrl+Alt+Q. On Linux, see [The shortcut](#the-shortcut). (Ctrl+Alt+Space is taken by the Claude desktop app.) Change `HotkeyKey`/`HotkeyModifiers` and `HotkeyLabel` in Settings, then rebuild.
- **Anything else:** open the log. The "Errors" section usually says what happened.

The bubble also appears when a run fails, with **Read more** opening the log.

## Linux

The Linux version is the same app: the same box, bubble and panel, the same reply formats, and the same allow-list. It runs on 64-bit computers (x64 and arm64), on X11 and Wayland desktops such as GNOME, KDE Plasma, Cinnamon and XFCE.

### What you need

- Claude Code, installed and signed in (`claude auth login` in a terminal). Runs count toward your normal plan usage.
- For typeset maths, an OpenType maths font. If you have TeX Live, there's nothing to do: the app uses its Latin Modern Math. Otherwise install one from your distribution, for example `fonts-lmodern` (Debian, Ubuntu), `texlive-lm-math` (Fedora) or `otf-latinmodern-math` (Arch). STIX Two Math is used first if it's installed.

### Install

Download `claude-quick-send-linux-x64.tar.gz` from the [latest release](https://github.com/Oliver-Johnson/quick-send-for-claude/releases/latest) (`linux-arm64` for ARM computers), then:

```sh
tar -xzf claude-quick-send-linux-x64.tar.gz
cd claude-quick-send-linux-x64
./install.sh
```

The download includes everything it needs, .NET too. `install.sh` installs it for you alone, without `sudo`: the program goes in `~/.local/share/claude-quick-send`, with the command `claude-quick-send`, a launcher in your applications menu and its icon. To remove it all again, run `~/.local/share/claude-quick-send/install.sh --uninstall`. Your settings and logs stay in `~/.config/ClaudeQuickSend`.

To build it yourself instead, install the .NET 10 SDK (`sudo apt install dotnet-sdk-10.0`, or see [dot.net](https://dotnet.microsoft.com/download)), then:

```sh
cd linux
./build.sh
dist/linux-x64/install.sh
```

Start it from your applications menu (**Quick Send for Claude**) or by running `claude-quick-send`. The box opens straight away.

### The shortcut

How **Ctrl+Alt+Q** works depends on the desktop:

- **X11 desktops:** the app listens for it itself, as on Windows.
- **GNOME on Wayland** (and Ubuntu's desktop): Wayland doesn't let apps listen for keys, so `install.sh` adds **Ctrl+Alt+Q** to GNOME's custom keyboard shortcuts. It runs `claude-quick-send --toggle`, which opens or hides the box. `claude-quick-send --setup-shortcut`, or **Keyboard shortcut…** in the tray menu, adds it later. To leave it out, install with `./install.sh --no-shortcut`.
- **KDE Plasma and other Wayland desktops:** add the shortcut yourself. In KDE, open System Settings > Keyboard > Shortcuts, choose **Add New > Command or Script**, enter `claude-quick-send --toggle` and give it **Ctrl+Alt+Q**.

Running `claude-quick-send` while it's already running opens the box, so the launcher in your applications menu works too.

### The tray icon

The tray icon uses the StatusNotifierItem standard, which KDE, Cinnamon, XFCE, Budgie and Ubuntu's GNOME show. Plain GNOME (Fedora's, for example) needs the [AppIndicator extension](https://extensions.gnome.org/extension/615/appindicator-support/) to show it. Without a tray icon, everything in its menu is also a command, and an action when you right-click the launcher:

| | |
|---|---|
| `claude-quick-send --reply` | Show Claude's last reply |
| `claude-quick-send --history` | Open the box with its History list |
| `claude-quick-send --logs` | Open the logs folder |
| `claude-quick-send --allowed-tools` | Open the list of extra allowed tools |
| `claude-quick-send --quit` | Exit |

### What's different from Windows

- There's one box, so instructions run one at a time whichever folder they're for.
- On Wayland, the box opens on the display it was last used on, because Wayland doesn't tell apps which window you're in or where the mouse is. On X11 it follows you, as on Windows.
- Logs and `allowed-tools.txt` open in your default text editor.
- To make the box, bubble and panel bigger, choose **Size** in the tray menu (100%, 115%, 130% or 150%), or run `claude-quick-send --size 130`. The app restarts at the new size. It goes on top of your display's own scale.
- On Hyprland, the app reads each display's scale from Hyprland itself, so it's sharp on scaled displays, and hiding the box gives the keyboard back to the window you were in, even a fullscreen one. To show the box over fullscreen windows, add a window rule that pins it (`pin = true` for the class `claude-quick-send`), and bind a key to `claude-quick-send --toggle`.
- Three environment variables change things without rebuilding: `QUICK_SEND_CLAUDE` (the full path to `claude`, if the app doesn't find it), `QUICK_SEND_MATH_FONT` (the path to a maths font file to use) and `QUICK_SEND_DATA_DIR` (where settings and logs go). To set one for the launcher, add it to `~/.config/environment.d/quick-send.conf` as `NAME=value` and log in again.
- "Claude Code not found" on Linux usually means it's installed somewhere the desktop doesn't look, such as through nvm. The app checks `~/.local/bin`, npm, bun, volta, nvm and fnm; if yours is elsewhere, set `QUICK_SEND_CLAUDE`.

## Feedback and contributing

Found a bug, or have an idea? [Open an issue](https://github.com/Oliver-Johnson/quick-send-for-claude/issues/new/choose) and pick **Bug report**, **Feature request** or **Question**. To change the code yourself, [CONTRIBUTING.md](CONTRIBUTING.md) covers building, where things are and the conventions.

## Licence

MIT: see [LICENSE](LICENSE). You're free to use, change and share it.
