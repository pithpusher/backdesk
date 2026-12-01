# Use Codex with a background Windows desktop over MCP

Register backdesk as a stdio MCP server in the Codex config, then Codex can call backdesk's operations. The MCP protocol was verified with the official MCP C# SDK client. A run with the real Codex CLI is pending, so this page is setup only and has no Codex transcript.

## Why use it

Codex's own computer use on Windows works on the active desktop, according to the OpenAI documentation: "On Windows, Computer Use runs on the active desktop." It may move the pointer, type and bring a window to the foreground. Source: [Codex computer use](https://developers.openai.com/codex/app/computer-use). backdesk runs apps on a separate hidden desktop and does not touch your pointer or foreground window. See [isolation options](isolation-options.html).

## Configure

Codex reads `~/.codex/config.toml`, or a project `.codex/config.toml` in a trusted project. Source: [Codex MCP](https://developers.openai.com/codex/mcp). Add:

```
[mcp_servers.backdesk]
command = '<path-to>\backdesk.exe'
args = ["mcp"]
```

Or from a terminal:

```
codex mcp add backdesk -- <path-to>\backdesk.exe mcp
```

`<path-to>` is the folder where you put `backdesk.exe` ([install](install.html)). A copy of the config is in `examples/codex/config.toml`.

## Check it

1. Run `backdesk doctor` first.
2. Start Codex and list its MCP servers. `backdesk` should be listed.
3. Ask for a small task in an app you allowed, for example the fixture form on the [examples page](examples.html).

Steps 2 and 3 have not been run with the real Codex CLI. The attempt on the test machine was blocked by client-side setup: Codex CLI 0.118.0 could not parse the global config there.

## What the agent must do

The agent calls `session_start` with `allowedApps` as full paths, takes a lease with `lease_acquire`, launches the app with `app_launch`, then uses `observe`, `click`, `type_text`, `key` and the other operations. Anything not listed in the session spec is denied. See the [API page](api.html) and [permissions and privacy](permissions-privacy.html).

## Related

[Claude setup](claude-setup.html), [recovery](recovery.html), [limitations](limitations.html).
