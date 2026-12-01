# Security policy

## Reporting a vulnerability

Report it privately through GitHub security advisories: on the repository page choose Security, then "Report a vulnerability". Do not open a public issue for a vulnerability.

The repository does not exist yet. Until it is public, this section is a placeholder: the owner will replace it with the real advisory link and a contact address before the first release.

Include what you did, what you expected, what happened, the backdesk version, and the output of `backdesk doctor` (OS build included). No timeline is promised for a reply or a fix.

## Scope

In scope:

- A way for an agent or an app to send input to the user's own desktop, read the user's clipboard, or switch the user's desktop without the human taking over.
- A way to act on a session or lease that belongs to another connection.
- A way for another Windows user or a remote machine to reach the daemon's named pipe.
- Data stored or logged beyond the documented defaults (see the permissions and privacy page).
- A way to launch an executable that the session spec did not allow.

Out of scope:

- Anything an app can do with the user's own Windows permissions. See the next section.
- Calls to human-only operations (`takeover`, `handback`, `handoff_decline`, `takeover_end`) by another local process of the same user. This is documented behavior.
- Elevated (administrator) windows. They cannot be driven.
- Apps that do not respond to posted input.
- Findings about an unreleased or modified build.

## Desktop isolation is not a sandbox

backdesk runs apps on a separate hidden desktop. The apps still run as the same Windows user, with the same files and network. `writableFolders` in the session spec is not enforced on launched apps. Do not rely on backdesk to contain untrusted software. Use a virtual machine or a separate account for that.

## Tested scope

Behavior was tested on one Windows 11 Home machine. Takeover (showing the agent desktop on the user's screen) is experimental: the real switch has only been exercised in dry-run.
