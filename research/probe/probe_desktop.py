"""Research probe (no SendInput, nothing sent to the host desktop).

Question: on this Windows build, can a process on a hidden Win32 desktop
(CreateDesktop) be enumerated, captured and driven with posted messages,
while the host foreground window and cursor stay untouched?
"""
import ctypes, ctypes.wintypes as w, json, os, sys, threading, time

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "fixture_state.json")
u = ctypes.WinDLL("user32", use_last_error=True)
k = ctypes.WinDLL("kernel32", use_last_error=True)
g = ctypes.WinDLL("gdi32", use_last_error=True)
H, P = ctypes.c_void_p, ctypes.POINTER


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [("cb", w.DWORD), ("lpReserved", w.LPWSTR), ("lpDesktop", w.LPWSTR), ("lpTitle", w.LPWSTR)] + \
               [(n, w.DWORD) for n in ("dwX", "dwY", "dwXSize", "dwYSize", "dwXCountChars", "dwYCountChars",
                                       "dwFillAttribute", "dwFlags")] + \
               [("wShowWindow", w.WORD), ("cbReserved2", w.WORD), ("lpReserved2", H),
                ("hStdInput", H), ("hStdOutput", H), ("hStdError", H)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [("hProcess", H), ("hThread", H), ("dwProcessId", w.DWORD), ("dwThreadId", w.DWORD)]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", w.DWORD), ("biWidth", w.LONG), ("biHeight", w.LONG), ("biPlanes", w.WORD),
                ("biBitCount", w.WORD), ("biCompression", w.DWORD), ("biSizeImage", w.DWORD),
                ("biXPelsPerMeter", w.LONG), ("biYPelsPerMeter", w.LONG), ("biClrUsed", w.DWORD),
                ("biClrImportant", w.DWORD)]


ENUMPROC = ctypes.WINFUNCTYPE(w.BOOL, H, w.LPARAM)
for fn, res, args in [
    (u.CreateDesktopW, H, [w.LPCWSTR, w.LPCWSTR, H, w.DWORD, w.DWORD, H]),
    (u.CloseDesktop, w.BOOL, [H]), (u.SetThreadDesktop, w.BOOL, [H]),
    (u.EnumDesktopWindows, w.BOOL, [H, ENUMPROC, w.LPARAM]),
    (u.GetWindowTextW, ctypes.c_int, [H, w.LPWSTR, ctypes.c_int]),
    (u.GetClassNameW, ctypes.c_int, [H, w.LPWSTR, ctypes.c_int]),
    (u.IsWindowVisible, w.BOOL, [H]), (u.GetAncestor, H, [H, w.UINT]),
    (u.GetWindowRect, w.BOOL, [H, P(w.RECT)]), (u.GetDC, H, [H]), (u.ReleaseDC, ctypes.c_int, [H, H]),
    (u.PrintWindow, w.BOOL, [H, H, w.UINT]), (u.PostMessageW, w.BOOL, [H, w.UINT, w.WPARAM, w.LPARAM]),
    (u.GetForegroundWindow, H, []), (u.GetCursorPos, w.BOOL, [P(w.POINT)]),
    (g.CreateCompatibleDC, H, [H]), (g.CreateCompatibleBitmap, H, [H, ctypes.c_int, ctypes.c_int]),
    (g.SelectObject, H, [H, H]), (g.DeleteObject, w.BOOL, [H]), (g.DeleteDC, w.BOOL, [H]),
    (g.GetDIBits, ctypes.c_int, [H, H, w.UINT, w.UINT, H, H, w.UINT]),
    (k.CreateProcessW, w.BOOL, [w.LPCWSTR, w.LPWSTR, H, H, w.BOOL, w.DWORD, H, w.LPCWSTR, H, H]),
    (k.TerminateProcess, w.BOOL, [H, w.UINT]), (k.CloseHandle, w.BOOL, [H]),
]:
    fn.restype, fn.argtypes = res, args

DESK = "bgcu_probe_%d" % os.getpid()
result = {"desktop": DESK}


def host_state():
    pt = w.POINT()
    u.GetCursorPos(ctypes.byref(pt))
    return {"foreground_hwnd": u.GetForegroundWindow(), "cursor": [pt.x, pt.y]}


def spawn(cmdline):
    si, pi = STARTUPINFOW(), PROCESS_INFORMATION()
    si.cb, si.lpDesktop = ctypes.sizeof(si), "WinSta0\\" + DESK
    buf = ctypes.create_unicode_buffer(cmdline)
    if not k.CreateProcessW(None, buf, None, None, False, 0, None, None, ctypes.byref(si), ctypes.byref(pi)):
        raise ctypes.WinError(ctypes.get_last_error())
    return pi


