# Install backdesk and Run backdesk Doctor

backdesk 0.1.0 is not published. For now you build it or use a zip you built yourself. After install, run `backdesk doctor` to check that your machine can create a hidden desktop and capture its windows.

## Get the Program

backdesk packages as a self-contained single-file win-x64 exe. The test machine's zip is about 45 MB. No release exists yet, so build it.

Requirements: the .NET SDK (10.0.303 was used) on Windows x64.

```
powershell -File scripts/package.ps1
```

The script publishes the CLI project, zips `backdesk.exe` into `artifacts/backdesk-win-x64.zip`, and writes `artifacts/SHA256SUMS.txt`. The test fixture is never shipped. After a real release exists, check the zip against `SHA256SUMS.txt` before you run it (see [release process](release-process.html)).

Put `backdesk.exe` in a folder you control. Below, `<path-to>` stands for that folder.

## Run the Doctor

```
<path-to>\backdesk.exe doctor
```

The doctor checks the OS, that the input desktop can be read, that backdesk imports no host input API, that a hidden desktop can be created, that a window on it can be captured and is not black, and that posted text round-trips. It sends no input to your desktop. On the test machine every check passed and the report said `"supported": "verified"`.

If a check fails, read [recovery](recovery.html). When the repository is public, attach the whole output to a compatibility report issue.

## First Session From the CLI

The CLI talks to a local daemon. The daemon starts on first use. A lease belongs to one connection, so use `--hold` to keep one connection open for several calls.

```
<path-to>\backdesk.exe ops
<path-to>\backdesk.exe call --hold
```

With `--hold` you write one JSON request per line on standard input and read one JSON reply per line:

```
{"id":"1","op":"session_start","args":{"allowedApps":["<path-to>\\app.exe"]}}
```

[Examples](examples.html) has a full workflow with the actual replies. Stop the daemon with `backdesk daemon-stop`.

## Connect an Agent

- [Codex setup](codex-setup.html)
- [Claude setup](claude-setup.html)

## Related

[API reference](api.html), [permissions and privacy](permissions-privacy.html), [limitations](limitations.html).
