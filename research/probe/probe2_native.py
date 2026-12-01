"""Research probe 2: native controls on a hidden desktop (Character Map).

A. posted click on a native button      B. posted double-click on a custom grid (coordinates)
C. UI Automation from a helper process on the same desktop
D. SendInput return code from a thread on the hidden desktop (zero-distance mouse move, no effect anywhere)
"""
import ctypes, ctypes.wintypes as w, json, os, threading, time

HERE = os.path.dirname(os.path.abspath(__file__))
UIA_OUT = os.path.join(HERE, "uia_state.json")
u = ctypes.WinDLL("user32", use_last_error=True)
k = ctypes.WinDLL("kernel32", use_last_error=True)
H, P = ctypes.c_void_p, ctypes.POINTER


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [("cb", w.DWORD), ("lpReserved", w.LPWSTR), ("lpDesktop", w.LPWSTR), ("lpTitle", w.LPWSTR)] + \
               [(n, w.DWORD) for n in ("dwX", "dwY", "dwXSize", "dwYSize", "dwXCountChars", "dwYCountChars",
                                       "dwFillAttribute", "dwFlags")] + \
               [("wShowWindow", w.WORD), ("cbReserved2", w.WORD), ("lpReserved2", H),
                ("hStdInput", H), ("hStdOutput", H), ("hStdError", H)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [("hProcess", H), ("hThread", H), ("dwProcessId", w.DWORD), ("dwThreadId", w.DWORD)]


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [("dx", w.LONG), ("dy", w.LONG), ("mouseData", w.DWORD), ("dwFlags", w.DWORD),
                ("time", w.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


class INPUT(ctypes.Structure):
    _fields_ = [("type", w.DWORD), ("mi", MOUSEINPUT)]


ENUMPROC = ctypes.WINFUNCTYPE(w.BOOL, H, w.LPARAM)
for fn, res, args in [
    (u.CreateDesktopW, H, [w.LPCWSTR, w.LPCWSTR, H, w.DWORD, w.DWORD, H]),
    (u.CloseDesktop, w.BOOL, [H]), (u.SetThreadDesktop, w.BOOL, [H]),
    (u.EnumDesktopWindows, w.BOOL, [H, ENUMPROC, w.LPARAM]), (u.EnumChildWindows, w.BOOL, [H, ENUMPROC, w.LPARAM]),
    (u.GetWindowTextW, ctypes.c_int, [H, w.LPWSTR, ctypes.c_int]),
    (u.GetClassNameW, ctypes.c_int, [H, w.LPWSTR, ctypes.c_int]),
    (u.GetClientRect, w.BOOL, [H, P(w.RECT)]),
    (u.PostMessageW, w.BOOL, [H, w.UINT, w.WPARAM, w.LPARAM]),
    (u.SendMessageW, ctypes.c_ssize_t, [H, w.UINT, w.WPARAM, H]),
    (u.SendInput, w.UINT, [w.UINT, H, ctypes.c_int]),
    (u.GetForegroundWindow, H, []),
    (k.CreateProcessW, w.BOOL, [w.LPCWSTR, w.LPWSTR, H, H, w.BOOL, w.DWORD, H, w.LPCWSTR, H, H]),
    (k.TerminateProcess, w.BOOL, [H, w.UINT]), (k.CloseHandle, w.BOOL, [H]),
]:
    fn.restype, fn.argtypes = res, args

DESK = "bgcu_probe2_%d" % os.getpid()
result = {}


def spawn(cmdline):
    si, pi = STARTUPINFOW(), PROCESS_INFORMATION()
    si.cb, si.lpDesktop = ctypes.sizeof(si), "WinSta0\\" + DESK
    if not k.CreateProcessW(None, ctypes.create_unicode_buffer(cmdline), None, None, False, 0, None, None,
                            ctypes.byref(si), ctypes.byref(pi)):
        raise ctypes.WinError(ctypes.get_last_error())
    return pi


def enum(fn, target):
    found = []

    def cb(hwnd, _):
        t, c = ctypes.create_unicode_buffer(256), ctypes.create_unicode_buffer(256)
        u.GetWindowTextW(hwnd, t, 256), u.GetClassNameW(hwnd, c, 256)
        found.append({"hwnd": hwnd, "text": t.value, "class": c.value})
        return True

    fn(target, ENUMPROC(cb), 0)
    return found


def get_text(hwnd):
    buf = ctypes.create_unicode_buffer(512)
    u.SendMessageW(hwnd, 0x000D, 512, ctypes.cast(buf, H))  # WM_GETTEXT
    return buf.value


def post_click(hwnd, x, y, double=False):
    lp = (y << 16) | x
    seq = [(0x0200, 0), (0x0201, 1), (0x0202, 0)] + ([(0x0203, 1), (0x0202, 0)] if double else [])
    for msg, wp in seq:
        u.PostMessageW(hwnd, msg, wp, lp)
    time.sleep(0.6)


def worker(hdesk):
    try:
        if not u.SetThreadDesktop(hdesk):
            raise ctypes.WinError(ctypes.get_last_error())
        time.sleep(2.5)
        top = [x for x in enum(u.EnumDesktopWindows, hdesk) if x["text"] == "Character Map"]
        if not top:
            raise RuntimeError("Character Map not on probe desktop")
        kids = enum(u.EnumChildWindows, top[0]["hwnd"])
        result["children"] = [{"text": c["text"], "class": c["class"]} for c in kids]
        edit = next(c for c in kids if "EDIT" in c["class"].upper())
        select = next(c for c in kids if c["text"].replace("&", "") == "Select")
        grid = next((c for c in kids if "GRID" in c["class"].upper()), None)
        result["edit_start"] = get_text(edit["hwnd"])
        post_click(select["hwnd"], 8, 8)
        result["A_edit_after_posted_button_click"] = get_text(edit["hwnd"])
        if grid:
            r = w.RECT()
            u.GetClientRect(grid["hwnd"], ctypes.byref(r))
            result["grid_client"] = [r.right, r.bottom]
            post_click(grid["hwnd"], int(r.right * 3.5 / 20), int(r.bottom * 0.5 / 10), double=True)  # 4th cell, row 1
            result["B_edit_after_posted_grid_dblclick"] = get_text(edit["hwnd"])
        ps = spawn('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%s" "%s"'
                   % (os.path.join(HERE, "uia_helper.ps1"), UIA_OUT))
        procs.append(ps)
        for _ in range(200):
            if os.path.exists(UIA_OUT):
                break
            time.sleep(0.1)
        time.sleep(0.5)
        result["C_uia"] = json.load(open(UIA_OUT, encoding="utf-8-sig")) if os.path.exists(UIA_OUT) else "no output"
        result["C_edit_after_uia_invoke"] = get_text(edit["hwnd"])
        inp = INPUT(0, MOUSEINPUT(0, 0, 0, 0x0001, 0, 0))  # MOUSEEVENTF_MOVE by (0,0)
        ctypes.set_last_error(0)
        sent = u.SendInput(1, ctypes.byref(inp), ctypes.sizeof(INPUT))
        result["D_sendinput_from_hidden_desktop"] = {"events_accepted": sent, "last_error": ctypes.get_last_error()}
    except Exception as e:
        result["error"] = repr(e)


if os.path.exists(UIA_OUT):
    os.remove(UIA_OUT)
fg_before = u.GetForegroundWindow()
hdesk = u.CreateDesktopW(DESK, None, None, 0, 0x10000000, None)
if not hdesk:
    raise ctypes.WinError(ctypes.get_last_error())
procs = []
try:
    procs.append(spawn("charmap.exe"))
    t = threading.Thread(target=worker, args=(hdesk,))
    t.start(), t.join(60)
finally:
    for pi in procs:
        k.TerminateProcess(pi.hProcess, 0), k.CloseHandle(pi.hProcess), k.CloseHandle(pi.hThread)
    time.sleep(0.3)
    result["desktop_closed"] = bool(u.CloseDesktop(hdesk))
result["host_foreground_unchanged"] = fg_before == u.GetForegroundWindow()
print(json.dumps(result, indent=1, ensure_ascii=False))
