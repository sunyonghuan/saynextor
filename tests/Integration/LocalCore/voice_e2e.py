#!/usr/bin/env python3
"""本地语音 provider 端到端探针：用 SDL2 disk 驱动把 WAV 当麦克风，跑完整一轮对话。

用法:
  python voice_e2e.py <local.provider.exe> --wav <16k mono s16 wav> --config <settings.json 或 json 文件>
                      [--scenario full|welcome|welcome-interrupt|multi|interrupt|interrupt-speaking|stop] [--model 覆盖模型] [--timeout 120]

说明:
  - SDL_AUDIODRIVER=disk 时，SDL2 的采集设备从当前目录的 sdlaudio-in.raw 读取 PCM，
    播放写到 sdlaudio.raw，因此无需真实麦克风与声卡即可验证采集→VAD→STT→LLM→TTS→播放。
  - apiKey 只从配置文件读取，不打印、不落盘。
"""
import argparse
import json
import os
import tempfile
import subprocess
import sys
import threading
import time
import wave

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
    def __init__(self, exe, cwd):
        env = dict(os.environ, SDL_AUDIODRIVER="disk")
        self.proc = subprocess.Popen(
            [exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            cwd=cwd, env=env,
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

    def reply(self, cmd, payload):
        self.sent += 1
        f = {"kind": "result", "id": f"h:{self.sent}", "name": cmd["name"],
             "replyTo": cmd["id"], "payload": payload}
        if "sessionId" in cmd:
            f["sessionId"] = cmd["sessionId"]
        self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
        self.proc.stdin.flush()

    def send(self, name, payload, timeout=5000, session=None):
        self.sent += 1
        f = {"kind": "command", "id": f"h:{self.sent}", "name": name,
             "timeoutMs": timeout, "payload": payload}
        if session:
            f["sessionId"] = session
        self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
        self.proc.stdin.flush()
        return f["id"]

    def wait(self, pred, timeout=10.0):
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

    def call(self, name, payload, timeout=5000, session=None, wait=15.0):
        rid = self.send(name, payload, timeout, session)
        return self.wait(lambda f: f.get("replyTo") == rid and f["kind"] in ("result", "error"), wait)

    def events(self, name=None):
        with self.lock:
            return [f for f in self.frames if f["kind"] == "event"
                    and (name is None or f["name"] == name)]


def wav_to_raw(path):
    with wave.open(path) as w:
        if w.getnchannels() != 1 or w.getframerate() != 16000 or w.getsampwidth() != 2:
            raise SystemExit(f"expected 16 kHz mono s16 wav, got {w.getnchannels()}ch {w.getframerate()}Hz")
        return w.readframes(w.getnframes())


def read_config(path):
    data = json.load(open(path, encoding="utf-8"))
    if "voice" in data:
        return dict(data["voice"]["local"]["fields"] | {"apiKey": data["voice"]["local"]["apiKey"]})
    return data


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("--wav", required=True)
    ap.add_argument("--config", required=True)
    ap.add_argument("--scenario", default="full", choices=["full", "welcome", "welcome-interrupt", "multi", "interrupt", "interrupt-speaking", "stop"])
    ap.add_argument("--model")
    ap.add_argument("--timeout", type=float, default=90.0)
    ap.add_argument("--workdir", default="temp/e2e")
    args = ap.parse_args()

    cfg = read_config(args.config)
    if args.model:
        cfg["llmModel"] = args.model
    work = os.path.abspath(args.workdir)
    os.makedirs(work, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=work) as run_dir:
        return run(args, cfg, run_dir)


def run(args, cfg, work):
    turns = 2 if args.scenario == "multi" else 1
    if args.scenario.startswith("welcome"):
        cfg["welcomeText"] = "你好，欢迎测试。"
        raw = bytes(32000 * 30)
    else:
        raw = wav_to_raw(args.wav)
    # 语音后补 3 秒静音：即使 disk 驱动停止补零，也能触发 VAD 句尾。
    with open(os.path.join(work, "sdlaudio-in.raw"), "wb") as f:
        f.write((raw + b"\0" * (16000 * 2 * 3)) * turns)

    host = Host(os.path.abspath(args.exe), work)
    sid = f"e2e-{time.time_ns()}"
    try:
        hello = host.wait(lambda f: f["kind"] == "command" and f["name"] == "plugin.hello")
        host.reply(hello, {"instanceId": "probe", "protocolMajor": 1, "protocolMinor": 1, "capabilities": []})

        d = host.call("provider.configure", {"config": cfg})
        check(d["kind"] == "result" and d["payload"].get("valid") is True, "configure valid",
              json.dumps(d["payload"], ensure_ascii=False)[:160])

        start = host.call("session.start", {"mode": "voice", "config": cfg, "inputDeviceId": "default",
                                           "outputDeviceId": "default"}, timeout=30000, session=sid, wait=40.0)
        check(start["kind"] == "result" and start["payload"].get("state") == "listening",
              "session.start -> listening", json.dumps(start["payload"], ensure_ascii=False)[:200])
        if start["kind"] != "result":
            return 1

        deadline = time.time() + args.timeout
        saw_thinking = saw_speaking = False
        interrupted = stopped = False
        while time.time() < deadline:
            states = [f["payload"].get("state") for f in host.events("session.state")]
            captions = host.events("caption.changed")
            saw_thinking = saw_thinking or "thinking" in states
            saw_speaking = saw_speaking or "speaking" in states
            target = {"interrupt": "thinking", "interrupt-speaking": "speaking", "welcome-interrupt": "speaking"}.get(args.scenario)
            audible = any(f["payload"]["level"] > 0 for f in host.events("audio.output.level"))
            if target and states and states[-1] == target and (target == "thinking" or audible):
                run_id = host.events("session.state")[-1]["payload"]["responseId"]
                reply = host.call("session.interrupt", {"responseId": run_id}, session=sid, wait=10.0)
                interrupted = reply["kind"] == "result" and reply["payload"].get("state") == "listening"
                break
            if args.scenario == "stop" and saw_speaking and audible:
                reply = host.call("session.stop", {"reason": "probe"}, session=sid, wait=15.0)
                stopped = reply["kind"] == "result" and reply["payload"].get("released") is True
                break
            final = [c for c in captions if c["payload"].get("final")
                     and str(c["payload"].get("segmentId", "")).startswith("assistant:")]
            if len(final) >= turns and states and states[-1] == "listening" and saw_speaking:
                break
            if any(f["name"] == "session.ended" for f in host.frames):
                break
            time.sleep(0.1)

        states = [f["payload"].get("state") for f in host.events("session.state")]
        captions = host.events("caption.changed")
        user_final = [c for c in captions if c["payload"].get("final")
                      and str(c["payload"].get("segmentId", "")).startswith("user:")]
        assistant = [c for c in captions if str(c["payload"].get("segmentId", "")).startswith("assistant:")]
        levels = [f["payload"].get("level", 0) for f in host.events("audio.output.level")]
        for event in host.events("session.ended"):
            check(False, "unexpected session.ended", event["payload"].get("reason"))
        print("-- states:", states)
        print("-- output levels:", f"max={max(levels) if levels else None} count={len(levels)}")
        if args.scenario.startswith("welcome"):
            check(not user_final, "welcome is independent of microphone input")
            check(states == ["thinking", "speaking", "listening"], "one greeting cycle")
            if args.scenario == "welcome":
                check([c["payload"]["text"] for c in assistant if c["payload"].get("final")] == [cfg["welcomeText"]],
                      "welcome finalized exactly once")
        else:
            check(bool(user_final), "STT produced a final user caption")
        check(saw_thinking, "thinking state reached")
        if args.scenario == "multi":
            check(states == ["thinking", "speaking", "listening"] * turns, "two complete state cycles")
            for role in ("user", "assistant"):
                ids = [c["payload"]["segmentId"] for c in captions if c["payload"].get("final")
                       and c["payload"]["segmentId"].startswith(role + ":")]
                check(len(ids) == len(set(ids)) == turns, role + " distinct final segments")
        if args.scenario in ("full", "multi", "welcome"):
            check(saw_speaking, "speaking state reached")
            check(bool(assistant) and any(c["payload"].get("final") for c in assistant),
                  "assistant caption finalized")
            check(bool(levels) and max(levels) > 0, "audio.output.level reported non-zero",
                  f"max={max(levels) if levels else None}")
            check(states and states[-1] == "listening", "returned to listening", str(states[-1:]))
        elif "interrupt" in args.scenario:
            check(interrupted, "interrupt acknowledged: " + str(target))
            check(states and states[-1] == "listening", "listening after interrupt", str(states[-1:]))
        else:
            check(stopped, "session.stop released during playback")

        if args.scenario in ("full", "multi", "welcome", "welcome-interrupt", "interrupt-speaking"):
            check(bool(levels) and max(levels) > 0 and levels[-1] == 0, "output returned to zero")
        if not any(f["name"] == "session.stop" for f in host.frames):
            stop = host.call("session.stop", {"reason": "probe"}, session=sid, wait=20.0)
            check(stop["kind"] == "result" and stop["payload"].get("released") is True,
                  "session.stop -> released", json.dumps(stop["payload"], ensure_ascii=False))
        shut = host.call("plugin.shutdown", {"reason": "probe"}, timeout=8000)
        check(shut["kind"] == "result", "plugin.shutdown", shut["kind"])
        try:
            check(host.proc.wait(timeout=10) == 0, "exit code 0")
        except subprocess.TimeoutExpired:
            check(False, "plugin did not exit")
            host.proc.kill()
        out_raw = os.path.join(work, "sdlaudio.raw")
        if os.path.exists(out_raw):
            size = os.path.getsize(out_raw)
            print(f"-- played raw bytes: {size} ({size / 2 / 24000:.2f}s @24k)")
        else:
            print("-- no sdlaudio.raw written")
    except Exception as e:  # noqa: BLE001
        check(False, "probe aborted", str(e))
        if host.proc.poll() is None:
            host.proc.kill()
    finally:
        if host.proc.poll() is None:
            host.proc.kill()
            host.proc.wait(timeout=5)
        err = host.proc.stderr.read().decode("utf-8", "replace") if host.proc.stderr else ""
        if err.strip():
            print("stderr present; content suppressed")
    print(f"\n{passed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
