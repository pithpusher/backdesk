# What Works on Windows 11 Home, and Why Other Isolation Methods Do Not

On Windows 11 Home, backdesk uses a hidden Win32 desktop. It needs no administrator rights and no Home-blocked feature. Other isolation methods depend on Remote Desktop hosting, Windows Sandbox or the Hyper-V role, and Microsoft documents that Home does not have them.

## What Was Tested

backdesk's hidden-desktop backend passed its unit and desktop tests on Windows 11 Home 26H2, build 10.0.26300.9974, an Insider-channel build. Creating the desktop and starting processes on it worked without administrator rights. Results are on the [benchmarks page](benchmarks.html). No other Windows edition was tested.

## Why Other Methods Are Not an Option on Home

| Method | Home status | Source |
|---|---|---|
| Hosting Remote Desktop (needed for an RDP child session) | Home cannot host incoming connections. The remote PC must be Pro. | [Microsoft support: how to use Remote Desktop](https://support.microsoft.com/en-us/windows/how-to-use-remote-desktop-5fe128d5-8fb1-7a23-3b8a-41e636865e8c) |
| Windows Sandbox | "Currently not supported on Windows Home edition." | [Windows Sandbox overview](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/) |
| Hyper-V role | Cannot be installed on Windows 11 Home. | [Install Hyper-V](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/get-started/install-hyper-v) |

Child sessions are a loopback Remote Desktop session tied to your existing session. The child-session page lists no edition table, so Home support for them is not documented. Because creating one goes through the Remote Desktop path that Home lacks, backdesk treats it as not available. That last step is an inference. Source: [Child sessions](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions).

A third-party hypervisor such as QEMU with the Windows Hypervisor Platform may be possible on Home. QEMU documents that it needs the Windows Hypervisor Platform feature ([QEMU WHPX](https://www.qemu.org/docs/master/system/whpx.html)). Whether Home offers that feature is not stated in the Microsoft pages that were read. It was not tested. backdesk does not build a VM worker today ([roadmap](roadmap.html)).

## How the Hidden Desktop Works

`CreateDesktop` creates a desktop in your window station. Window messages only reach windows on the same desktop, and only one desktop of the interactive window station is the input desktop, the one you see and type into. Sources: [Desktops](https://learn.microsoft.com/en-us/windows/win32/winstation/desktops) and [CreateDesktop](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-createdesktopw).

backdesk starts the app on its own desktop and posts window messages and control calls to it. On the test machine `SendInput` from a thread on that desktop returned 0 with error 5, so there is no route from the hidden desktop to your input. backdesk's own code imports none of `SendInput`, `mouse_event`, `keybd_event` or `SetCursorPos` (the doctor checks this). The cost is that some apps do not respond to posted input. See [limitations](limitations.html).

## Related

[Isolation options](isolation-options.html), [install](install.html), [permissions and privacy](permissions-privacy.html).
