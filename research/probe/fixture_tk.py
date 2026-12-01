"""Throwaway fixture: a Tk window that reports what input it actually received."""
import json, sys, tkinter as tk

out = sys.argv[1]
root = tk.Tk()
root.title("bgcu-probe-fixture")
root.geometry("420x200+40+40")
state = {"clicked": 0}
entry = tk.Entry(root, width=40)
entry.pack(pady=20)
tk.Button(root, text="Click me", command=lambda: state.__setitem__("clicked", state["clicked"] + 1)).pack()
btn = root.winfo_children()[1]
entry.focus_force()


def dump():
    with open(out, "w", encoding="utf-8") as f:
        json.dump({"entry_hwnd": entry.winfo_id(), "button_hwnd": btn.winfo_id(),
                   "text": entry.get(), "clicked": state["clicked"]}, f)
    root.after(100, dump)


root.after(200, dump)
root.mainloop()
