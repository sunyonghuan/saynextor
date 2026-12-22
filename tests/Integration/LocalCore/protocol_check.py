#!/usr/bin/env python3
"""本地语音 provider 会话生命周期回归探针（不联网、不需要真实麦克风）。

用法: python protocol_check.py <local.provider.exe>
阶段: 握手 → describe/configure → session.start 参数校验 → session.start(sdl dummy) →
      interrupt 校验 → session.stop → shutdown，并核对直接启动 DeepSeek Worker，结束后无残留。
退出码 0 通过 / 1 失败。
"""
import json
import os
import subprocess
import sys
import threading
import time

LIMIT = 1 << 20
passed = failed = 0


def check(ok, label, extra=""):
    global passed, failed
    print(("PASS " if ok else "FAIL ") + label + (f"  {extra}" if extra else ""))
    if ok:
        passed += 1
    else:
        failed += 1


class Host:
    def __init__(self, exe):
        env = dict(os.environ, SDL_AUDIODRIVER="dummy")
        self.proc = subprocess.Popen(
            [exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, env=env,
            creationflags=subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0)
        self.sent = 0
        self.frames = []
        self.lock = threading.Lock()
        self.error = None
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        try:
            for raw in self.proc.stdout:
                line = raw.rstrip(b"\r\n")
                if not line or len(line) > LIMIT:
                    self.error = "bad frame"
                    return
                f = json.loads(line.decode("utf-8"))
                with self.lock:
                    self.frames.append(f)
        except Exception as e:  # noqa: BLE001
            self.error = f"read: {e}"

    def send_frame(self, frame):
        self.proc.stdin.write((json.dumps(frame, ensure_ascii=False) + "\n").encode("utf-8"))
        self.proc.stdin.flush()

    def reply(self, cmd, payload):
        self.sent += 1
        f = {"kind": "result", "id": f"h:{self.sent}", "name": cmd["name"],
             "replyTo": cmd["id"], "payload": payload}
        if "sessionId" in cmd:
            f["sessionId"] = cmd["sessionId"]
        self.send_frame(f)

    def send(self, name, payload, timeout=5000, session=None):
        self.sent += 1
        f = {"kind": "command", "id": f"h:{self.sent}", "name": name,
             "timeoutMs": timeout, "payload": payload}
        if session:
            f["sessionId"] = session
        self.send_frame(f)
        return f["id"]

    def wait(self, pred, timeout=8.0):
        end = time.time() + timeout
        while time.time() < end:
            with self.lock:
                for f in self.frames:
                    if pred(f):
                        return f
            if self.proc.poll() is not None:
                raise RuntimeError(f"plugin exited ({self.proc.returncode})")
            time.sleep(0.02)
        raise TimeoutError("no matching frame")

    def call(self, name, payload, timeout=5000, session=None, wait=8.0):
        rid = self.send(name, payload, timeout, session)
        return self.wait(lambda f: f.get("replyTo") == rid and f["kind"] in ("result", "error"), wait)

    def events(self, name, session=None):
        with self.lock:
            return [f for f in self.frames if f["kind"] == "event" and f["name"] == name
                    and (session is None or f.get("sessionId") == session)]


def worker_pids():
    if sys.platform != "win32":
        return set()
    out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq madorin-provider-deepseek.exe", "/FO", "CSV", "/NH"],
                         stdout=subprocess.PIPE, stderr=subprocess.DEVNULL).stdout.decode("gbk", "replace")
    pids = set()
    for line in out.splitlines():
        parts = [p.strip('"') for p in line.split('","')]
        if len(parts) > 1 and parts[0].lower() == "madorin-provider-deepseek.exe":
            pids.add(parts[1])
    return pids


