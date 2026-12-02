# Changelog

All notable changes are listed here. The format follows Keep a Changelog. Versions follow Semantic Versioning.

## [Unreleased]

## [0.4.0] - 2026-12-02

### Added

- Action history: each session keeps its last 200 actions in memory (on by default; `session_start` `history: false` turns it off). `workflow_history` lists them without typed text, and `workflow_save` saves a step range as a workflow after the task worked, so wrong turns stay out.
- `workflow_list` shows runs, failures, the last run time and its result for each workflow.
- The MCP instructions ask agents to save a task that worked and took more than about 5 actions.

### Changed

- An action that ran but could not be described is kept as an `unrecorded` step, so a workflow saved across it stops there instead of skipping it.

## [0.3.0] - 2026-12-02

### Added

- Saved workflows: `workflow_record_start` and `workflow_record_stop` record a session's actions; `workflow_run` replays them without screenshots, with new values for typed text; `workflow_list` and `workflow_delete` manage them. Each step finds its window (class and title) and control (role and name) again, and points are kept as fractions of the control they hit, so a moved or resized window still works. A step that cannot find its target stops the run with `workflow_step_failed`.
- Typed text in a recording becomes a param unless it is listed in `literals`; params are never written to disk.

## [0.2.1] - 2026-12-01

### Changed

- The agent window glow has square corners: a 2 px solid edge with a square fade inward.

## [0.2.0] - 2026-12-01

### Added

- Visible desktop mode, now the default (`session_start` `desktop`: `visible` or `hidden`). Apps open on your own desktop and are driven by posted messages and control calls, never your cursor or keyboard. Measured: 100 mixed operations, 0 injected keyboard or mouse events, 0 foreground changes.
- Green inner glow on every agent window and a green agent pointer at each click, drawn by the daemon as click-through overlays.
- Per-window lock: agent input to a window you are using is refused (`user_in_target_window`).
- New look for the viewer and the documentation site: forest green, moss and one electric-leaf accent.

### Changed

- `session_start` without `desktop` now starts a visible session. Pass `"desktop": "hidden"` for the previous behavior.

### Known issues

- `File_dialog_is_listed_as_owned_dialog_and_can_be_driven` fails on this machine, also on the 0.1.0 commit: the file dialog's tree has no Edit inside a ComboBox.

## [0.1.0] - 2026-12-01

First prerelease. This entry lists what exists and was tested on one Windows 11 Home machine (26H2, build 10.0.26300.9974).

### Added

- Local daemon, CLI and stdio MCP server (`backdesk daemon`, `doctor`, `ops`, `call`, `mcp`, `view`, `takeover`).
- Hidden-desktop backend: sessions on a separate Win32 desktop, apps started inside a job object, window capture, posted-message input and Win32 or UI Automation control calls.
- Operations: sessions, leases, `app_launch`, `observe`, `wait_for`, `click`, `double_click`, `scroll`, `type_text`, `key`, `drag`, `invoke`, `set_text`, `window_list`, `recover_report`, and human handoff and takeover operations.
- Receipts for input operations with route, target, what was dispatched, what changed and what was not verified.
- Typed errors with `retryable` and `handoffRecommended`.
- Privacy defaults: no screenshots or typed text stored, logs pruned after 7 days, clipboard never read, local pipe only.
- `backdesk doctor` host check, and a host isolation detector that counts OS-flagged injected input.
- One-line installer `scripts/install.ps1`: downloads the release, verifies its SHA-256, installs per user, adds to PATH, runs `doctor`; `-Uninstall` removes it.
- Packaging script `scripts/package.ps1` (self-contained single-file win-x64 exe, zip, SHA256SUMS.txt).
- Documentation site generator `scripts/build-docs.py`.

### Tested

- Build: 0 warnings, 0 errors. `dotnet format --verify-no-changes` clean.
- Unit tests: 70 passed. Desktop tests: 49 passed, 1 skipped (the real takeover switch).
- Host isolation run, 100 mixed operations: 0 injected keyboard events, 0 injected mouse events, host foreground unchanged.
- MCP end to end with the official MCP C# SDK client.
- 7-Zip File Manager 25.01 and LibreOffice Calc 25.8.2.2 scripts.

### Known limits

- Viewer redesign: dark theme, follows new sessions, fits to the agent's windows, marks the last click, shows the last 30 actions, confirms Take Over and Stop Session. Session info now includes `recent` (last 30 receipt summaries with the action's coordinates and agent id).
- Codex CLI 0.172.0 completed the fixture form workflow over MCP. Real Claude client runs are pending.
- Takeover is experimental: the real switch is exercised only in dry-run.
- Not tested: other Windows editions, ARM64, mixed-DPI, negative monitor coordinates, browsers, Electron, WinUI, games.
- Not built: VM worker, RDP child-session backend, macOS, Linux.
- Desktop isolation is not a security sandbox.

See `docs/pages/limitations.md`.
