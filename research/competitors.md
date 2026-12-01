# Competitor survey, 2026-11-23

Method: WebFetch (a summarizing model) over github.com pages, api.github.com and raw.githubusercontent.com. Source claims are summarizer readings of the raw file, not my own line-by-line reads. "pushed_at" is the API field, used as last-commit proxy. [README]=maintainer claim, [SRC]=source file read, [API]=GitHub API.

## 1 enwong93-sketch/background-computer-use (bgdesk)
- Exists y. https://github.com/enwong93-sketch/background-computer-use . pushed_at 2026-10-17 [API https://api.github.com/repos/enwong93-sketch/background-computer-use]. Release v2.0.0 2026-10-17, asset bgdesk-v2.0.0-win-x64.zip [API .../releases]. 1 commit on main [README page].
- License MIT [API]. C# / .NET (build needs .NET 10 SDK; release bundles runtime) [README].
- Input: SendInput only, inside a Windows child session (loopback RDP under the user's logon) [SRC src/bgdeskw/Input.cs; README]. README says some actions use window messages; Input.cs has no PostMessage. Layers.cs uses PostMessage only for WM_CLOSE [SRC Layers.cs]. No CreateDesktop [SRC Virtual.cs].
- Host cursor/focus: README claims "your monitors, pointer and keyboard stay yours" and "pointer position and foreground window were unchanged across these runs". Evidence [README]: 3 agents x 3 min, 1,536 ops, no errors, no wrong-layer input; median 0.3 s/call, p95 2.5 s. No video mentioned. Not tested: games, multi-hour, other Windows editions.
- Capture: Virtual.cs imports PrintWindow (SnapshotCore) [SRC]; README says PNG "taken straight from the screen". No BitBlt/DXGI/WGC seen. Which one feeds screenshots: UNVERIFIED.
- Edition: "Windows 10 or 11, x64", developed on 11 Enterprise 25H2; Home not mentioned [README]. Account must have a password (no PIN/blank) [README].
- Multi-agent: up to 12 layers, per-layer clipboard [README]. Containment.cs: SetWindowPos no-activate, SetWinEventHook; no SetForegroundWindow, no cursor APIs [SRC Containment.cs].
- Isolation: same account, same files and apps, second desktop with own input queue; any process as the user can reach the agent pipe [README]. No process/FS sandbox.
- MCP: screenshot, click, mouse_move, drag, scroll, key, type, launch, list_windows, clipboard_read, clipboard_write, ask_user, desktop_stop [README]. Plus 127.0.0.1 web "workplace" with take-over.
- Setup: install.ps1 per agent; `bgdesk enable` elevated once; stores password in Credential Manager; edits MCP configs [README]. No driver.
- Limits [README]: single-instance apps hand off; elevated windows undrivable; whole-screen shortcuts refused; untested agents other than Codex/Claude Code.
- Reuse: MIT, reusable in Apache-2.0/MIT with notice. Candidates: Input.cs, Layers/Containment, Mcp.cs. (My note, not a recommendation.)

## 2 skulitom/Anode
- Exists y. https://github.com/skulitom/Anode . pushed_at 2026-11-19 [API]. Latest release v0.11.4 2026-10-31 (v0.11.3 2026-10-18) [API .../releases]. 161 commits [page].
- License MIT [API]. Optional paid "Anode Business licence" GBP 50/dev/yr, no features unlocked [README]. C# / .NET 10 [API, README].
- Input: SendInput (scan codes by default), run only inside seat host in a child session; GetCursorPos, MapVirtualKey, GetSystemMetrics [SRC src/Anode/Core/Input/InputInjector.cs]. Seat = loopback RDP child session; daemon hosts RDP ActiveX with ConnectToChildSession, seat host started via temporary Task Scheduler task [doc docs/ARCHITECTURE.md]. WTSEnableChildSessions etc. [SRC Core/Session/ChildSession.cs]. No CreateDesktop mentioned.
- Host cursor/focus: claims "no cross-session injection primitive anywhere"; daemon patches RDP viewer import so viewer cannot move user's pointer unless visible+foreground+control taken [ARCHITECTURE.md]. Evidence: repo has evals/, CLI self-test and *Checks.cs files; published numbers/video: UNVERIFIED (not read).
- Capture: Graphics.CopyFromScreen (GDI+) inside the seat session; WTSQuerySessionInformation to detect disconnect [SRC Core/Capture/ScreenCapture.cs]. Plus UI Automation reader. README: protected video / exclusive fullscreen may not capture.
- Edition: Pro/Enterprise/Education or Server; Home unsupported; `anode up` refuses on Home [README, ARCHITECTURE.md]. x64 only.
- Multi-agent: one seat per PC; exclusive desktop lease, agents take turns [README, ARCHITECTURE.md; docs/MULTI-AGENT.md not read].
- Isolation: "desktop isolation, not a security sandbox"; files/accounts/network shared [README].
- MCP: 41 tools (guidance, screenshots, audio, input, accessibility, UI waits, display, Android emulators, launch, command jobs) [README]. Exact list not read.
- Setup: install.ps1, `anode setup` as admin once, `anode configure`, `anode start --hidden`; Scoop; Claude Code plugin [README]. Optional HidHide/ViGEm for gamepad.
- Limits [README]: one seat; PIN/Hello sign-in needs password; gamepads reach main desktop without HidHide.
- Reuse: MIT. Note COMPARISON.md is Anode's own text about others (maintainer claim).

## 3 Mint-hfut/AgentMouse
- Exists y. https://github.com/Mint-hfut/AgentMouse . pushed_at 2026-11-16 [API]. Latest release v0.7.0-beta.19 2026-11-16 [API]. 20 commits. Beta.
- License Apache-2.0 [API]. JavaScript (Node 18+) + C# (.NET Framework) + C (MinHook-based activation guard, vendored) + vendored Windows-MCP Python for Full edition [file tree API; README].
- Input: PostMessage, SendMessageTimeout, InitializeTouchInjection/InjectTouchInput; no SendInput/SetCursorPos imported [SRC Native.cs]. Native guard (MinHook) protects target UI thread activation and virtual pointer queries [README; native/activation-guard.c exists, not read]. Browser: Chrome debugger/CDP coordinate input via extension [README]. Keyboard/batch input return unsupported errors [README].
- Host cursor/focus: README says a Codex test "preserved foreground and keyboard focus"; passed local Codex E2E on 2026-11-16; ten covered-Chrome desktop checks; CI browser test "does not claim desktop non-interference". No video.
- Capture: Windows.Graphics.Capture per window (CreateForWindow, frame pool, D3D11); no fallback [SRC WindowCapture.cs]. Win10 1903+.
- Edition: Windows x64; Home not mentioned [README].
- Multi-agent: one paired browser profile and one controlling agent at a time [README].
- Isolation: "one isolated helper per screenshot"; no FS/process sandbox claim.
- MCP: Core 11 tools pointer_open/status/list_windows/list_apps/inspect_window/observe/move/click/drag/scroll/pause; Full = 26 tool names [README].
- Setup: ZIP + install.cmd; Chrome extension loaded manually; admin/driver need not stated [README]. Unsigned binaries (SignPath pending). Needs MinGW to build guard.
- Limits [README]: hidden/minimized not capturable/clickable; covered-window scroll rejected; keyboard, cloaked windows, cross-app DnD outside verified scope. Notice about a "WeChat incident" advising against older downloads.
- Reuse: Apache-2.0, fine for Apache/MIT with notice; vendored Windows-MCP (MIT) and MinHook (license: UNVERIFIED, see vendor/minhook).

## 4 tropeai/trope-cua
- Exists y. https://github.com/tropeai/trope-cua . pushed_at 2026-07-21 [API]. Only tag v0.1.0-source-preview [API tags]. 366 commits. README install links point to voctory/trope-cua (mismatch) [README page].
- License MIT, plus NOTICE [page, API]. C# (.NET, src/CuaDriver.Win) and Swift (macOS) [tree].
- Input: PostMessageW (mouse/key/char), SendMessageTimeoutW, SendMessageW WM_SETTEXT, UIA patterns, MSAA; SendInput only in PressKeyWithTransientForegroundAsync after SetForegroundWindow + AttachThreadInput [SRC Input/WindowMessageInput.cs]. AppBroadcast InputInjector: probe only, injects parent-session input, can move real cursor [SRC HardCases/AppBroadcastInputInjector.cs]. Chromium via CDP.
- Cursor/focus: every action returns a receipt with background_safe, cursor_moved, foreground_changed [README]. docs/no-regression-contract.md exists (not read). Fallbacks are reported.
- Capture: PrintWindow(PW_RENDERFULLCONTENT) primary, CopyFromScreen fallback [SRC Capture/WindowCapture.cs]. WGC planned/seam only (WgcCaptureSeam.cs; docs/capture.md says WGC is the production path, current code is bring-up).
- Child session lane: WTSEnableChildSessions + RDP ActiveX ConnectToChildSession; one-time elevation; not complete: no action lane, SendInput not yet restricted to child session [docs/child-session.md].
- Edition: Win10 1903+ / Win11; Home not mentioned [README].
- Multi-agent: Chromium/Electron parallel work needs separate profiles + CDP ports [README]. Session-level: UNVERIFIED.
- Isolation: "not a VM or sandbox"; same-session tools operate on real user desktop [README].
- MCP: stdio server/daemon/CLI; tools list_windows, get_window_state, click, check_permissions, type/press/scroll/set_value, etc. (full list in src Tools/ dir: ~35 tools incl. screenshot, hotkey, zoom, launch_app, child_session_*, recording, replay) [README; tree].
- Setup: scripts/install-windows.ps1 -SelfContained, .NET SDK per global.json; admin only for child session [README; child-session.md].
- Limits [README]: not all apps expose UIA/MSAA route; games/DirectX/canvas need child-session or AppBroadcast.
- Reuse: MIT, reusable. WindowMessageInput, UIA/MSAA code, receipt model.

## 5 CursorTouch/Windows-MCP
- Exists y. https://github.com/CursorTouch/Windows-MCP . pushed_at 2026-11-23 [API]. Latest release v0.9.0 2026-11-22 [API]. 898 commits.
- License MIT (file LICENSE.md) [API]. Python 3.14+, uv [README].
- Input: real user desktop: SetCursorPos, mouse_event (absolute, virtual desk), keybd_event, SendInput only for unicode chars [SRC src/windows_mcp/uia/core.py]. Claims no background mode. ControlStatus: user takeover "best-effort, not a security boundary"; control returns to user after 10 s inactivity [README].
- Cursor/focus: moves real cursor (by design). No non-interference claim.
- Capture: dxcam (DXGI) -> mss -> PIL ImageGrab [SRC desktop/screenshot.py]. UIA tree via comtypes.
- Edition: Windows 10/11, no edition distinction; elevated apps may fail; does not self-elevate [README].
- Multi-agent: UNVERIFIED (not stated). Transports: stdio, SSE, streamable HTTP; optional auth keys, IP allowlist, TLS, OAuth [README].
- Isolation: none; "full system access", telemetry on by default (opt out ANONYMIZED_TELEMETRY=false) [README].
- MCP tools: Click, Type, Scroll, Move, Shortcut, Wait, WaitFor, ControlStatus, DisplayInventory, Screenshot, Snapshot, App, PowerShell, FileSystem, Scrape, MultiSelect, MultiEdit, Clipboard, Process, Notification, Registry [README].
- Setup: `uvx windows-mcp serve`; no admin/driver [README].
- Limits [README]: text selection weak; Type unsuited to IDEs; no games.
- Reuse: MIT. Python UIA tree code (tree/, uia/) portable only in a Python project.

## 6 microsoft/Hybrid-Computer-Use (HCU)
- Exists y. https://github.com/microsoft/Hybrid-Computer-Use . pushed_at 2026-11-18 [API]. Tags v1.0.1, v1.0.0 [API tags]. 35 commits. Paper https://arxiv.org/abs/2610.41432 [README].
- License MIT [API]. Go core + C# .NET 8 Windows provider (FlaUI UIA3, Win32) + Swift macOS + Python Linux [README; tree].
- Input: SendInput only, absolute mouse via SendInput, in NativeDesktop.Input.cs [SRC computer-use/native/windows/ComputerUse.Windows.Runtime/NativeDesktop.Input.cs]; plus UIA actions (UiaProvider.Actions.cs, not read). "HCU sends real input to the signed-in desktop" [README].
- Cursor/focus: not isolated; README advises dedicated desktop or disposable VM. "targets a desktop the agent has to itself".
- Capture: Graphics.CopyFromScreen, full desktop [SRC NativeDesktop.Capture.cs].
- Edition: Win10/11; Home not mentioned. Needs .NET 8 + PowerShell 7 to build.
- Multi-agent: one daemon per desktop; OSWorld runs use one agent per fresh VM [README].
- MCP: 2 tools, AX (a11y tree, refs, batches up to 64 steps, diff) and GUI (screenshot, zoom, batched pointer/keyboard) [README].
- Evidence: README reports OSWorld 1.0/2.0, Windows Agent Arena, MacAgentBench, WeaveBench vs CUA Driver baseline (authors' claims, numbers not copied).
- Setup: make build-local, make smoke, `computer-use doctor`; no admin stated.
- Reuse: MIT; UIA runtime files (UiaProvider*, bounded tree traversal) reusable if you want C#; THIRD_PARTY_NOTICES.md exists.

## Common caveats
- Only Anode (README + ARCHITECTURE) explicitly excludes Windows Home. None of the others state Home works or fails.
- No repo uses CreateDesktop (per source read), none uses a driver. Two (bgdesk, Anode) use RDP loopback child session; trope-cua partially.
- Not read: LICENSE text files (SPDX from API only), Anode docs/MULTI-AGENT.md and evals, AgentMouse native guard source, HCU UIA actions.
