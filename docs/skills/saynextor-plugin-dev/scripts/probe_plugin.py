#!/usr/bin/env python3
"""模拟宿主验收插件：握手 -> 角色专属检查 -> shutdown。
用法: python probe_plugin.py <exe路径> --manifest <plugin.json路径>
不联网、不开音频设备、不计费。退出码 0 通过，1 失败。
协议对齐 references/rpc.md 与宿主 PluginPeer/Rpc.cs。
"""
import argparse
import json
import re
import subprocess
import sys
import threading
import time

LIMIT = 1 << 20
MAX = 9007199254740991
ERROR_CODES = {
    "incompatible_version", "identity_mismatch", "protocol_error", "frame_too_large",
    "invalid_argument", "unsupported_method", "unsupported_capability", "invalid_state",
    "stale_session", "conflict", "busy", "timeout", "cancelled", "plugin_exited",
    "tool_disabled", "tool_not_found", "device_unavailable", "network_error",
    "auth_failed", "internal_error",
}
SCHEMA_KEYS = {"type", "properties", "required", "additionalProperties", "items",
               "enum", "title", "description", "default"}
passed = failed = 0


def check(ok, label, extra=""):
    global passed, failed
    print(("PASS " if ok else "FAIL ") + label + (f"  {extra}" if extra else ""))
    if ok:
        passed += 1
    else:
        failed += 1


def schema_valid(s, root=True):
    if not isinstance(s, dict):
        return False
    t = s.get("type")
    if t not in ("object", "array", "string", "integer", "number", "boolean", "null"):
        return False
    if root and t != "object":
        return False
    for k, v in s.items():
        if k not in SCHEMA_KEYS:
            return False
        if k in ("title", "description") and not isinstance(v, str):
            return False
        if k == "enum" and not (isinstance(v, list) and v):
            return False
        if k == "items" and not (t == "array" and schema_valid(v, False)):
            return False
        if k == "properties" and not (t == "object" and isinstance(v, dict)
                                      and all(schema_valid(x, False) for x in v.values())):
            return False
        if k == "required" and not (t == "object" and isinstance(v, list)
                                    and all(isinstance(x, str) for x in v)
                                    and len(set(v)) == len(v)):
            return False
        if k == "additionalProperties" and not (t == "object" and isinstance(v, bool)):
            return False
    return True


