# Claude Code computer-use issues + docs (read 2026-11-23 via WebFetch of issue pages; page text treated as data)

## #69286 https://github.com/anthropics/claude-code/issues/69286
Title: [Computer use] Non-allowlisted windows get minimized on session start, disruptive on multi-monitor
Opened 2026-06-18 (daniyar-sadykov). State: open. Labels: bug, platform:windows, stale (re-added 2026-11-23).
Env: Windows 10 Pro, dual monitor, Chrome 149. No app version.
Reported: on first screenshot/action, apps not in request_access allowlist are minimized/hidden, not masked; tool text "X were open and got hidden before this screenshot (not in the session allowlist)". Asks: capture only target window, mask-instead-of-minimize mode, document it.
Comments (community): Win11 ARM64 3 monitors, allowlist did not prevent minimizing, even Claude Code's own window; Win11 3 monitors ~22 windows hidden; apps moved to other monitors cannot be found.
Maintainer: none. Linked dupes: none (#103212 lists it as possibly related).
Label: REPORTED BUG (labelled bug by repo). Hiding is the tool's own output text, so also looks like intended behavior; no maintainer confirms either.

## #103212 https://github.com/anthropics/claude-code/issues/103212
Title: Computer use on Windows: screenshots are black even for granted full-tier apps
Opened 2026-10-18. State: closed as duplicate 2026-11-15. Labels: area:desktop, bug, platform:windows.
Env: Windows 11 Pro 10.0.26300, 3 monitors (built-in + 2 LG), primary 1920x1080, Claude desktop app Code tab, tier full, screenshotFiltering: mask. App version not stated.
Reported: granted apps (Notepad, Calculator...) give uniform dark frame; typing works; persists after reboot.
Community (zhangdog0406, unconfirmed hypothesis): ending TabTip.exe restored screenshots; touch keyboard topmost window masks frame.
Maintainer (bpasero-ant): "Duplicate of #88937." Related: #50807 (not opened).
Label: REPORTED BUG; duplicate closure = MAINTAINER CLAIM (dup only).

## #88937 (original) https://github.com/anthropics/claude-code/issues/88937
Title: Screenshots return black/masked images on Windows - screenshotFiltering: mask blocks all computer-use
Opened 2026-08-23 (at865). State: open. Labels: bug, has repro, platform:windows, area:desktop, area:cowork.
Env: Windows 11 Pro 10.0.26200, Claude Code desktop, Claude Code 2.1.185; regression, last good unknown; monitors not stated.
Reported: every screenshot solid black; request_access returns screenshotFiltering "mask".
Community causes (unconfirmed by maintainers): mask applied to raw window bounds, no z-order/occlusion (Funnypie, app 1.40609.0.0); transparent click-through full-screen overlay from cua-driver.exe (disabling cua-driver-serve task fixed it; maplw0, app 1.44121.4); elevated maximized Windows Terminal cannot be hidden due to UIPI, its bounds mask frame, minimizing fixed (randsu, Win 10.0.26300, 3840x2160 @200%, CC 2.1.296).
Maintainer: added area:desktop 2026-11-02; marked #91079 and #103212 duplicates 2026-11-15. No substantive statement.
Label: REPORTED BUG; causes are UNVERIFIED community diagnoses.

## #103373 https://github.com/anthropics/claude-code/issues/103373
Title: Computer use `request_access` is auto-denied without any prompt when... (truncated by fetch)
Opened 2026-10-19 (happycrelab-web). State: open (closed as completed then reopened same day). Labels: bug, area:desktop, area:permissions, platform:windows.
Env: Claude desktop 2.42304.0, Windows 11 Home (Oct); 6.28899.2 (Nov 21 follow-up). Monitors not stated.
Reported: request_access from a Claude Projects thread via Remote Control returned denied: user_denied instantly, no prompt; same in desktop Code tab prompts fine. Nov 21 revision by reporter: prompt emitted into a local session not being viewed, aborted ~4m50s later; timeout reported as user_denied.
Others: DinamicaTech (Win, desktop 4.4212.0) prompts in main.log never rendered, abort ~5 min; workaround open session's local link (per thread). scott-edwards macOS 27.0.1 desktop 4.16336.0 CC 2.1.317: card in separate local Code session; "Always" approvals not persisted.
Maintainer: no text comments; bpasero-ant marked #107436, #110282, #110911 as duplicates 2026-11-20.
Label: REPORTED BUG (reporter's log analysis; no maintainer confirmation).

## #96817 https://github.com/anthropics/claude-code/issues/96817
Title: Desktop computer use: background mode can't use the macOS file picker, full-screen mode takes over the screen, and prompts can't be answered over Remote Control
NOTE: macOS issue, not Windows modal dialogs.
Opened 2026-09-24 (mannyb223). State: open. Labels: area:desktop, enhancement, platform:macos.
Env: macOS 26 (Darwin 25.6.0), Claude Code 2.1.280, 3 displays, CapCut 9.5.0.
Reported: background control cannot drive macOS Open panel (keystrokes refused; app_bring_to_current_space "a transient system query failure"); fallback full-screen takes over screen and fails when another app comes front ("Google Chrome is not in the allowed applications and is currently in front"); prompts appear on Mac, not answerable via Remote Control.
Maintainer: none. Dupes: none. Labelled enhancement.
Label: DESIGN LIMITATION (labelled enhancement, behaviour as described by reporter; no maintainer confirmation) - reporter-claimed.

## Docs
Computer use tool: https://platform.claude.com/docs/en/agents-and-tools/tool-use/computer-use-tool
- Client-side tool: you translate calls to real actions; Claude has no direct connection. Reference env is Docker+Xvfb+Mutter+Tint2. No Windows-specific guidance seen in first 100000 of 115758 chars (last 15758 chars not read).
- Current toolset `computer_toolset_20260801` (no beta header), 17 members: screenshot, zoom(region), left/right/middle/double/triple_click, left_click_drag, mouse_move, left_mouse_down/up, cursor_position, scroll, type, key(repeat 1-100), hold_key(max 300s), wait(max 300s). Older: computer_20251124 beta header computer-use-2025-11-24.
- tool_use has toolset_name "computer" + member name; tool_result needs tool_use_id + toolset_name; screenshot/zoom return image.
- Coordinates in pixel space of screenshots you return, origin top-left; API does not downscale, oversize rejected. Toolset models: 2576 px long edge, 4784 visual tokens. Older 1568 px / ~1.15MP. Recommended 1024x768 or 1280x720; avoid >1920x1080.
- Batch: blocks run in order, stop at first failure; later blocks get is_error "Not executed: an earlier computer action in this turn failed."
- Limits: prompt injection via screenshots; ~1000-1800 tokens per screenshot; pruning old screenshots invalidates thinking blocks (prefix_mismatch_behavior "drop_block").

Claude Code MCP: https://code.claude.com/docs/en/mcp (first 100000 of 158629 chars read; no cmd /c npx text found in that range)
  claude mcp add [options] <name> -- <command> [args...]
  claude mcp add --env KEY=value --transport stdio myserver -- python server.py --port 8080
  Place another option between --env and name. Scopes: local (default, ~/.claude.json), project (.mcp.json), user (~/.claude.json) via --scope.
  claude mcp add-json example '{"command":"npx","args":["-y","@example/mcp-server"]}'
  .mcp.json: {"mcpServers":{"name":{"command":"...","args":[...],"env":{...}}}}; no `type` = stdio.
  Shutdown: Claude Code closes stdin, ends process tree if still running 300 ms later (before v2.1.296 immediately).
Claude Desktop: https://modelcontextprotocol.io/docs/develop/connect-local-servers
  Windows config %APPDATA%\Claude\claude_desktop_config.json ; macOS ~/Library/Application Support/Claude/claude_desktop_config.json
  {"mcpServers":{"filesystem":{"command":"npx","args":["-y","@modelcontextprotocol/server-filesystem","C:\\Users\\username\\Desktop"]}}}
  Optional "env". Paths absolute. Restart fully. Logs %APPDATA%\Claude\logs: mcp.log, mcp-server-NAME.log (stderr).

MCP spec (current version shown in fetched pages: 2026-07-28; the `latest` URL redirected to it)
- stdio https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio : newline-delimited JSON-RPC, no embedded newlines; server MUST NOT write non-MCP to stdout; stderr may log; server MUST NOT write requests to stdout; server-to-client via InputRequiredResult (this revision drops server-initiated requests; initialize handshake is legacy, probe server/discover).
- Shutdown: client closes stdin, waits, then SIGTERM->SIGKILL (POSIX) or TerminateProcess/Job Objects (Windows). "Servers SHOULD exit promptly when their standard input is closed". That EOF is the only portable disconnect signal. Unexpected exit: client SHOULD restart; in-flight requests lost.
- Tool result https://modelcontextprotocol.io/specification/2026-07-28/server/tools : result {resultType:"complete", content:[...], isError:false, structuredContent?}. Image: {"type":"image","data":"<base64>","mimeType":"image/png","annotations":{...}}. Tool execution errors: isError:true in result; protocol errors: JSON-RPC error (-32602 unknown tool).
- Cancellation https://modelcontextprotocol.io/specification/2026-07-28/basic/utilities/cancellation : client sends notifications/cancelled {requestId, reason?}; stdio client MUST send it; server SHOULD stop work, free resources, not respond; MAY ignore if unknown/complete; race conditions must be handled; server MUST NOT send notifications/cancelled except to tear down subscriptions/listen. Streamable HTTP: closing stream = cancellation.
- Progress https://modelcontextprotocol.io/specification/2026-07-28/basic/utilities/progress : client puts params._meta.progressToken (string|int, unique); server MAY send notifications/progress {progressToken, progress (must increase), total?, message?}; must stop after completion; rate limit.
