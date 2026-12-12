# Security policy

Quick Send runs Claude Code on your computer and decides what it may do without asking, so security problems matter. Thanks for reporting them privately.

## Reporting a problem

**Please don't open a public issue.** Instead, use [Report a vulnerability](https://github.com/Oliver-Johnson/quick-send-for-claude/security/advisories/new) on the repository's Security tab. Only you and the maintainer can see the report.

Please include:

- what the problem is and what someone could do with it
- the steps to reproduce it, with the instruction, file or reply that triggers it
- the commit or download date of Quick Send you tried it on

This is a one-person project, so it may take a few days to reply. Once a problem is fixed, the advisory is published with credit to you, unless you'd rather not be named.

## What counts

Problems in Quick Send itself, for example:

- Claude running a command or tool that isn't on the allow-list
- **Allow** adding a broader rule than the one it shows (say, allowing every command when it showed `python`)
- text in an instruction, a folder name, a document or one of Claude's replies being run as a command, or making the app do something without a click
- logs or settings being written where other people on the computer can read them
- on Linux, another user on the computer being able to send commands to your running copy

## What doesn't

- **Problems in Claude Code itself**, which also happen when you run `claude` in a terminal. Report those to Anthropic, as described in [Claude Code's security policy](https://github.com/anthropics/claude-code/security/policy).
- **Claude editing files without asking.** That's intended: the app runs Claude Code with `--permission-mode acceptEdits`, as the README explains.
- **Commands allowed by rules you added yourself**, through **Allow** or `allowed-tools.txt`.

## Supported versions

Only the latest version on `main` is supported. Fixes aren't backported, so update to the latest version before reporting.
