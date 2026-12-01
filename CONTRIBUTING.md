# Contributing

Thanks for helping. This project is small and early (0.1.0, a prerelease). Keep changes small and say what you tested.

## Build and test

You need the .NET SDK (10.0.303 was used) on Windows x64.

```
dotnet build Backdesk.sln -c Release -warnaserror
dotnet format Backdesk.sln --verify-no-changes
dotnet test Backdesk.sln -c Release --filter "Category!=Desktop&Category!=Takeover"
```

The build must have 0 warnings. Formatting follows `.editorconfig`.

## Two test tiers

1. **Unit tests** (`tests/Backdesk.Core.Tests` and the tests not marked Desktop or Takeover). They need no desktop. CI runs them on every push and pull request on a hosted Windows runner. Hosted runners are not used for the desktop suite.
2. **Desktop suite** (tests marked `Category=Desktop`, and `Category=Takeover`). They create a real hidden desktop, start the test fixture and check behavior, including that no input reaches the host. They need an interactive Windows session. CI runs them only by manual trigger, on a self-hosted runner labelled `self-hosted, windows, interactive`, and uploads `artifacts/bench`. The `Takeover` tests switch the real screen, so run them only when nobody is working on that PC.

## Compatibility claims

A claim that backdesk works on a Windows edition, build, DPI setup or app needs a passing desktop-suite run (for apps, a passing script run) with these written down in the pull request:

- the OS edition and build number (`backdesk doctor` prints them)
- the app name and version
- the command you ran and its result

Without that, the status stays "untested". The docs have a rule: "verified" means a run that is on record, nothing else. See `docs/pages/limitations.md` for the current list.

## Pull requests

- One topic per pull request. Describe what changed and how you checked it.
- Add or update a test with every behavior change. Fix the cause, not the test.
- Do not add a call to `SendInput`, `mouse_event`, `keybd_event`, `SetCursorPos`, `SwitchDesktop`, `ShowWindow` or `BlockInput` outside the takeover guard. `backdesk doctor` checks this.
- Docs are in `docs/pages`. Build them with `python scripts/build-docs.py --check`. Do not hand-edit `docs/site`.
- Keep wording plain. Do not write marketing claims. State what was run.

## Bugs and security

Use the issue templates for bugs, compatibility reports and feature requests. Report vulnerabilities as described in [SECURITY.md](SECURITY.md), not in a public issue.

By contributing you agree that your contribution is licensed under Apache-2.0, as the rest of the project.
