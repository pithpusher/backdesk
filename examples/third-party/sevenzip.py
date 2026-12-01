"""Third-party check: 7-Zip File Manager on the agent desktop.

1. F7 -> "Create Folder" dialog -> type a name -> Enter  => folder exists on disk
2. select a.txt -> toolbar "Add" -> "Add to Archive" dialog -> Enter => archive exists on disk

Usage: python sevenzip.py <backdesk.exe> <7zFM.exe> <work-folder containing a.txt>
Exit code 0 only if both artifacts exist. Prints one JSON line with what happened.
"""
import json
import os
import sys
import time

from bd import Backdesk, BackdeskError


def main(exe: str, fm: str, work: str) -> int:
    b = Backdesk(exe)
    out = {"app": "7-Zip File Manager", "steps": []}
    sid = b.call("session_start", allowedApps=[fm], readableFolders=[work], writableFolders=[work])["sessionId"]
    try:
        lease = b.call("lease_acquire", sessionId=sid, agentId="example-7zip")["leaseId"]
        win = b.call("app_launch", sessionId=sid, leaseId=lease, path=fm, args=[work])["window"]["hwnd"]

        def act(op, hwnd, **kw):
            obs = b.call("observe", sessionId=sid, hwnd=hwnd, includeImage=False)["observation"]["observationId"]
            r = b.call(op, sessionId=sid, leaseId=lease, hwnd=hwnd, observationId=obs, **kw)
            out["steps"].append({"op": op, "route": r.get("route"), "frameChanged": r.get("observed", {}).get("frameChanged")})
            return r

        def dialog(title_regex):
            b.call("wait_for", sessionId=sid, condition={"type": "window_exists", "titleRegex": title_regex}, timeoutMs=5000)
            wins = b.call("window_list", sessionId=sid)["windows"]
            return next(w["hwnd"] for w in wins if w["isDialog"])

        # 1. new folder
        act("key", win, key="F7")
        dlg = dialog("Create Folder")
        act("type_text", dlg, text="made-by-agent")
        act("key", dlg, key="Enter")
        time.sleep(0.5)
        out["folder_created"] = os.path.isdir(os.path.join(work, "made-by-agent"))

        # 2. archive a.txt: type the file name to select it in the list, then Add
        act("type_text", win, text="a.txt")
        tree = b.call("observe", sessionId=sid, hwnd=win, includeImage=False, includeTree=True)["tree"]
        add = next(n for n in tree if n["role"] == "Button" and n["name"] == "Add")
        x, y = add["bounds"]["x"] + add["bounds"]["width"] // 2, add["bounds"]["y"] + add["bounds"]["height"] // 2
        act("click", win, x=x, y=y)
        dlg = dialog("Add to Archive")
        act("key", dlg, key="Enter")
        b.call("lease_release", sessionId=sid, leaseId=lease)  # compression runs without input held
        deadline = time.time() + 10
        archives = []
        while time.time() < deadline and not archives:
            archives = [f for f in os.listdir(work) if f.lower().endswith((".7z", ".zip"))]
            time.sleep(0.2)
        out["archive_created"] = archives
    except (BackdeskError, StopIteration) as e:
        out["error"] = repr(e)
    finally:
        b.call("session_stop", sessionId=sid)
        b.close()
    print(json.dumps(out))
    return 0 if out.get("folder_created") and out.get("archive_created") else 1


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:4]))
