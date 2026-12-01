# Codex computer-use issues (fetched 2026-11-23; WebFetch summaries of issue pages, not raw HTML)
Base: https://github.com/openai/codex/issues/<n>

## 41323 - "Windows Computer Use: target-window capture, background input, and no-overlay mode"
Opened 2026-08-28 (lanfengc). OPEN. Labels app, computer-use, enhancement, performance, windows-os.
Env: Codex app, Windows (no build in OP); commenters mention Win11, 26H2, multi-monitor.
Reported: system-wide desktop lag + blue overlay; asks HWND-scoped capture, background input (PostMessage/WM_CHAR) w/o moving cursor or stealing focus, no-overlay option, explicit "background_input_unavailable" status instead of silent foreground fallback.
Maintainer: none visible (only github-actions labels).
Related: #36091 #36677 #38710 (lag/DWM stutter), #36603 (screenshot may not match target window), #36019 (display restriction), #46675, #51134.
Label: REPORTED BUG/feature request (enhancement). Maintainer position UNVERIFIED (none). Docs call Windows active-desktop => DESIGN LIMITATION per docs.

## 56941 - "[Windows][26.1021.3705.0][Computer Use] System-wide UI lag persists after Computer Use; killing only codex-computer-use.exe fixes it immediately"
Opened 2026-10-25 (scrudg). OPEN. Labels app, bug, computer-use, performance, windows-os.
Env: Win11 x64, OpenAI.Codex 26.1021.3705.0 MSIX; build/monitors not stated.
Reported: 1-2 s lag in window switching/Start/redraw, persists after the operation; killing only codex-computer-use.exe restores immediately; helper CPU ~140 s. Root cause unconfirmed by reporter (capture/UIA/overlay/retained resources suspected). Later comments: same workaround, Win10 and Win11, UIA traffic from helper.
Maintainer: none visible. Page truncated: last ~10.7k chars unread.
Related: #36091 (closed completed; reporter says recurs), #41323, #52645 (respawning helpers), #45121, #57101, #36833, #58947.
Label: REPORTED BUG.

## 46675 - "Windows Computer Use overlay remains until entire agent turn ends"
Opened 2026-09-19. OPEN. Labels app, bug, computer-use, windows-os.
Env: Win11, package 26.915.4065.0, computer-use plugin 26.915.31945, @oai/sky 0.7.1; monitors not stated. Later: 26.1007.9446.0 (NT 10.0.26100), 26.1013.4894.0, 26.1027.3384.0.
Reported: border + "ChatGPT is using your computer" banner stays until turn ends even for shell/git work; no public close(); Windows QUNS_BUSY notification state for session; local release_control() experiment removed overlay, next screenshot ~3.2 s; first-use ~8.4 s; workaround end turn with queued continuation. macOS reportedly releases cleanly (reporter claim).
Maintainer: none. Linked: none listed (41323 links to it).
Label: REPORTED BUG.

## 25200 - "Windows Computer Use makes system cursor invisible after every session"
Opened 2026-05-30 (LowestEffort). OPEN. Labels app, bug, computer-use, windows-os.
Env: Win11 Home 25H2 build 26200.8457, Codex 26.527.31326; monitors not stated. Later: Win10 (oleginvoke); build 26300.9974 + Codex 26.1111.9664.0 (Nov 19) after "launched app did not expose a targetable window".
Reported: system cursor invisible after session; restart Codex no help, reboot fixes. Comment (RyanCraighead): SystemParametersInfoW(SPI_SETCURSORS) restores; suspects teardown skips restoration. Others: after "window capture timed out"; accessibility pointer color toggle workaround (second-hand).
Maintainer: none. Related: #21303 (hide/dim cursor overlay), #19305 (Windows support).
Label: REPORTED BUG.

## 31108 - "Computer Use screenshot capture fails on Windows 10 with SetIsBorderRequired failed"
Opened 2026-07-04 (ysy975-ai). CLOSED 2026-08-06 as duplicate of #25178 by etraut-openai (no written comment).
Env: OpenAI.Codex 26.623.13972.0, plugin 26.623.101652, Win10 Pro 22H2 build 19045.6466, ko-KR; monitors not listed. Apps Obsidian, Notepad.
Reported: capture fails 0x80004002 (SetIsBorderRequired); discovery/targeting ok. Comment ESKehler (Aug 4): another Win10 box, 4 displays incl DisplayLink, screenshot coords vs mouse positions mismatch, suspects DPI/transform; links #35446 (FrameArrived deadlock even after skipping border call). Rmutt2005 reproduces on 26.730.7989.0.
Related: #25178 (original), #35446. Note: the coordinate-mismatch claim is a single commenter's report.
Label: REPORTED BUG (closed as duplicate); coordinate mismatch = UNVERIFIED (one commenter).

## 49383 - "Windows Computer Use screenshot capture fails with FrameArrived timeout and E_INVALIDARG"
Opened 2026-09-29 (hiisuke0721-wq). OPEN. Labels app, bug, computer-use, windows-os.
Env: Codex App 26.928.20755 (Build 12246), Plus, Windows; Unity 2022.3.22f1 and Notepad; monitors not stated. Most commenters Win10 22H2 (19045.x), Sky 0.7.5-0.7.24; some VM; one 125% scaling.
Reported: "FrameArrived timed out"/"window capture timed out"; IGraphicsCaptureItemInterop.CreateForWindow E_INVALIDARG; "Cannot attach appshot". Community analysis: frame callback blocks on SoftwareBitmap readback (unconfirmed by OpenAI). dayowe: fixed in app 26.1117.31558 / Sky 0.7.24 (user claim, unverified); Estrellitogao confirms on Sky 0.7.24.
Maintainer: none. Related: #59303; community.openai.com thread.
Label: REPORTED BUG.

## Docs
- Computer use: https://developers.openai.com/codex/app/computer-use (308 -> https://learn.chatgpt.com/docs/computer-use). macOS and Windows "In supported regions"; "On Windows, Computer Use runs on the active desktop." May move pointer, type, take foreground. VM or unlocked device for unattended. Windows approvals saved in $CODEX_HOME/config.toml [computer_use.windows]. Locked use macOS only. Cannot automate terminal apps or ChatGPT itself; cannot approve admin/security prompts.
- MCP: https://developers.openai.com/codex/mcp (308 -> https://learn.chatgpt.com/docs/extend/mcp?surface=cli)
  Config: ~/.codex/config.toml; project .codex/config.toml (trusted projects only).
```toml
[mcp_servers.context7]
command = "npx"
args = ["-y", "@upstash/context7-mcp"]
env_vars = ["LOCAL_TOKEN"]

[mcp_servers.context7.env]
MY_ENV_VAR = "MY_ENV_VALUE"
```
```bash
codex mcp add <server-name> --env VAR1=VALUE1 --env VAR2=VALUE2 -- <stdio server-command>
```
Caveat: docs pages read via summarizing fetch tool; snippets could be paraphrased. Search snippet: https://developers.openai.com/codex/app/computer-use
