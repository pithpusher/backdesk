# backdesk roadmap: planned features that are not built

These are ideas for after the first verified release. **None of them is built.** They are listed with the benefit, what must exist first, and the test that would show each one works. Order is not a promise, and none has a date.

| Feature | User benefit | Prerequisites | Test | Status |
|---|---|---|---|---|
| Portable job manifests | Describe a workflow once in a file and run it on another machine. | A stable manifest schema; the operation set on the [API page](api.html) kept compatible. | The same manifest runs the fixture workflow on two machines with the same final file. | not built |
| Resumable workflows | Continue after a crash without repeating steps. | Job manifests; a decision for `interrupted_ambiguous` actions, which are never replayed today. | Kill the daemon mid-workflow; the resumed run finishes and no action runs twice. | not built |
| Opt-in recording and replay | Keep a record of a run for review or reuse. | A storage design that keeps the [privacy defaults](permissions-privacy.html) (nothing stored unless the user turns it on). | With recording off, nothing is written. With it on, a replay reproduces the receipts. | not built |
| Visual target inspector | See which control a `nodeId` or coordinate refers to. | The viewer, whose takeover is still experimental. | The inspector highlights the target the receipt reports, on the fixture form. | not built |
| Reviewed workflow templates | Start from a workflow someone checked. | Job manifests; a review process and a compatibility record per app and version. | Each template has a passing desktop-suite run with the OS build and app version recorded. | not built |
| Local accessibility and OCR fallback | Find controls in apps whose tree is missing, such as LibreOffice's custom dialogs. | A local OCR component with a license that fits; a rule that nothing leaves the machine. | The LibreOffice "Non-standard file format" dialog is confirmed without a coordinate click. | not built |
| Optional authenticated remote workers | Run a worker on another PC. | Authentication, encryption and a threat model. Today only a local pipe is used and remote clients are denied. | A remote call without credentials is refused; with credentials the fixture workflow passes. | not built |
| VM worker | Stronger isolation than a hidden desktop. | A guest OS, a way to run input and capture inside it; on Windows Home the hypervisor options are not confirmed ([Windows Home](windows-home.html)). | The doctor and desktop suite pass inside the guest. | not built |
| RDP child-session backend | Real input inside an isolated session on editions that can host it. | Pro or higher (Home cannot host Remote Desktop); other projects report that enabling child sessions needs a one-time elevation ([Microsoft docs](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions)). | The desktop suite passes on a Pro machine with real input, and your cursor and foreground stay unchanged. | not built |

## Rules for moving an item to "built"

- It needs a passing desktop-suite run with the OS build and app version written down (the two test tiers are described in CONTRIBUTING.md in the repository).
- The [limitations](limitations.html) and [compare](compare.html) pages change in the same commit.

## Related

[Isolation options](isolation-options.html), [release process](release-process.html).
