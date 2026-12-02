# backdesk Limitations and Untested Configurations

backdesk 0.4.0 has been tested on one Windows 11 Home machine. It delivers input as posted messages and control calls, not as hardware input, so some apps will not respond. Elevated windows cannot be driven. This page lists what is known not to work and what has not been tried.

## Tested on One Machine

All results come from one Windows 11 Home 26H2 PC, build 10.0.26300.9974, with two 1920x1080 monitors at 96 DPI. See [benchmarks](benchmarks.html). Codex CLI 0.172.0 completed the fixture form once. Real Claude client runs are pending. The MCP protocol was also verified with the official MCP C# SDK client (list tools, session, launch, observe with image, fill, save, verify the file on disk, cancel during a drag).

## How Input Works, and Where It Stops

- Input is delivered as posted window messages and Win32 or UI Automation control calls to windows on the agent desktop. It is not hardware-level input.
- backdesk never calls `SendInput`, `mouse_event`, `keybd_event` or `SetCursorPos`. `SendInput` from the hidden desktop is rejected by Windows on the test machine (it returns 0, error 5).
- Apps that read raw input or poll physical key state (games, some Chromium, Electron and WinUI apps) may not respond.
- A posted click on a standard Win32 popup menu closes it without choosing. The click returns `unsupported`. Keyboard selection works.
- UI Automation `Invoke` blocks while a modal window it opened is up, so button windows use a posted `BM_CLICK` instead.
- Controls served only by the MSAA proxy return `unsupported`.
- If an action cannot be delivered as posted input, the result is an error (`unsupported`, `background_input_unavailable`, or a handoff). It never falls back to your cursor or keyboard.

## Visible Desktop (the Default)

- Agent apps open on your desktop, behind your current window. The green glow and pointer are drawn by the daemon and ignore your clicks.
- While an agent window (or a dialog it owns) is your foreground window, agent input to it fails with `isolation_check_failed` and `user_in_target_window`. This check exists in code; no automated test has made a window foreground to exercise it yet.
- An agent click on a control that one of your windows covers may be ignored by apps that check which window is under the point (some WinForms buttons do). Use `invoke` instead.
- UI Automation calls that can synthesize input (`set_text` on non-edit controls, `invoke` on windowless controls) run from a private hidden desktop, so any input they synthesize fails there instead of reaching you. Measured cost: `set_text` through UI Automation took about 2.3 s (p50).
- `takeover` returns `unsupported` for a visible session: its windows are already on your screen.
- Use `"desktop": "hidden"` when you do not want to see the apps, or when an app must not be clicked by mistake.

## Saved Workflows

- Tested on the fixture form: recorded in one session, replayed in a new session against a new app instance with new text, including a click by position; and saved from history after the fact, leaving a wrong step out. Not yet tried on Office, browsers, Premiere or other large apps.
- Action history (on by default) reads the window's control tree before every action. On the fixture form that is quick; on large apps it has not been measured and may add noticeable time per action. Start the session with `history: false` if it does.
- Whether agents actually save workflows depends on them following the MCP instructions; nothing forces it.
- Replay finds windows by class and title, and controls by role and name, with the control id as a fallback. Apps that draw their own UI with no control tree (some editors and games) only give replay a position inside the window, scaled to its current size. That can miss when the layout changes.
- A workflow is a straight list of steps. It has no branches, loops or checks for a result; it stops at the first step whose window or control does not appear within `stepTimeoutMs` (10 s by default), and the agent continues from there.
- Each step waits only for its own window and control. A step after slow work (an export, a download) can time out; raise `stepTimeoutMs` for such workflows.

## Security and Safety Limits

- Desktop isolation is not a security sandbox. Apps run as the same Windows user with the same files and network. See [permissions and privacy](permissions-privacy.html).
- Human-only operations (`takeover`, `handback`) can be called by any local process of the same user through the CLI.
- Elevated (administrator) windows cannot be driven.
- backdesk fails closed when the input desktop cannot be read, for example when the PC is locked or a UAC prompt is showing.
- Takeover is experimental. The real desktop switch was run once on the test machine (3 s, ended by `takeover_end`, input desktop back on `Default`). The return button, the hotkey, the timeout path and both watchdogs have only run in dry-run. The viewer window was checked by hand with a scripted session; no automated test covers its UI.

## App-specific Limits Seen

- LibreOffice: Enter does not confirm the custom-drawn "Non-standard file format" dialog. A click by coordinates does. Its buttons are missing from the accessibility tree.
- LibreOffice: twice, no window appeared for over 60 s while other test suites ran at the same time. Not reproduced since. Cause unknown.

## Untested

| Configuration or app | Status |
|---|---|
| Windows 11 Pro, Enterprise, Education | untested |
| Windows 10, Windows Server | untested |
| ARM64 | untested |
| Mixed-DPI monitors | untested |
| Monitors at negative coordinates | untested (windows at negative desktop coordinates and DPI-awareness modes were tested on the hidden desktop only) |
| Blender, Obsidian | untested |
| Browsers, Electron and Chromium apps | untested |
| WinUI and UWP apps | untested |
| Games | untested |
| Real Codex CLI run | verified once, Codex CLI 0.172.0, fixture form |
| Real Claude Code and Claude Desktop run | pending |

## Not Built

- VM or second-machine worker.
- RDP child-session backend (Windows Home cannot host Remote Desktop).
- macOS and Linux. The core interfaces are OS-neutral, but no backend exists.

Everything on the [roadmap](roadmap.html) is also not built.

## Related

[Recovery](recovery.html), [isolation options](isolation-options.html), [Windows Home](windows-home.html).