def windows(hdesk):
    found = []

    def cb(hwnd, _):
        t, c = ctypes.create_unicode_buffer(256), ctypes.create_unicode_buffer(256)
        u.GetWindowTextW(hwnd, t, 256), u.GetClassNameW(hwnd, c, 256)
        if u.IsWindowVisible(hwnd):
            found.append({"hwnd": hwnd, "title": t.value, "class": c.value})
        return True

    u.EnumDesktopWindows(hdesk, ENUMPROC(cb), 0)
    return found


def capture(hwnd):
    r = w.RECT()
    u.GetWindowRect(hwnd, ctypes.byref(r))
    wd, ht = r.right - r.left, r.bottom - r.top
    if wd <= 0 or ht <= 0:
        return {"error": "empty rect"}
    screen = u.GetDC(None)
    mem, bmp = g.CreateCompatibleDC(screen), g.CreateCompatibleBitmap(screen, wd, ht)
    g.SelectObject(mem, bmp)
    ok = u.PrintWindow(hwnd, mem, 2)  # PW_RENDERFULLCONTENT
    bmi = BITMAPINFOHEADER(40, wd, -ht, 1, 32, 0, 0, 0, 0, 0, 0)
    buf = (ctypes.c_ubyte * (wd * ht * 4))()
    g.GetDIBits(mem, bmp, 0, ht, buf, ctypes.byref(bmi), 0)
    raw = bytes(buf)
    px = [raw[i:i + 3] for i in range(0, len(raw), 4 * 7)]
    g.DeleteObject(bmp), g.DeleteDC(mem), u.ReleaseDC(None, screen)
    return {"printwindow_ok": bool(ok), "size": [wd, ht], "rect": [r.left, r.top],
            "nonblack_fraction": round(sum(p != b"\0\0\0" for p in px) / len(px), 3),
            "distinct_colors_sampled": len(set(px))}


def worker(hdesk):
    try:
        if not u.SetThreadDesktop(hdesk):
            raise ctypes.WinError(ctypes.get_last_error())
        for _ in range(100):
            if os.path.exists(OUT):
                break
            time.sleep(0.1)
        st = json.load(open(OUT, encoding="utf-8"))
        result["windows_after_fixture"] = windows(hdesk)
        text = "héllo 日本"
        for ch in text:
            u.PostMessageW(st["entry_hwnd"], 0x0102, ord(ch), 0)  # WM_CHAR
        b = st["button_hwnd"]
        for msg, wp in ((0x0200, 0), (0x0201, 1), (0x0202, 0)):  # move, lbuttondown, lbuttonup
            u.PostMessageW(b, msg, wp, (8 << 16) | 8)
        time.sleep(1.0)
        st = json.load(open(OUT, encoding="utf-8"))
        result["posted_text"], result["fixture_text"] = text, st["text"]
        result["text_match"], result["fixture_clicked"] = st["text"] == text, st["clicked"]
        result["capture_fixture"] = capture(u.GetAncestor(st["entry_hwnd"], 2))
        result["charmap_pi"] = spawn("charmap.exe")
        time.sleep(2.5)
        wins = windows(hdesk)
        result["windows_after_charmap"] = wins
        cm = [x for x in wins if "Character Map" in x["title"]]
        result["capture_charmap"] = capture(cm[0]["hwnd"]) if cm else {"error": "charmap window not on probe desktop"}
    except Exception as e:  # report, never hide
        result["error"] = repr(e)


if os.path.exists(OUT):
    os.remove(OUT)
result["host_before"] = host_state()
hdesk = u.CreateDesktopW(DESK, None, None, 0, 0x10000000, None)  # GENERIC_ALL
if not hdesk:
    raise ctypes.WinError(ctypes.get_last_error())
procs = []
try:
    procs.append(spawn('"%s" "%s" "%s"' % (sys.executable, os.path.join(HERE, "fixture_tk.py"), OUT)))
    t = threading.Thread(target=worker, args=(hdesk,))
    t.start(), t.join(40)
    if isinstance(result.get("charmap_pi"), PROCESS_INFORMATION):
        procs.append(result.pop("charmap_pi"))
finally:
    for pi in procs:
        k.TerminateProcess(pi.hProcess, 0), k.CloseHandle(pi.hProcess), k.CloseHandle(pi.hThread)
    time.sleep(0.3)
    result["desktop_closed"] = bool(u.CloseDesktop(hdesk))
result["host_after"] = host_state()
result["host_foreground_unchanged"] = result["host_before"]["foreground_hwnd"] == result["host_after"]["foreground_hwnd"]
print(json.dumps(result, indent=1, ensure_ascii=False))
