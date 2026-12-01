# backdesk

backdesk is a local Windows worker that lets an MCP client such as Codex or Claude Code operate desktop apps on a separate hidden Win32 desktop. You keep your own keyboard, mouse and monitors while it works.

**Status: version 0.1.0, unreleased.** Everything here was tested on one Windows 11 Home machine (26H2, build 10.0.26300.9974). The MCP protocol was exercised with the official MCP C# SDK client and with Codex CLI 0.172.0. Runs from the real Claude clients are pending.

## Quick start

1. Build the exe (`powershell -File scripts/package.ps1`; needs the .NET SDK, 10.0.303 was used) and check the machine:

```
<path-to>\backdesk.exe doctor
```

On the test machine every check passed and the report said `"supported": "verified"`.

2. Connect an MCP client. The server command is `backdesk mcp`.
   - Codex: `codex mcp add backdesk -- <path-to>\backdesk.exe mcp`
   - Claude Code: `claude mcp add --transport stdio backdesk -- <path-to>\backdesk.exe mcp`
   - Claude Desktop: add it to `claude_desktop_config.json` and restart.

   Setup details: [Codex](docs/pages/codex-setup.md), [Claude](docs/pages/claude-setup.md). The Codex setup was run with Codex CLI 0.172.0 (transcript in `bench/results/`). The Claude setups are documented but not yet run with the real clients.
3. Start a session, run a workflow, stop. The next section does this from the CLI, which is the part that was run for this README.

## Sample workflow (real output)

This is the fixture form workflow through `backdesk call --hold`, one JSON line in and one out. Output is trimmed. Paths and ids are placeholders. The fixture is a small test app in this repository; it is not shipped.

```
<path-to>\backdesk.exe call --hold
```

Start a session that may launch only the fixture, take the lease, launch the app:

```
{"id":"2","op":"session_start","args":{"allowedApps":["<path-to>\\backdesk-fixture.exe"],"readableFolders":["<work>"],"writableFolders":["<work>"]}}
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
| Windows 11 Home 26H2 build 26300, hidden-desktop backend | verified (only tested row) |
| Windows 11 Pro, Enterprise, Education; Windows 10; Server | untested |
| ARM64 | untested |
| Mixed-DPI monitors, monitors at negative coordinates | untested |
| VM or second-machine worker | not built |
| RDP child-session backend | not built (Windows Home cannot host Remote Desktop) |
| macOS, Linux | not built; the core interfaces are OS-neutral |

Third-party apps run: 7-Zip File Manager 25.01 and LibreOffice Calc 25.8.2.2 (scripts in `examples/third-party`). Nothing else has been run.

## How input works

- Input is posted window messages and Win32 or UI Automation control calls to windows on the hidden desktop. It is not hardware-level input. backdesk never calls `SendInput`, `mouse_event`, `keybd_event` or `SetCursorPos`.
- Apps that read raw input or poll physical key state (games, some Chromium, Electron and WinUI apps) may not respond. If an action cannot be delivered in the background, you get an error. It never falls back to your desktop.
- Isolation is not a security sandbox. Apps run as your Windows user with your files and network. Elevated windows cannot be driven.

## More

- Troubleshooting and error codes: [docs/pages/recovery.md](docs/pages/recovery.md)
- Limitations and untested list: [docs/pages/limitations.md](docs/pages/limitations.md)
- Permissions and privacy: [docs/pages/permissions-privacy.md](docs/pages/permissions-privacy.md)
- Benchmarks: [docs/pages/benchmarks.md](docs/pages/benchmarks.md)
- Documentation site: build with `python scripts/build-docs.py` (output in `docs/site`)
- Contributing: [CONTRIBUTING.md](CONTRIBUTING.md). Security: [SECURITY.md](SECURITY.md). Changes: [CHANGELOG.md](CHANGELOG.md).

## License

Apache-2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE).