class Host:
    """宿主侧：h:n 递增写命令，逐帧校验插件 p:n 上行。"""

    def __init__(self, exe):
        self.proc = subprocess.Popen(
            [exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0)
        self.sent = 0
        self.received = 0
        self.seq_seen = {}
        self.frames = []
        self.lock = threading.Lock()
        self.error = None
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _fail(self, msg):
        if self.error is None:
            self.error = msg

    def _read(self):
        try:
            for raw in self.proc.stdout:
                line = raw.rstrip(b"\r\n")
                if len(line) > LIMIT:
                    return self._fail("frame_too_large")
                if not line:
                    return self._fail("empty line on stdout")
                f = json.loads(line.decode("utf-8"))
                self._validate(f)
                with self.lock:
                    self.frames.append(f)
        except Exception as e:  # noqa: BLE001
            self._fail(f"read: {e}")

    def _validate(self, f):
        kind, fid, name = f.get("kind"), f.get("id"), f.get("name")
        if not (isinstance(kind, str) and isinstance(name, str) and name):
            return self._fail("bad envelope")
        m = re.fullmatch(r"p:([1-9][0-9]*)", fid or "")
        if not m or int(m.group(1)) > MAX:
            return self._fail(f"bad plugin id {fid}")
        n = int(m.group(1))
        if n <= self.received:
            return self._fail(f"non-increasing id {fid}")
        self.received = n
        if not isinstance(f.get("payload"), dict):
            return self._fail("payload not object")
        has = lambda k: k in f  # noqa: E731
        if kind == "command":
            if has("seq") or has("replyTo") or not has("timeoutMs"):
                return self._fail("command field mismatch")
            if not (1 <= f["timeoutMs"] <= 120000):
                return self._fail("timeoutMs out of range")
        elif kind == "event":
            if has("timeoutMs") or has("replyTo") or not has("seq"):
                return self._fail("event field mismatch")
            s = f["seq"]
            if not (isinstance(s, int) and 1 <= s <= MAX):
                return self._fail("bad seq")
            if s <= self.seq_seen.get(name, 0):
                return self._fail(f"non-increasing seq for {name}")
            self.seq_seen[name] = s
        elif kind in ("result", "error"):
            if has("timeoutMs") or has("seq") or not has("replyTo"):
                return self._fail("reply field mismatch")
            if not re.fullmatch(r"h:[1-9][0-9]*", f["replyTo"]):
                return self._fail("replyTo not h:n")
            if kind == "error":
                p = f["payload"]
                if not (isinstance(p.get("code"), str) and p["code"] in ERROR_CODES
                        and isinstance(p.get("message"), str)
                        and isinstance(p.get("retryable"), bool)):
                    return self._fail("bad error payload")
        else:
            return self._fail(f"unknown kind {kind}")

    def send(self, kind, name, payload, timeout=None, session=None, seq=None, reply_to=None):
        if kind == "command":
            self.sent += 1
            f = {"kind": kind, "id": f"h:{self.sent}", "name": name,
                 "timeoutMs": timeout or 5000, "payload": payload}
            if session:
                f["sessionId"] = session
            data = (json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8")
            try:
                self.proc.stdin.write(data)
                self.proc.stdin.flush()
            except OSError as e:
                self._fail(f"pipe closed while sending {name}: {e}")
            return f["id"]
        if kind == "event":
            self.sent += 1
            self.revision = getattr(self, "revision", 1) + 1
            f = {"kind": kind, "id": f"h:{self.sent}", "name": name,
                 "seq": seq, "revision": self.revision, "payload": payload}
            if session:
                f["sessionId"] = session
            try:
                self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
                self.proc.stdin.flush()
            except OSError as e:
                self._fail(f"pipe closed while sending {name}: {e}")
        return None

    def wait(self, pred, timeout=6.0):
        end = time.time() + timeout
        while time.time() < end:
            if self.error:
                raise RuntimeError(self.error)
            with self.lock:
                for f in self.frames:
                    if pred(f):
                        return f
            if self.proc.poll() is not None:
                raise RuntimeError(f"plugin exited early ({self.proc.returncode})")
            time.sleep(0.02)
        raise TimeoutError("no matching frame")

    def reply(self, cmd, payload):
        self.sent += 1
        f = {"kind": "result", "id": f"h:{self.sent}", "name": cmd["name"],
             "replyTo": cmd["id"], "payload": payload}
        if "sessionId" in cmd:
            f["sessionId"] = cmd["sessionId"]
        try:
            self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
            self.proc.stdin.flush()
        except OSError as e:
            self._fail(f"pipe closed while replying {f['name']}: {e}")

    def call(self, name, payload, timeout=5000, session=None):
        rid = self.send("command", name, payload, timeout, session)
        return self.wait(lambda f: f.get("replyTo") == rid and f["kind"] in ("result", "error"),
                         timeout / 1000 + 3)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("--manifest", required=True)
    args = ap.parse_args()
    manifest = json.load(open(args.manifest, encoding="utf-8"))
    role = manifest["role"]
    host = Host(args.exe)
    try:
        hello = host.wait(lambda f: f["kind"] == "command" and f["name"] == "plugin.hello")
        p = hello["payload"]
        check(p.get("id") == manifest["id"], "hello.id matches manifest", p.get("id"))
        check(p.get("role") == role, "hello.role matches manifest", p.get("role"))
        check(p.get("version") == manifest["version"], "hello.version matches manifest", p.get("version"))
        check(p.get("protocolMajor") == 1, "protocolMajor=1")
        minor = p.get("protocolMinor")
        check(isinstance(minor, int) and 0 <= minor <= 1, "protocolMinor in 0..1", minor)
        caps = p.get("capabilities")
        check(isinstance(caps, list) and all(isinstance(c, str) and c for c in caps),
              "capabilities string[]", caps)
        neg = min(1, minor if isinstance(minor, int) else 0)
        ack_caps = ["events.initialSnapshot"] if (
            role == "animation" and neg >= 1 and "events.initialSnapshot" in caps) else []
        host.reply(hello, {"instanceId": "probe-instance", "protocolMajor": 1,
                           "protocolMinor": neg, "capabilities": ack_caps})

        if role == "tools":
            cat = host.wait(lambda f: f["kind"] == "command" and f["name"] == "tools.catalog")
            body = cat["payload"]
            rev = body.get("revision")
            check(isinstance(rev, int) and 1 <= rev <= MAX, "catalog revision>=1", rev)
            items = body.get("items")
            # 空目录合法：动态工具插件（如 mcp）未配置任何 server 时上报空列表。
            check(isinstance(items, list), "catalog items is array")
            if isinstance(items, list) and not items:
                print("NOTE catalog empty (dynamic plugin without configured sources is legal)")
            names = set()
            ok_items = True
            for it in items or []:
                n = it.get("name", "")
                if not re.fullmatch(r"[A-Za-z][A-Za-z0-9_]*", n) or n in names:
                    ok_items = False
                names.add(n)
                if not isinstance(it.get("description"), str) or not it["description"].strip():
                    ok_items = False
                if not schema_valid(it.get("inputSchema")):
                    ok_items = False
            check(ok_items, "catalog names/descriptions/schemas valid", ",".join(sorted(names)))
            host.reply(cat, {"revision": rev})
            pong = host.call("plugin.ping", {}, 3000)
            check(pong["kind"] == "result" and pong["payload"] == {}, "plugin.ping -> {}")
            if items:
                inv = host.call("tool.invoke",
                                {"name": items[0]["name"], "callId": "probe-1", "arguments": {}},
                                10000, session="probe-session")
                ok = (inv["kind"] == "result" and inv["payload"].get("callId") == "probe-1"
                      and "value" in inv["payload"]) or inv["kind"] == "error"
                check(ok, "tool.invoke settles (result or structured error)", inv["kind"])
                check(inv.get("sessionId") == "probe-session", "invoke reply keeps sessionId")
        elif role == "provider":
            d = host.call("provider.describe", {})
            check(d["kind"] == "result", "provider.describe -> result", d["kind"])
            if d["kind"] == "result":
                b = d["payload"]
                check(b.get("id") == manifest["id"] and b.get("version") == manifest["version"],
                      "describe identity matches manifest")
                check(isinstance(b.get("configVersion"), int) and b["configVersion"] >= 1,
                      "configVersion>=1")
                check(isinstance(b.get("configSchema"), dict), "configSchema object")
            c = host.call("provider.configure", {"config": {}})
            ok = (c["kind"] == "result" and c["payload"].get("valid") is True) or (
                c["kind"] == "error" and c["payload"]["code"] == "invalid_argument")
            check(ok, "configure({}) -> valid or invalid_argument", c["kind"])
            pong = host.call("plugin.ping", {}, 3000)
            check(pong["kind"] == "result" and pong["payload"] == {}, "plugin.ping -> {}")
        elif role == "animation":
            sub = host.wait(lambda f: f["kind"] == "command" and f["name"] == "events.subscribe")
            topics = sub["payload"].get("topics")
            allowed = {"session.state", "provider.connection", "audio.level",
                       "caption.changed", "tools.count"}
            if neg >= 1:
                allowed |= {"wake.detected", "audio.output.level"}
            check(isinstance(topics, list) and len(topics) > 0
                  and all(t in allowed for t in topics) and len(set(topics)) == len(topics),
                  "subscribe topics legal", topics)
            host.reply(sub, {"topics": topics, "revision": 1, "sessionId": None,
                             "snapshot": {"session.state": {"state": "idle"}}})
            seq = {}
            for name, payload, sid in [
                ("session.state", {"state": "starting"}, "probe-s1"),
                ("session.state", {"state": "listening"}, "probe-s1"),
                ("session.state", {"state": "speaking", "responseId": "probe-r1"}, "probe-s1"),
                ("caption.changed", {"segmentId": "assistant:probe-r1", "text": "你好", "final": True}, "probe-s1"),
                ("audio.output.level", {"level": 0.5}, "probe-s1"),
                ("audio.output.level", {"level": 0}, "probe-s1"),
                ("session.state", {"state": "listening"}, "probe-s1"),
                ("session.state", {"state": "stopping"}, "probe-s1"),
                ("session.state", {"state": "idle"}, None),
            ]:
                if name not in topics:
                    continue
                seq[name] = seq.get(name, 0) + 1
                host.send("event", name, payload, seq=seq[name], session=sid)
                time.sleep(0.06)
            time.sleep(0.3)
            check(host.proc.poll() is None and host.error is None,
                  "animation survives event sequence", host.error or "")
            pong = host.call("plugin.ping", {}, 3000)
            check(pong["kind"] == "result" and pong["payload"] == {}, "plugin.ping -> {}")
        else:
            check(False, f"unknown role {role}")

        shut = host.call("plugin.shutdown", {"reason": "probe"}, 3000)
        check(shut["kind"] == "result" and shut["payload"] == {}, "shutdown -> {}")
        try:
            code = host.proc.wait(timeout=3)
            check(code == 0, "exit code 0 within 3s", code)
        except subprocess.TimeoutExpired:
            check(False, "plugin did not exit within 3s")
            host.proc.kill()
        check(host.error is None, "no protocol violations", host.error or "")
    except Exception as e:  # noqa: BLE001
        check(False, "probe aborted", str(e))
        if host.proc.poll() is None:
            host.proc.kill()
    print(f"\n{passed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())