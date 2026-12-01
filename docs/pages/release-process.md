# backdesk Release Process: Version, Tag, Draft Release, Checksums

A release goes through six steps: bump the version, update the changelog, tag, let CI build a draft release, verify the checksums, then publish by hand. 0.1.0 was the first release, published as a prerelease on 2026-12-01.

## Before You Start

- The `main` branch passes the unit-test job in CI.
- The `desktop-suite` job has passed on a self-hosted interactive Windows runner for the commit you will tag. Record the OS build and app versions it ran on. A compatibility claim needs that run (see CONTRIBUTING.md in the repository).
- The [limitations](limitations.html) page and the README compatibility table match what was tested.

## Steps

1. **Bump the version.** Set it in the project files and in the docs footer text. Keep the number the same everywhere.
2. **Update CHANGELOG.md.** Move the "Unreleased" entries under the new version and date. List only what was done and tested.
3. **Commit and tag.** Commit the changes, then create an annotated tag named `v<version>`, for example `v0.1.0`, and push it.
4. **Let CI build a draft release.** The tag triggers the release job. It runs `scripts/package.ps1`, which publishes a self-contained single-file win-x64 exe and writes `backdesk-win-x64.zip` and `SHA256SUMS.txt`. The job attaches both to a draft GitHub release.
5. **Verify the checksums.** Download the zip and `SHA256SUMS.txt` from the draft. Compute the SHA-256 of the zip and compare it with the line in `SHA256SUMS.txt`. Unzip and check the exe's hash against its line as well.

```
Get-FileHash -Algorithm SHA256 .\backdesk-win-x64.zip
```

6. **Publish.** Review the release notes against the changelog, then publish the draft by hand. CI never publishes.

## After Publishing

- Rebuild the docs with the real `BASE_URL` (see docs/README.md) and publish the site.
- Open the next "Unreleased" section in CHANGELOG.md.

## Related

[Install](install.html), [roadmap](roadmap.html), [limitations](limitations.html).
