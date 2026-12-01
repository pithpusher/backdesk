# backdesk: Let an AI Agent Use Windows Apps With Its Own Mouse and Keyboard

backdesk is a local Windows worker. An MCP client such as Codex or Claude Code uses it to operate desktop apps on your own desktop with a virtual mouse and keyboard, while you keep using yours. Agent windows glow green and a green pointer shows each agent click. A session can also run its apps on a separate hidden desktop instead. It is version 0.2.1, a prerelease, and Apache-2.0 licensed. Install it with one PowerShell line: see [install](install.html).

**Status.** All results on this site come from one Windows 11 Home machine. The MCP protocol was exercised with the official MCP C# SDK client. The same flow from the real Codex CLI and the real Claude Code client has not been run yet. See [limitations](limitations.html).

## Who It Is For

- People who want an agent to work in a desktop app while they keep using the PC.
- Windows 11 Home users. Remote Desktop hosting, Windows Sandbox and the Hyper-V role are not available there ([details](windows-home.html)).
- Developers who want a local, inspectable worker with receipts for every action.

It is not a security sandbox, and it does not work for every app. Read [permissions and privacy](permissions-privacy.html) and [limitations](limitations.html) first.

## Quick Start

This is the path that was run on the test machine.

1. Check the machine. This sends no input to your desktop.

```
backdesk doctor
```

2. Connect an MCP client. For Codex see [Codex setup](codex-setup.html). For Claude see [Claude setup](claude-setup.html). The server command is `backdesk mcp`.
3. Start a session. The agent (or you, from the CLI) calls `session_start` with the apps it may launch, using full paths. See the [API page](api.html).
4. Run a workflow. [Examples](examples.html) shows a form workflow with real output.
5. Stop the session with `session_stop`. This kills the session's processes and closes its desktop.

## Compatibility

Only the first two rows have been tested. Everything else is untested or not built.

| Configuration | Status |
|---|---|
| Windows 11 Home 26H2 build 26300, visible desktop (default) | verified (see [benchmarks](benchmarks.html)) |
| Windows 11 Home 26H2 build 26300, hidden desktop | verified (see [benchmarks](benchmarks.html)) |
| Windows 11 Pro, Enterprise, Education; Windows 10; Server | untested |
| ARM64 | untested |
| Mixed-DPI monitors, monitors at negative coordinates | untested |
| VM or second-machine worker | not built |
| RDP child-session backend | not built (Windows Home cannot host Remote Desktop) |
| macOS, Linux | not built; the core interfaces are OS-neutral |

## Read Next

- [Install](install.html) and [limitations](limitations.html)
- [Recovery and troubleshooting](recovery.html)
- [Isolation options](isolation-options.html)
- [Compare with other projects](compare.html)
- [Roadmap](roadmap.html) (nothing on it is built)
