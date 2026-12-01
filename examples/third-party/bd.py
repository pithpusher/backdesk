"""Tiny client for `backdesk call --hold`: one daemon connection, so leases persist across calls.

Usage: from bd import Backdesk; b = Backdesk(exe); b.call("doctor")
"""
import base64
import json
import subprocess


class BackdeskError(Exception):
    def __init__(self, error: dict):
        super().__init__(f"{error.get('code')}: {error.get('message')}")
        self.error = error


class Backdesk:
    def __init__(self, exe: str):
        self.p = subprocess.Popen([exe, "call", "--hold"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  text=True, encoding="utf-8")
        self.n = 0

    def call(self, op: str, **args) -> dict:
        self.n += 1
        self.p.stdin.write(json.dumps({"id": str(self.n), "op": op, "args": args}) + "\n")
        self.p.stdin.flush()
        reply = json.loads(self.p.stdout.readline())
        if not reply.get("ok"):
            raise BackdeskError(reply.get("error", reply))
        return reply["result"]

    def save_image(self, observation: dict, path: str) -> None:
        with open(path, "wb") as f:
            f.write(base64.b64decode(observation["image"]["pngBase64"]))

    def close(self) -> None:
        self.p.stdin.close()
        self.p.wait(10)
