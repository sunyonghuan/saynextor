#!/usr/bin/env python3
"""Aliyun provider offline verification.

Part A: pure RPC checks against the plugin (no network, no devices, no billing).
Part B: local fake DashScope realtime WebSocket server; the plugin connects to it
        via a hosts-file override installed by the runner (see --help). Without
        the override Part B is skipped.

Usage: python aliyun-mock-check.py <exe> [--upstream]
"""
import argparse
import asyncio
import base64
import json
import math
import re
import ssl
import struct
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
    def __init__(self, exe, env=None):
        self.proc = subprocess.Popen(
            [exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL, env=env,
            creationflags=subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0)
        self.sent = 0
        self.frames = []
        self.lock = threading.Lock()
        self.error = None
        threading.Thread(target=self._read, daemon=True).start()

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
        except Exception as e:
            self.error = str(e)

    def send(self, name, payload, timeout=5000, session=None):
        self.sent += 1
        f = {"kind": "command", "id": f"h:{self.sent}", "name": name,
             "timeoutMs": timeout, "payload": payload}
        if session:
            f["sessionId"] = session
        self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode())
        self.proc.stdin.flush()
        return f["id"]

    def reply(self, cmd, payload):
        self.sent += 1
        f = {"kind": "result", "id": f"h:{self.sent}", "name": cmd["name"],
             "replyTo": cmd["id"], "payload": payload}
        if "sessionId" in cmd:
            f["sessionId"] = cmd["sessionId"]
        self.proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode())
        self.proc.stdin.flush()

    def wait(self, pred, timeout=8.0):
        end = time.time() + timeout
        while time.time() < end:
            if self.error:
                raise RuntimeError(self.error)
            with self.lock:
                for f in self.frames:
                    if pred(f):
                        return f
            if self.proc.poll() is not None:
                raise RuntimeError(f"plugin exited ({self.proc.returncode})")
            time.sleep(0.02)
        raise TimeoutError("no matching frame")

    def call(self, name, payload, timeout=5000, session=None):
        rid = self.send(name, payload, timeout, session)
        return self.wait(lambda f: f.get("replyTo") == rid and f["kind"] in ("result", "error"),
                         timeout / 1000 + 3)

    def events(self, name):
        with self.lock:
            return [f for f in self.frames if f["kind"] == "event" and f["name"] == name]


def handshake(host):
    hello = host.wait(lambda f: f["kind"] == "command" and f["name"] == "plugin.hello")
    host.reply(hello, {"instanceId": "mock", "protocolMajor": 1,
                       "protocolMinor": 1, "capabilities": []})


CFG = {"apiKey": "sk-mock-key-0123456789", "voiceId": "Cherry", "welcomeText": ""}


def part_a(exe):
    host = Host(exe)
    handshake(host)
    v = host.call("provider.configure", {"config": CFG})
    check(v["kind"] == "result" and v["payload"].get("valid") is True, "configure valid config")
    bad = host.call("provider.configure", {"config": dict(CFG, voiceId="has space")})
    check(bad["kind"] == "error" and bad["payload"]["details"].get("field") == "voiceId",
          "configure rejects spaced voiceId")
    bad = host.call("provider.configure", {"config": dict(CFG, model="qwen3.8-omni-flash-realtime")})
    check(bad["kind"] == "error" and bad["payload"]["details"].get("field") == "workspaceId",
          "qwen3.8 requires workspaceId")
    bad = host.call("provider.configure", {"config": dict(CFG, extra=1)})
    check(bad["kind"] == "error" and bad["payload"]["code"] == "invalid_argument",
          "unknown config key rejected")
    voices = host.call("provider.voices.list", {"config": CFG}, 30000)
    ok = voices["kind"] == "result"
    items = voices["payload"].get("items", []) if ok else []
    ids = {i["id"] for i in items}
    check(ok and "Cherry" in ids and "Tina" not in ids,
          "legacy model voice catalog filters by series", f"{len(items)} voices")
    v35 = host.call("provider.voices.list",
                    {"config": dict(CFG, model="qwen3.5-omni-flash-realtime")}, 30000)
    ids35 = {i["id"] for i in v35["payload"]["items"]}
    check("Tina" in ids35 and "Cherry" not in ids35, "qwen3.5 catalog excludes legacy-only voices")
    filt = host.call("provider.voices.list", {"config": CFG, "filter": "粤语"}, 30000)
    fids = {i["id"] for i in filt["payload"]["items"]}
    check(fids == {"Rocky", "Kiki"}, "filter narrows catalog", ",".join(sorted(fids)))
    check(filt["payload"]["source"] == "static" and filt["payload"]["nextCursor"] is None,
          "static source, null cursor")
    prev = host.call("provider.voices.preview", {"config": CFG})
    check(prev["kind"] == "error" and prev["payload"]["code"] == "unsupported_method",
          "voices.preview deprecated")
    text = host.call("session.start", {"mode": "text", "config": CFG}, 5000, session="s-text")
    check(text["kind"] == "error" and text["payload"]["code"] == "unsupported_capability",
          "text mode unsupported")
    stale = host.call("session.stop", {"reason": "test"}, 5000, session="s-none")
    check(stale["kind"] == "error" and stale["payload"]["code"] == "stale_session",
          "stop without session -> stale_session")
    tools = host.call("session.tools", {"revision": 1, "items": [
        {"name": "host.hangup", "description": "挂断", "inputSchema": {"type": "object", "properties": {}}},
        {"name": "command.run", "description": "执行命令", "inputSchema": {"type": "object", "properties": {}}},
    ]})
    check(tools["kind"] == "result" and tools["payload"].get("revision") == 1,
          "session.tools accepted before session")
    dup = host.call("session.tools", {"revision": 1, "items": []})
    check(dup["kind"] == "error" and dup["payload"]["code"] == "conflict",
          "non-increasing revision -> conflict")
    host.call("plugin.shutdown", {"reason": "done"}, 3000)
    check(host.proc.wait(timeout=3) == 0, "clean exit")


