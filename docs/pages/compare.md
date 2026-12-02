# backdesk Compared With Other Windows Computer-Use Projects

This page lists reported problems with computer use on Windows and macOS, the requirement backdesk took from each, and the test behind it. It also has a neutral feature table for six other projects. No performance comparison was run, and the other projects' numbers are their authors' claims.

How this was researched: issue pages and project READMEs were read on 2026-11-23 through a summarizing fetch tool, not as raw HTML. Issue counts are not used as evidence of how common a problem is. Labels: **BUG** is a reported bug whose cause is not confirmed by a maintainer. **LIMIT** is a design limitation. **CLAIM** is a maintainer or README claim. **MEASURED** was run on the backdesk test machine.

## Complaint, Impact, Requirement, Test

| # | Complaint and source | Impact | backdesk requirement | Test |
|---|---|---|---|---|
| 1 | System-wide lag during and after computer use that ends when the helper process is killed. [openai/codex#56941](https://github.com/openai/codex/issues/56941), [#41323](https://github.com/openai/codex/issues/41323) (BUG, open) | Host unusable | Capture on demand only. No idle capture. No overlay on the host. | After 100 operations the worker holds no open capture session. Idle CPU and memory were recorded ([benchmarks](benchmarks.html)); the capture-session check is not claimed. |
| 2 | Control indicator and input stay held until the whole agent turn ends. [openai/codex#46675](https://github.com/openai/codex/issues/46675) (BUG, open) | Human locked out during non-UI work | The lease expires after a time without UI calls, plus an explicit release. | Idle client: the lease frees within the timeout. |
| 3 | System cursor invisible after a session, reboot needed. [openai/codex#25200](https://github.com/openai/codex/issues/25200) (BUG, open) | Host broken after the run | Never touch the host cursor. Teardown also runs on a crash. | Host cursor sampled before and after exit and after a forced kill. |
| 4 | Capture fails: `SetIsBorderRequired failed`, `FrameArrived timed out`, `E_INVALIDARG`. [openai/codex#31108](https://github.com/openai/codex/issues/31108) (closed as duplicate), [#49383](https://github.com/openai/codex/issues/49383) (BUG, open) | Agent blind | Typed capture errors and bounded timeouts. | Closed, zero-size and hung windows give a typed error within the deadline. |
| 5 | Screenshot and click coordinates may not match on multi-display setups. One unverified commenter on #31108. | Wrong click | An observation carries window, bounds, DPI, coordinate space and time. The action is checked against it. | Moving or resizing between observe and act rejects the action as stale. |
| 6 | Windows outside the allowlist get minimized or hidden. [anthropics/claude-code#69286](https://github.com/anthropics/claude-code/issues/69286) (BUG, open) | User's windows vanish | Never minimize, hide or move a host window. | Host window state unchanged after 100 operations (measured, [benchmarks](benchmarks.html)). |
| 7 | Black screenshots for granted apps. [anthropics/claude-code#103212](https://github.com/anthropics/claude-code/issues/103212) (closed as a duplicate of [#88937](https://github.com/anthropics/claude-code/issues/88937), which is BUG, open) | Agent blind, acts anyway | Detect black frames and return a diagnosis, never a silent success. | A black-surface fixture exists. The code is `capture_black`. |
| 8 | Permission prompt shown on a session nobody is viewing, timeout reported as a denial. [anthropics/claude-code#103373](https://github.com/anthropics/claude-code/issues/103373) (BUG, open) | False "user denied" | Authorization from a policy declared up front. `approval_timeout` and `permission_denied` differ. | One test for each error. |
| 9 | Background mode cannot drive a file picker and the fallback takes over the screen. [anthropics/claude-code#96817](https://github.com/anthropics/claude-code/issues/96817) (macOS only, LIMIT as the reporter describes it) | Workflow dead-ends or takes the screen | Child dialogs of an authorized window are targets. If one cannot be driven, hand off. Never a foreground fallback. | The 7-Zip and Calc dialogs were driven ([examples](examples.html)). |
| 10 | Silent fallback to foreground input when background input is unavailable. Requested in [openai/codex#41323](https://github.com/openai/codex/issues/41323). OpenAI docs: "On Windows, Computer Use runs on the active desktop" ([source](https://developers.openai.com/codex/app/computer-use)). | Surprise takeover | Fail closed with `background_input_unavailable`. | MEASURED: `SendInput` from a hidden-desktop thread returned 0, error 5. |
| 11 | No isolated option on Windows Home. Anode's README says it refuses on Home (CLAIM). Microsoft: Home cannot host Remote Desktop, Windows Sandbox or the Hyper-V role ([sources](windows-home.html)). | Home users excluded | A Home path, and editions listed only after they pass. | Doctor and desktop suite pass on one Home machine. Other editions untested. |
| 12 | "Input sent" reported as success. Counter-example: trope-cua returns per-action receipts (CLAIM, README). | False success | Receipts say route, target, what was dispatched, what changed and what was not verified. | Receipt fields are present in the fixture run ([API](api.html)). |

The Test column names the test each requirement calls for. Results exist only for rows 6, 8 and 10, and in part for rows 1, 9, 11 and 12. For the other rows the code is built to the requirement, and no passing result is claimed here beyond what the [recovery](recovery.html) and [benchmarks](benchmarks.html) pages state.

## Feature Comparison

Each row is that project's own claim, from its README or source as read on 2026-11-23, except the backdesk row. "Home" is whether Windows Home is mentioned. Versions and licenses are from the GitHub API. Nothing here was run by backdesk's author.

| Project | License, version | Input as described | Isolation as described | Windows Home |
|---|---|---|---|---|
| backdesk | Apache-2.0, 0.3.0 (prerelease) | posted messages and control calls, on your desktop or a hidden one | your desktop (default) or a separate Win32 desktop, same user, not a sandbox | tested on one Home machine |
| [Anode](https://github.com/skulitom/Anode) | MIT, v0.11.4 | real input inside a child session | loopback RDP child session; "desktop isolation, not a security sandbox" | README: unsupported, refuses on Home |
| [bgdesk](https://github.com/enwong93-sketch/background-computer-use) | MIT, v2.0.0 | `SendInput` inside a child session | loopback RDP child session; needs a one-time elevated enable | not mentioned |
| [trope-cua](https://github.com/tropeai/trope-cua) | MIT, source preview | posted messages and UI Automation; a transient foreground path exists for key presses | works on the user's desktop; child-session lane unfinished | not mentioned |
| [AgentMouse](https://github.com/Mint-hfut/AgentMouse) | Apache-2.0, v0.7.0-beta.19 | posted messages and touch injection; no keyboard | one isolated helper per screenshot; hidden windows not capturable | not mentioned |
| [Windows-MCP](https://github.com/CursorTouch/Windows-MCP) | MIT, v0.9.0 | real input on the user's desktop | none | not distinguished |
| [Hybrid-Computer-Use](https://github.com/microsoft/Hybrid-Computer-Use) | MIT, v1.0.1 | `SendInput` plus UI Automation actions | none; README advises a dedicated desktop or VM | not mentioned |

Per the source files read, none of the six uses a separate Win32 desktop (`CreateDesktop`). That is a reading of their code by a summarizing tool, not a full audit.

Claims the other projects publish about themselves, such as bgdesk's 1,536-operation run, were not reproduced. backdesk does not claim to be faster, safer or more complete than any of them. The first release's own limits are on the [limitations](limitations.html) page.

## Related

[Isolation options](isolation-options.html), [Windows Home](windows-home.html), [benchmarks](benchmarks.html).
