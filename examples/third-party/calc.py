"""Third-party check: LibreOffice Calc on the agent desktop.

Open a copied CSV, accept the import dialog, add a row by typing, save with Ctrl+S (keep CSV format),
then verify the file on disk contains the new row.

Usage: python calc.py <backdesk.exe> <scalc.exe> <work-folder containing sheet.csv>
A separate LibreOffice profile is created inside the work folder so a running LibreOffice on your
own desktop is never reused. Exit code 0 only if the saved file contains the typed row.
"""
import json
import os
import sys
import time

from bd import Backdesk, BackdeskError


def main(exe: str, calc: str, work: str) -> int:
    b = Backdesk(exe)
    out = {"app": "LibreOffice Calc", "steps": []}
    csv = os.path.join(work, "sheet.csv")
    profile = "file:///" + os.path.join(work, "profile").replace("\\", "/")
    sid = b.call("session_start", allowedApps=[calc], readableFolders=[work], writableFolders=[work])["sessionId"]
    try:
        lease = b.call("lease_acquire", sessionId=sid, agentId="example-calc")["leaseId"]
        b.call("app_launch", sessionId=sid, leaseId=lease, path=calc, waitForWindowMs=1000,
               args=["-env:UserInstallation=" + profile, "--norestore", "--nologo", csv])

        def window(title_regex, timeout_ms=60000):
            b.call("wait_for", sessionId=sid, condition={"type": "window_exists", "titleRegex": title_regex}, timeoutMs=timeout_ms)
            import re
            wins = b.call("window_list", sessionId=sid)["windows"]
            return next(w["hwnd"] for w in wins if re.search(title_regex, w["title"]))

        def act(op, hwnd, **kw):
            obs = b.call("observe", sessionId=sid, hwnd=hwnd, includeImage=False)["observation"]["observationId"]
            r = b.call(op, sessionId=sid, leaseId=lease, hwnd=hwnd, observationId=obs, **kw)
            out["steps"].append({"op": op, **{k: r[k] for k in ("route",) if k in r}})
            time.sleep(0.3)

        act("key", window("Text Import"), key="Enter")
        main_win = window("sheet.*LibreOffice Calc")
        time.sleep(1.5)
        # cursor starts at A1; go to A3 and type a row
        act("key", main_win, key="Down")
        act("key", main_win, key="Down")
        act("type_text", main_win, text="gadget")
        act("key", main_win, key="Tab")
        act("type_text", main_win, text="2")
        act("key", main_win, key="Enter")
        act("key", main_win, key="S", modifiers=["ctrl"])
        # the "Non-standard file format" dialog has no title: find the new window
        dlg, deadline = None, time.time() + 10
        while dlg is None and time.time() < deadline:
            time.sleep(0.3)
            dlg = next((w["hwnd"] for w in b.call("window_list", sessionId=sid)["windows"] if w["hwnd"] != main_win), None)
        # VCL dialog buttons are custom-drawn: click "Use Text CSV Format" by its position in the dialog frame
        box = next(w["bounds"] for w in b.call("window_list", sessionId=sid)["windows"] if w["hwnd"] == dlg)
        act("click", dlg, x=int(box["width"] * 0.815), y=int(box["height"] * 0.86))
        b.call("lease_release", sessionId=sid, leaseId=lease)
        deadline = time.time() + 10
        while time.time() < deadline and "gadget" not in open(csv, encoding="utf-8", errors="replace").read():
            time.sleep(0.3)
        out["saved_file"] = open(csv, encoding="utf-8", errors="replace").read()
    except (BackdeskError, StopIteration) as e:
        out["error"] = repr(e)
        try:
            out["windows_at_failure"] = [w["title"] for w in b.call("window_list", sessionId=sid)["windows"]]
        except BackdeskError:
            pass
    finally:
        b.call("session_stop", sessionId=sid)
        b.close()
    print(json.dumps(out))
    return 0 if "gadget,2" in out.get("saved_file", "") else 1


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:4]))