def main():
    if len(sys.argv) != 2:
        print("usage: protocol_check.py <local.provider.exe>")
        return 1
    exe = sys.argv[1]
    if not os.path.isfile(exe):
        print("SKIP missing exe:", exe)
        return 0
    before = worker_pids()
    host = Host(exe)
    try:
        hello = host.wait(lambda f: f["kind"] == "command" and f["name"] == "plugin.hello")
        host.reply(hello, {"instanceId": "probe", "protocolMajor": 1, "protocolMinor": 1,
                           "capabilities": []})

        d = host.call("provider.describe", {})
        check(d["kind"] == "result" and d["payload"].get("id") == "local",
              "describe -> local", d["kind"])

        ok_cfg = {"llmProtocol": "deepseek", "apiKey": "sk-probe-dummy", "ttsRate": "0"}
        c = host.call("provider.configure", {"config": ok_cfg})
        check(c["kind"] == "result" and c["payload"].get("valid") is True, "configure valid", c["kind"])

        # 会话命令必须带 sessionId。
        r = host.call("session.start", {"mode": "voice", "config": ok_cfg, "inputDeviceId": "default",
                                       "outputDeviceId": "default"})
        check(r["kind"] == "error" and r["payload"]["code"] == "invalid_argument",
              "session.start without sessionId -> invalid_argument")

        sid = "probe-s1"
        r = host.call("session.start", {"mode": "text", "config": ok_cfg}, session=sid)
        check(r["kind"] == "error" and r["payload"]["code"] == "unsupported_capability",
              "mode=text -> unsupported_capability", r["payload"].get("code", ""))

        r = host.call("session.start", {"mode": "voice", "config": ok_cfg, "inputDeviceId": "usb",
                                       "outputDeviceId": "default"}, session=sid)
        check(r["kind"] == "error" and r["payload"]["code"] == "device_unavailable",
              "non-default device -> device_unavailable", r["payload"].get("code", ""))

        r = host.call("session.start", {"mode": "voice", "config": {}, "inputDeviceId": "default",
                                       "outputDeviceId": "default"}, session=sid)
        check(r["kind"] == "error" and r["payload"]["code"] == "invalid_argument"
              and r["payload"]["details"].get("field") == "apiKey",
              "missing apiKey -> invalid_argument field=apiKey",
              json.dumps(r["payload"].get("details"), ensure_ascii=False))

        # 旧会话 ID 的 interrupt/stop 一律 stale_session。
        r = host.call("session.interrupt", {"responseId": "r1"}, session="other-session")
        check(r["kind"] == "error" and r["payload"]["code"] == "stale_session",
              "interrupt unknown session -> stale_session", r["payload"].get("code", ""))

        start = host.call("session.start", {"mode": "voice", "config": ok_cfg,
                                           "inputDeviceId": "default", "outputDeviceId": "default"},
                          timeout=30000, session=sid, wait=35.0)
        started = start["kind"] == "result" and start["payload"].get("state") == "listening"
        check(started, "session.start -> listening", json.dumps(start["payload"], ensure_ascii=False))
        if started:
            if sys.platform == "win32":
                check(len(worker_pids() - before) == 1, "one DeepSeek worker during listening")
            # 半双工：未说话前只有 audio.level，不应有字幕。
            time.sleep(2.5)
            check(len(host.events("caption.changed", sid)) == 0, "no caption before any speech")
            # 与 MOSS 一致：就绪只由 session.start 的结果表达，不额外发 session.state。
            check(host.events("session.state", sid) == [], "no session.state before a turn")
            check(len(host.events("audio.level", sid)) > 0, "audio.level flowing in listening")

            r = host.call("session.interrupt", {"responseId": "no-such-run"}, session=sid)
            check(r["kind"] == "error" and r["payload"]["code"] == "invalid_state",
                  "interrupt in listening -> invalid_state", r["payload"].get("code", ""))

            t0 = time.time()
            stop = host.call("session.stop", {"reason": "probe"}, session=sid, wait=15.0)
            check(stop["kind"] == "result" and stop["payload"].get("released") is True,
                  "session.stop -> released:true", json.dumps(stop["payload"], ensure_ascii=False))
            ended = host.events("session.ended", sid)
            check(ended == [] or ended[0]["payload"].get("released") is True,
                  "session.ended released true if reported")
            check(time.time() - t0 < 10, "stop returned promptly", f"{time.time() - t0:.1f}s")

        shut = host.call("plugin.shutdown", {"reason": "probe"}, timeout=8000)
        check(shut["kind"] == "result", "plugin.shutdown", shut["kind"])
        try:
            code = host.proc.wait(timeout=10)
            check(code == 0, "exit code 0", code)
        except subprocess.TimeoutExpired:
            check(False, "plugin did not exit")
            host.proc.kill()
        time.sleep(1.0)
        leftover = worker_pids() - before
        check(not leftover, "no leftover DeepSeek worker", ",".join(sorted(leftover)))
        check(host.error is None, "no protocol read error", host.error or "")
    except Exception as e:  # noqa: BLE001
        check(False, "probe aborted", str(e))
        if host.proc.poll() is None:
            host.proc.kill()
        err = host.proc.stderr.read().decode("utf-8", "replace") if host.proc.stderr else ""
        if err.strip():
            print("STDERR:", err[:800])
    print(f"\n{passed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
