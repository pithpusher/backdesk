# Codex CLI form demo, 2026-11-30

- Client: Codex CLI 0.172.0, `codex exec`, signed in with ChatGPT, model chosen by the user's Codex config.
- Server: `backdesk mcp` (0.1.0, commit 6a35db4 build), stdio.
- Machine: Windows 11 Home 26H2, build 10.0.26300.9974.
- Approval: the user's config has `approval_policy = "never"`; each backdesk agent tool was pre-approved with
  `mcp_servers.backdesk.tools.<tool>.approval_mode = "approve"` (see `examples/codex/config.toml`).
- Duration: 50 s wall clock, 17 backdesk tool calls, one `invalid_argument` retried by the agent.
- Verified: the fixture wrote `saved.json` during the run (timestamp checked) with the content below.

## Prompt

```
Use only the backdesk MCP tools. Goal: fill and save a form in a desktop app running on the isolated agent desktop.
1. Start a session whose allowedApps is exactly ["<path-to>\backdesk-fixture.exe"] and whose readableFolders and writableFolders are ["<work>"].
2. Acquire a lease, then launch that app with args ["form","--state","<work>\state.json","--out","<work>\saved.json"].
3. Observe the window. Type "Ada Lovelace (codex)" into the name field, type "héllo 日本" into the notes field, tick the checkbox, then click Save.
4. Release the lease, then use wait_for to confirm the file <work>\saved.json exists.
5. Stop the session. Finish with a short report: each tool you called in order, the receipt route of each input action, and anything that failed.
```

## Saved file

```
{"name":"Ada Lovelace (codex)","notes":"h\u00E9llo \u65E5\u672C","agree":true,"color":"Red","city":"","via":"button","count":1}
```

## Codex's final report (verbatim, paths replaced with placeholders)

Saved the form with `Ada Lovelace (codex)`, `héllo 日本`, and **I agree** checked. After releasing the lease, `wait_for` confirmed [saved.json](<work>/saved.json) exists. The session stopped successfully.

| Order | Backdesk tool | Result or input receipt route |
|---:|---|---|
| 1 | `session_start` | Started the isolated session |
| 2 | `lease_acquire` | Acquired the lease |
| 3 | `app_launch` | Launched the form |
| 4 | `observe` | Failed with `invalid_argument` because I passed the window object instead of its integer handle |
| 5 | `observe` | Retried with the integer handle and captured the form |
| 6 | `click` | Focused Name via `posted-message` |
| 7 | `type_text` | Entered Name via `posted-message` |
| 8 | `observe` | Verified Name |
| 9 | `click` | Focused Notes via `posted-message` |
| 10 | `type_text` | Entered Notes via `posted-message` |
| 11 | `observe` | Verified Notes |
| 12 | `click` | Ticked **I agree** via `posted-message` |
| 13 | `observe` | Verified the checkbox was checked |
| 14 | `click` | Clicked **Save** via `posted-message` |
| 15 | `lease_release` | Released the lease |
| 16 | `wait_for` | Confirmed the file exists |
| 17 | `session_stop` | Stopped the session |

## Notes

- An earlier attempt overlapped with a second run and is not counted. Before that, two attempts failed on client setup:
  every call was rejected by `approval_policy = "never"`, and once the prompt held a stray U+F02A character after `.exe`
  (CreateProcess error 2, correctly reported by backdesk as `permission_denied`).
