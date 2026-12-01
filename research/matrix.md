# Complaint to regression-test matrix

Checked 2026-11-23. Issue pages were read through a summarizing fetch tool, not raw HTML. Labels:
**BUG** = reported bug, cause not confirmed by a maintainer. **LIMIT** = design limitation.
**CLAIM** = maintainer or README claim. **MEASURED** = run on this PC (Windows 11 Home 10.0.26300, 2 x 1920x1080).
Issue counts are not used as prevalence. Full notes: `codex-issues.md`, `claude-issues.md`, `competitors.md`, `windows-platform.md`.

| # | Complaint | Source and label | User impact | Product requirement | Regression test |
|---|---|---|---|---|---|
| 1 | System-wide lag during and after computer use; ends when the helper process is killed | openai/codex #56941, #41323 (BUG, open) | Host unusable | Capture on demand only. Idle capture rate defaults to 0. No overlay on the host | After 100 operations, worker holds zero open capture sessions; idle CPU and memory recorded |
| 2 | Control indicator and input stay held until the whole agent turn ends | openai/codex #46675 (BUG, open) | Human locked out during non-UI work | Lease expires N seconds after the last UI call, plus explicit release | Client stays connected and idle: lease is free within the timeout |
| 3 | System cursor invisible after a session, reboot needed | openai/codex #25200 (BUG, open; one report on build 26300) | Host broken after the run | Never touch the host cursor. Teardown also runs on crash | Host cursor position and visibility sampled before and after normal exit and after a forced kill |
| 4 | Capture fails: `SetIsBorderRequired failed`, `FrameArrived timed out`, `E_INVALIDARG` | openai/codex #31108 (closed as duplicate of #25178), #49383 (BUG, open) | Agent blind | Typed capture errors, bounded timeouts, more than one capture route | Closed window, zero-size window, hung app: typed error inside the deadline |
| 5 | Screenshot and click coordinates may not match on multi-display setups | Comment on #31108 (one commenter, unverified) | Wrong click | Observation carries window id, bounds, DPI, coordinate space, timestamp; all checked at action time | Move or resize between observe and act: action rejected as stale. Mixed-DPI fixture |
| 6 | Windows outside the allowlist get minimized or hidden | anthropics/claude-code #69286 (BUG, open) | User's windows vanish | Never minimize, hide or move a host window | Visible-window snapshot equal before and after 100 operations |
| 7 | Black screenshots for granted apps | anthropics/claude-code #103212, duplicate of #88937 (BUG, open, has repro) | Agent blind, acts anyway | Black-frame detection returns a diagnosis, tries another route, then hands off | Fixture with a black surface: result is `capture_black`, never a silent success |
| 8 | Permission prompt shown on a session nobody is viewing; timeout reported as a denial | anthropics/claude-code #103373 (BUG, open) | False "user denied" | Authorization comes from a local policy declared up front. `approval_timeout` and `denied` are different errors | One test for each error |
| 9 | Background mode cannot drive a file picker; fallback takes over the screen | anthropics/claude-code #96817 (macOS only; LIMIT as the reporter describes it) | Workflow dead-ends or takes the screen | Child dialogs and menus of an authorized window are explicit targets. If one cannot be driven: `handoff_required`, never a foreground fallback | File-dialog fixture |
| 10 | Silent fallback to foreground input when background input is unavailable | Request in openai/codex #41323; OpenAI docs: "On Windows, Computer Use runs on the active desktop" (LIMIT) | Surprise takeover | Fail closed with `background_input_unavailable`. Isolation check before any input | MEASURED: `SendInput` from a hidden-desktop thread returned 0, error 5. Test asserts the isolated backend has no host input route |
| 11 | No isolated option on Windows Home | Anode README: refuses on Home (CLAIM). bgdesk: Home untested (CLAIM). Microsoft: Home cannot host Remote Desktop, Windows Sandbox or the Hyper-V role | Home users excluded | A Home path, with each edition listed only after it passed | Diagnostic and desktop suite pass on Home; table lists tested builds only |
| 12 | "Input sent" reported as success | trope-cua returns per-action receipts (does this well) | False success | Receipt: route, target, what was dispatched, what changed, what was not verified | Every action test asserts the receipt fields |

## What competitors already do well

| Project (version, license) | Does well | Gap the first release can close |
|---|---|---|
| Anode (v0.11.4, MIT) | Real input in a child session, exclusive lease, 41 tools | Refuses on Home; one seat per PC |
| bgdesk (v2.0.0, MIT) | Up to 12 layers, published run numbers (1,536 operations, authors' claim) | Needs an elevated one-time enable; Home untested |
| trope-cua (source preview, MIT) | Receipts with `cursor_moved`, `foreground_changed` | Child-session lane unfinished; can take transient foreground |
| AgentMouse (v0.7.0-beta.19, Apache-2.0) | Per-window capture, no cursor movement | No keyboard; hidden windows not capturable |
| Windows-MCP (v0.9.0, MIT) | Zero setup, 21 tools | Uses the user's real cursor and desktop |
| Hybrid-Computer-Use (v1.0.1, MIT) | Accessibility batching, cross-platform | No isolation; advises a dedicated desktop or VM |

None of the six uses a separate Win32 desktop (`CreateDesktop`), per the source files read.

## Measured on this PC (probes in `probe/`)

| Check on a hidden Win32 desktop | Result |
|---|---|
| Create desktop and start processes on it, no admin | Works |
| `PrintWindow` capture (Tk window, Character Map) | Not black (93% and 94% non-black pixels) |
| Posted Unicode text `héllo 日本` into a Tk entry | Exact match |
| Posted click on a native button | Worked |
| Posted double-click by coordinates on a custom grid control | Worked (selected the 4th cell) |
| Posted click on a Tk button | Did not register |
| UI Automation from a helper process on that desktop | Sees the window and 13 descendants; `Invoke` on the found element failed with "Unsupported Pattern" (not yet diagnosed) |
| `SendInput` from a thread on that desktop | Rejected: 0 events, error 5 (access denied) |
| Host foreground window | Unchanged in run 1, changed in run 2 while the user was working; not attributable without a sentinel window |

Not measured: any third-party app, WinUI or Chromium apps, file dialogs, keyboard shortcuts, drag, mixed DPI, negative monitor coordinates, any Windows edition other than Home.