# ---------------- Part B: fake upstream ----------------

def pcm16(freq, ms, rate=24000, amp=8000):
    n = int(rate * ms / 1000)
    return b"".join(struct.pack("<h", int(amp * math.sin(2 * math.pi * freq * i / rate)))
                    for i in range(n))


async def fake_upstream(ws):
    """One scripted conversation: welcome off, one user turn, one tool call, one answer."""
    async def send(obj):
        await ws.send(json.dumps(obj, ensure_ascii=False))

    await send({"type": "session.created", "event_id": "e0",
                "session": {"id": "sess_mock", "model": "qwen3-omni-flash-realtime-2025-09-15"}})
    updated = False
    tool_sent = False
    answered = False
    got_audio = False
    async for raw in ws:
        m = json.loads(raw)
        t = m.get("type")
        if t == "session.update":
            s = m["session"]
            await send({"type": "session.updated", "event_id": "e1", "session": {
                "id": "sess_mock", "voice": s.get("voice", "Cherry"),
                "tools": s.get("tools", []),
                "instructions": s.get("instructions", "")}})
            updated = True
        elif t == "input_audio_buffer.append":
            got_audio = True
            if updated and not tool_sent:
                tool_sent = True
                # Turn 1: model asks for a tool.
                await send({"type": "response.created", "event_id": "e2",
                            "response": {"id": "resp_1", "status": "in_progress"}})
                await send({"type": "response.function_call_arguments.done", "event_id": "e3",
                            "response_id": "resp_1", "call_id": "call_1",
                            "name": "command_drun", "arguments": "{\"script\": \"echo hi\"}"})
                await send({"type": "response.done", "event_id": "e4", "response": {
                    "id": "resp_1", "status": "completed", "output": [
                        {"type": "function_call", "status": "completed", "call_id": "call_1",
                         "name": "command_drun", "arguments": "{\"script\": \"echo hi\"}"}]}})
        elif t == "conversation.item.create" and m["item"]["type"] == "function_call_output":
            assert m["item"]["call_id"] == "call_1"
            assert json.loads(m["item"]["output"])["exitCode"] == 0
        elif t == "response.create" and tool_sent and not answered:
            answered = True
            await send({"type": "response.created", "event_id": "e5",
                        "response": {"id": "resp_2", "status": "in_progress"}})
            await send({"type": "response.audio_transcript.delta", "event_id": "e6",
                        "response_id": "resp_2", "delta": "你好"})
            for i in range(4):
                await send({"type": "response.audio.delta", "event_id": f"e7{i}",
                            "response_id": "resp_2",
                            "delta": base64.b64encode(pcm16(440, 120)).decode()})
            await send({"type": "response.audio.done", "event_id": "e8", "response_id": "resp_2"})
            await send({"type": "response.audio_transcript.done", "event_id": "e9",
                        "response_id": "resp_2", "transcript": "你好，测试完成。"})
            await send({"type": "response.done", "event_id": "e10", "response": {
                "id": "resp_2", "status": "completed", "output": [
                    {"type": "message", "role": "assistant",
                     "content": [{"type": "audio", "transcript": "你好，测试完成。"}]}],
                "usage": {"total_tokens": 10}}})
        elif t == "response.cancel":
            await send({"type": "response.done", "event_id": "ec", "response": {
                "id": "resp_2", "status": "cancelled", "output": []}})


