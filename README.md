# backdesk: A Virtual Mouse and Keyboard for AI Agents on Windows

**backdesk is an open-source MCP server for Windows that lets AI agents such as Codex and Claude Code operate desktop apps right on your desktop with their own virtual mouse and keyboard, while you keep using yours.** Agent windows glow green and a green pointer shows where the agent clicks. Your cursor never moves and nothing is typed through your keyboard. It runs locally and sends no hardware input. Want the apps out of sight? Start the session with `"desktop": "hidden"` and they run on a separate desktop you never see.

[Documentation](https://pithpusher.github.io/backdesk/) · [Install](https://pithpusher.github.io/backdesk/install.html) · [Codex setup](docs/pages/codex-setup.md) · [Claude setup](docs/pages/claude-setup.md) · [Limitations](docs/pages/limitations.md)

![The backdesk viewer: a live frame of the hidden agent desktop with a form being filled, a "Right Now" card showing the current action, and an activity list of recent clicks and typing](docs/images/viewer.png)

*`backdesk view` shows what the agent is doing, on your desktop or its hidden one. You can pause it, take over a hidden session, or stop the session.*

**Status: version 0.4.0, a prerelease.** Everything here was tested on one Windows 11 Home machine (26H2, build 10.0.26300.9974). The MCP protocol was exercised with the official MCP C# SDK client and with Codex CLI 0.172.0. Runs from the real Claude clients are pending.

## What It Does

- Starts apps on your desktop (the default) or on a hidden Win32 desktop, and drives them with window messages and UI Automation, never your cursor or keyboard.
- Outlines every agent window with a green inner glow and shows a green agent pointer at each click. Your own windows still cover them as usual.
- Refuses input to an agent window while you are using it, so your typing and the agent's never mix. Switch away and the agent can continue.
- Gives an MCP client 30 tools: sessions, leases, app launch, window list, observe (screenshot plus UI tree), wait, click, type, keys, scroll, drag, invoke, set text and saved workflows.
- Keeps each session's recent actions in memory, so an agent can save the part that did a task as a named workflow after it worked, and replay it later with new values, without screenshots. Each step finds its window and control again, so a moved or resized window still works.
- Checks before every input that the target window is on the agent desktop, and returns a receipt of what it sent and what changed.
- Lets you watch live with `backdesk view`, and take over the agent desktop when it needs you.

## Quick Start

1. Install. Paste this into PowerShell (Windows x64, no admin rights needed):

```powershell
irm https://raw.githubusercontent.com/pithpusher/backdesk/main/scripts/install.ps1 | iex
```

It downloads the latest release, checks its SHA-256, puts `backdesk.exe` in `%LOCALAPPDATA%\Programs\backdesk`, adds that folder to your user PATH and runs `backdesk doctor`. On the test machine every doctor check passed and the report said `"supported": "verified"`. Other ways to install: [install guide](docs/pages/install.md).

2. Connect an MCP client. The server command is `backdesk mcp`. The installer prints these lines with the full path filled in.
   - Codex: `codex mcp add backdesk -- backdesk mcp`
   - Claude Code: `claude mcp add --transport stdio backdesk -- backdesk mcp`
   - Claude Desktop: add it to `claude_desktop_config.json` and restart.

   Setup details: [Codex](docs/pages/codex-setup.md), [Claude](docs/pages/claude-setup.md). The Codex setup was run with Codex CLI 0.172.0 (transcript in `bench/results/`). The Claude setups are documented but not yet run with the real clients.
3. Start a session, run a workflow, stop. The next section does this from the CLI, which is the part that was run for this README.

## Sample Workflow (Real Output)

This is the fixture form workflow through `backdesk call --hold`, one JSON line in and one out. Output is trimmed. Paths and ids are placeholders. The fixture is a small test app in this repository; it is not shipped.

```
<path-to>\backdesk.exe call --hold
```

Start a session that may launch only the fixture, take the lease, launch the app:

```
{"id":"2","op":"session_start","args":{"allowedApps":["<path-to>\\backdesk-fixture.exe"],"readableFolders":["<work>"],"writableFolders":["<work>"],"desktop":"hidden"}}
{"id":"2","ok":true,"result":{"machineId":"<machine-id>","sessionId":"<session-id>","backend":"hidden-desktop","state":"running","leaseHolder":null,"windows":0}}
{"id":"3","op":"lease_acquire","args":{"sessionId":"<session-id>","agentId":"docs-demo"}}
{"id":"3","ok":true,"result":{"leaseId":"<lease-id>","agentId":"docs-demo","sessionId":"<session-id>","expiresAt":"<time, 15 s later>"}}
{"id":"4","op":"app_launch","args":{"sessionId":"<session-id>","leaseId":"<lease-id>","path":"<path-to>\\backdesk-fixture.exe","args":["form","--state","<work>\\state.json","--out","<work>\\out.json"]}}
{"id":"4","ok":true,"result":{"pid":<pid>,"window":{"hwnd":<hwnd>,"title":"Backdesk Fixture Form","bounds":{"x":60,"y":60,"width":496,"height":339},"dpi":96,"isDialog":false}}}
```

Fill the form and press Save (name through the control, notes by click and typing, check box and Save through `invoke`):

```
{"id":"7","op":"set_text","args":{"sessionId":"<session-id>","leaseId":"<lease-id>","hwnd":<hwnd>,"nodeId":"<name-edit-node>","text":"Ada Lovelace"}}
{"id":"7","ok":true,"result":{"receipt":{"operation":"set_text","route":"win32-control","dispatched":["WM_SETTEXT (text length 12)"],"observed":{"frameChanged":true,"textDiff":"length 0 -> 12"},"durationMs":209,...},"isolation":{"ok":true,...}}}
{"id":"9","op":"type_text","args":{"sessionId":"<session-id>","leaseId":"<lease-id>","hwnd":<hwnd>,"text":"Invoice 42"}}
{"id":"9","ok":true,"result":{"receipt":{"operation":"type_text","route":"posted-message","dispatched":["WM_CHAR x10 (text length 10)"],"observed":{"frameChanged":true,"textDiff":"length 0 -> 10"},"durationMs":305,...},"isolation":{"ok":true,...}}}
{"id":"11","op":"invoke","args":{"sessionId":"<session-id>","leaseId":"<lease-id>","hwnd":<hwnd>,"nodeId":"<save-node>"}}
{"id":"11","ok":true,"result":{"receipt":{"operation":"invoke","route":"win32-control","dispatched":["BM_CLICK"],"target":{"title":"Save",...},"durationMs":201,...},"isolation":{"ok":true,...}}}
```

Check the result on disk, then stop:

```
{"id":"12","op":"wait_for","args":{"sessionId":"<session-id>","condition":{"type":"file_exists","path":"<work>\\out.json"},"timeoutMs":5000}}
{"id":"12","ok":true,"result":{"satisfied":true,"elapsedMs":0,"detail":"<work>\\out.json"}}
{"id":"14","op":"session_stop","args":{"sessionId":"<session-id>"}}
{"id":"14","ok":true,"result":{"sessionId":"<session-id>","state":"stopped"}}
```

The file the app wrote: `{"name":"Ada Lovelace","notes":"Invoice 42","agree":true,"color":"Red","city":"","via":"button","count":1}`

The receipt says what was dispatched. It also lists what backdesk did not verify, so check the outcome yourself, as the last step does. Finish with `backdesk daemon-stop`. Full walk-through with the steps left out here: [docs/pages/examples.md](docs/pages/examples.md).

## Compatibility

| Configuration | Status |
|---|---|
| Windows 11 Home 26H2 build 26300, visible desktop (default) | verified: 100 mixed operations, 0 injected keyboard or mouse events, 0 foreground changes |
| Windows 11 Home 26H2 build 26300, hidden desktop | verified |
| Windows 11 Pro, Enterprise, Education; Windows 10; Server | untested |
| ARM64 | untested |
| Mixed-DPI monitors, monitors at negative coordinates | untested |
| VM or second-machine worker | not built |
| RDP child-session backend | not built (Windows Home cannot host Remote Desktop) |
| macOS, Linux | not built; the core interfaces are OS-neutral |

Third-party apps run: 7-Zip File Manager 25.01 and LibreOffice Calc 25.8.2.2 (scripts in `examples/third-party`). Nothing else has been run.

## How Input Works

- Input is posted window messages and Win32 or UI Automation control calls to the agent's own windows. It is not hardware-level input. backdesk never calls `SendInput`, `mouse_event`, `keybd_event` or `SetCursorPos`.
- Apps that read raw input or poll physical key state (games, some Chromium, Electron and WinUI apps) may not respond. If an action cannot be delivered in the background, you get an error. It never falls back to your desktop.
- Isolation is not a security sandbox. Apps run as your Windows user with your files and network. Elevated windows cannot be driven.

## More

- Troubleshooting and error codes: [docs/pages/recovery.md](docs/pages/recovery.md)
- Limitations and untested list: [docs/pages/limitations.md](docs/pages/limitations.md)
- Permissions and privacy: [docs/pages/permissions-privacy.md](docs/pages/permissions-privacy.md)
- Benchmarks: [docs/pages/benchmarks.md](docs/pages/benchmarks.md)
- Documentation site: https://pithpusher.github.io/backdesk/ (built from `docs/pages` with `python scripts/build-docs.py`)
- Contributing: [CONTRIBUTING.md](CONTRIBUTING.md). Security: [SECURITY.md](SECURITY.md). Changes: [CHANGELOG.md](CHANGELOG.md).

## FAQ

### Can Codex or Claude Code Use Windows Desktop Apps Without Moving My Mouse?

Yes, with backdesk. The apps open on your desktop and receive posted window messages and UI Automation calls instead of mouse and keyboard input. In a measured run of 100 operations in each mode, the host saw 0 injected keyboard and 0 injected mouse events and no foreground change ([benchmarks](docs/pages/benchmarks.md)).

### What Happens If I Click an Agent Window?

You can use it. While it is your foreground window, backdesk refuses agent input to it with `isolation_check_failed` (`user_in_target_window`), and the agent retries after you switch away.

### Does backdesk Work on Windows 11 Home?

Yes. It was built and tested on Windows 11 Home. It does not need Remote Desktop hosting, Windows Sandbox or Hyper-V, which Home does not have ([Windows Home notes](docs/pages/windows-home.md)).

### Which MCP Clients Does It Support?

Any client that runs a stdio MCP server. The command is `backdesk mcp`. Codex CLI 0.172.0 was run end to end. Claude Code and Claude Desktop setups are documented but not yet run with the real clients.

### Which Apps Work?

Classic Win32 and WinForms apps work best. 7-Zip File Manager and LibreOffice Calc were run. Apps that read raw input or poll physical key state, such as games and some Chromium, Electron and WinUI apps, may not respond. See [limitations](docs/pages/limitations.md).

### Is backdesk a Security Sandbox?

No. Apps run as your Windows user with your files and network. backdesk keeps input off your desktop; it does not contain untrusted software. Use a virtual machine or a separate account for that ([permissions and privacy](docs/pages/permissions-privacy.md)).

### Can I See What the Agent Is Doing?

Yes. `backdesk view` opens a window with a live frame of the agent desktop, the current action, and recent activity. It has Pause, Take Over and Stop buttons.

### How Is It Different From Other Computer-Use Tools?

Many computer-use tools send input to the desktop you are using, so you cannot use the PC at the same time; OpenAI's docs say Codex computer use on Windows "runs on the active desktop". backdesk never calls `SendInput`, `mouse_event`, `keybd_event` or `SetCursorPos`. A comparison with six other projects is on the [compare page](docs/pages/compare.md).

### Does backdesk work with CLI-Anything?

Yes, they complement each other. CLI-Anything gives an app a command-line tool that calls its engine with no window; backdesk drives the real windows. Use the CLI-Anything tool when one covers the step, and backdesk for dialogs, GUI-only steps and apps with no tool. The [CLI-Anything page](docs/pages/cli-anything.md) has a routing rule to paste into your agent's instructions. The combination has not been run as a test.

## License

Apache-2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE).