def part_b(exe):
    import websockets
    from websockets.asyncio.server import serve

    loop = asyncio.new_event_loop()
    ready = threading.Event()
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    cert, key = r"temp\mock-cert.pem", r"temp\mock-key.pem"
    import os
    if not (os.path.exists(cert) and os.path.exists(key)):
        from cryptography import x509
        from cryptography.x509.oid import NameOID
        from cryptography.hazmat.primitives import hashes, serialization
        from cryptography.hazmat.primitives.asymmetric import rsa
        import datetime
        k = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "localhost")])
        now = datetime.datetime.now(datetime.timezone.utc)
        c = (x509.CertificateBuilder().subject_name(name).issuer_name(name)
             .public_key(k.public_key()).serial_number(x509.random_serial_number())
             .not_valid_before(now - datetime.timedelta(days=1))
             .not_valid_after(now + datetime.timedelta(days=2))
             .add_extension(x509.SubjectAlternativeName([x509.DNSName("localhost")]), critical=False)
             .sign(k, hashes.SHA256()))
        open(key, "wb").write(k.private_bytes(serialization.Encoding.PEM,
            serialization.PrivateFormat.TraditionalOpenSSL, serialization.NoEncryption()))
        open(cert, "wb").write(c.public_bytes(serialization.Encoding.PEM))
    ctx.load_cert_chain(cert, key)

    async def main():
        async with serve(fake_upstream, "127.0.0.1", 8443, ssl=ctx):
            ready.set()
            await asyncio.Future()

    threading.Thread(target=lambda: loop.run_until_complete(main()), daemon=True).start()
    ready.wait(5)

    import os
    env = dict(os.environ, SAYNEXTOR_MOCK_UPSTREAM="1",
               SAYNEXTOR_MOCK_UPSTREAM_HOST="localhost:8443")
    # SDL2 ships beside the published plugin; mirror that layout for the raw build.
    import shutil
    sdl = os.path.join(os.path.dirname(exe), "SDL2.dll")
    if sys.platform == "win32" and not os.path.exists(sdl):
        shutil.copyfile(os.path.join("native", "win-x64", "SDL2.dll"), sdl)
    host = Host(exe, env=env)
    handshake(host)
    host.call("session.tools", {"revision": 1, "items": [
        {"name": "command.run", "description": "执行命令", "inputSchema": {"type": "object", "properties": {}}},
    ]})
    sid = "s-mock-1"
    rid = host.send("session.start", {"mode": "voice", "config": CFG,
                                      "inputDeviceId": "default", "outputDeviceId": "default"},
                    30000, session=sid)
    # The plugin will call tool.request when the fake model asks; answer it.
    try:
        tool = host.wait(lambda f: f["kind"] == "command" and f["name"] == "tool.request", 25)
        p = tool["payload"]
        check(p["name"] == "command.run" and p["arguments"] == {"script": "echo hi"},
              "tool.request uses qualified name + parsed args", p["name"])
        host.reply(tool, {"callId": p["callId"], "value": {"exitCode": 0, "stdout": "hi\n"}})
        start = host.wait(lambda f: f.get("replyTo") == rid, 25)
        check(start["kind"] == "result" and start["payload"].get("state") == "listening",
              "session.start -> listening", start["kind"])
        states = host.wait(lambda f: f["kind"] == "event" and f["name"] == "session.state"
                           and f["payload"].get("state") == "speaking", 20)
        check(states["payload"].get("responseId") == "resp_2", "speaking carries responseId")
        cap = host.wait(lambda f: f["kind"] == "event" and f["name"] == "caption.changed"
                        and f["payload"].get("final") is True
                        and f["payload"]["segmentId"] == "assistant:resp_2", 20)
        check(cap["payload"]["text"] == "你好，测试完成。", "final assistant caption")
        # Playback drains in real time (~0.5 s of PCM); wait for a positive sample.
        end = time.time() + 5
        while time.time() < end and not any(f["payload"]["level"] > 0 for f in host.events("audio.output.level")):
            time.sleep(0.05)
        lvl = host.events("audio.output.level")
        check(any(f["payload"]["level"] > 0 for f in lvl), "audio.output.level sampled",
              f"{len(lvl)} samples")
        stop = host.call("session.stop", {"reason": "test"}, 5000, session=sid)
        check(stop["kind"] == "result" and stop["payload"].get("released") is True,
              "session.stop -> released", json.dumps(stop["payload"], ensure_ascii=False))
        end = time.time() + 3
        while time.time() < end:
            zero = host.events("audio.output.level")
            if zero and zero[-1]["payload"]["level"] == 0:
                break
            time.sleep(0.05)
        zero = host.events("audio.output.level")
        check(zero and zero[-1]["payload"]["level"] == 0, "output level zeroed at end")
    except Exception as e:
        check(False, "mock session flow", str(e))
    finally:
        try:
            host.call("plugin.shutdown", {"reason": "done"}, 3000)
            host.proc.wait(timeout=3)
        except Exception:
            host.proc.kill()
        loop.call_soon_threadsafe(loop.stop)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("exe")
    ap.add_argument("--upstream", action="store_true",
                    help="run fake-upstream session test (needs hosts override + temp cert)")
    args = ap.parse_args()
    part_a(args.exe)
    if args.upstream:
        part_b(args.exe)
    print(f"\n{passed} passed, {failed} failed")
    sys.exit(1 if failed else 0)