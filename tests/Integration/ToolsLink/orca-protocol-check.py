# orca 工具插件功能回归：模拟宿主走 JSON Lines 协议。
# 只读命令实测（app/tasks/agents/worktree_list/task_show/terminal 全生命周期）+ 参数校验 + 错误路径。
# 用法: python orca-protocol-check.py <orca.tools.exe 路径>
# 前提: 本机 Orca 正在运行（orca status ready）。
import io, json, subprocess, sys, threading, time

exe = sys.argv[1]
proc = subprocess.Popen([exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                        stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
frames, lock = [], threading.Lock()
sent = [0]
passed, failed = [], []

def read():
    for raw in proc.stdout:
        line = raw.rstrip(b"\r\n")
        if line:
            with lock:
                frames.append(json.loads(line.decode("utf-8")))

threading.Thread(target=read, daemon=True).start()

def send(kind, name, payload, timeout=30000):
    sent[0] += 1
    f = {"kind": kind, "id": f"h:{sent[0]}", "name": name, "payload": payload}
    if kind == "command":
        f["timeoutMs"] = timeout
    proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
    proc.stdin.flush()
    return f["id"]

def reply(cmd, payload):
    sent[0] += 1
    f = {"kind": "result", "id": f"h:{sent[0]}", "name": cmd["name"],
         "replyTo": cmd["id"], "payload": payload}
    proc.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8"))
    proc.stdin.flush()

def wait(pred, timeout=35):
    end = time.time() + timeout
    while time.time() < end:
        with lock:
            for f in frames:
                if pred(f):
                    return f
        time.sleep(0.05)
    raise TimeoutError("no frame matched")

def call(name, payload, timeout=30000):
    rid = send("command", name, payload, timeout)
    return wait(lambda f: f.get("replyTo") == rid and f["kind"] in ("result", "error"), timeout / 1000 + 5)

def invoke(tool, args, sid="s1", call_id=None, timeout=30000):
    return call("tool.invoke", {"sessionId": sid, "callId": call_id or f"c{sent[0]+1}",
                                "name": tool, "arguments": args}, timeout)

def check(label, cond, detail=""):
    (passed if cond else failed).append(label)
    print(("PASS " if cond else "FAIL ") + label + ("  " + str(detail)[:160] if detail else ""))

# --- 握手 ---
hello = wait(lambda f: f["kind"] == "command" and f["name"] == "plugin.hello", 10)
check("hello id=orca", hello["payload"]["id"] == "orca")
reply(hello, {"instanceId": "test", "protocolMajor": 1, "protocolMinor": 1, "capabilities": []})
cat = wait(lambda f: f["kind"] == "command" and f["name"] == "tools.catalog", 10)
items = cat["payload"]["items"]
names = sorted(i["name"] for i in items)
check("catalog 13 tools", len(items) == 13, names)
reply(cat, {"revision": 1})

# --- app status（只读实测）---
r = invoke("app", {"action": "status"})
v = r.get("payload", {}).get("value", {})
check("app status result", r["kind"] == "result" and v.get("appRunning") is True, v)

# --- tasks（只读实测，投影裁剪）---
r = invoke("tasks", {"limit": 3})
v = r.get("payload", {}).get("value", {})
wts = v.get("worktrees", [])
check("tasks result <=3", r["kind"] == "result" and 0 < len(wts) <= 3, len(wts))
check("tasks projection", all("path" in w and "selector" in w for w in wts))
frame_size = len(json.dumps(r, ensure_ascii=False).encode("utf-8"))
check("tasks frame <200KB", frame_size < 200 * 1024, frame_size)

# --- agents（只读实测）---
r = invoke("agents", {})
ags = r.get("payload", {}).get("value", {}).get("agents", [])
check("agents installed", r["kind"] == "result" and len(ags) > 0, [a["id"] for a in ags[:5]])
r = invoke("agents", {"agent": "codex"})
models = r.get("payload", {}).get("value", {}).get("models", [])
check("agent models", r["kind"] == "result" and len(models) > 0, len(models))

# --- worktree_list（只读实测）---
r = invoke("worktree_list", {"limit": 5})
wts = r.get("payload", {}).get("value", {}).get("worktrees", [])
check("worktree_list", r["kind"] == "result" and len(wts) > 0, len(wts))
sel = wts[0]["selector"] if wts else None

# --- task_show 无 id 列会话（只读实测）---
r = invoke("task_show", {})
ags = r.get("payload", {}).get("value", {}).get("agents", [])
check("task_show list", r["kind"] == "result", len(ags))
session = next((a["sessionId"] for a in ags if a.get("sessionId")), None)

# --- task_read（只读实测，若有会话）---
if session:
    r = invoke("task_read", {"sessionId": session, "limit": 3})
    check("task_read", r["kind"] == "result", str(r.get("payload", {}).get("value", {}))[:100])

# --- git status（只读实测）---
if sel:
    r = invoke("git", {"worktree": sel, "action": "status"})
    v = r.get("payload", {}).get("value", {})
    steps = v.get("steps", [])
    check("git status", r["kind"] == "result" and steps and steps[0]["exitCode"] == 0,
          steps[0]["stdout"][:80] if steps else r.get("payload"))

# --- terminal 全生命周期（create→send→read→close，实测）---
if sel:
    r = invoke("terminal", {"action": "create", "worktree": sel, "title": "orca-tool-regression"})
    handle = r.get("payload", {}).get("value", {}).get("handle")
    check("terminal create", r["kind"] == "result" and handle, handle)
    if handle:
        r = invoke("terminal", {"action": "send", "handle": handle, "text": "echo orca-regression-ok"})
        check("terminal send", r["kind"] == "result" and r["payload"]["value"].get("accepted") is True)
        time.sleep(2)
        r = invoke("terminal", {"action": "read", "handle": handle, "limit": 20})
        lines = r.get("payload", {}).get("value", {}).get("lines", [])
        check("terminal read echo", any("orca-regression-ok" in l for l in lines), lines[-3:])
        r = invoke("terminal", {"action": "close", "handle": handle})
        check("terminal close", r["kind"] == "result" and r["payload"]["value"].get("closed") is True)

# --- 参数校验（错误路径）---
r = invoke("tasks", {"limit": 999})
check("limit range rejected", r["kind"] == "error" and r["payload"]["code"] == "invalid_argument"
      and r["payload"]["details"].get("field") == "limit")
r = invoke("tasks", {"bogus": 1})
check("unknown key rejected", r["kind"] == "error" and r["payload"]["details"].get("field") == "bogus")
r = invoke("task_read", {})
check("missing required rejected", r["kind"] == "error" and r["payload"]["details"].get("field") == "sessionId")
r = invoke("git", {"worktree": "name:不存在的仓库xyz", "action": "status"})
check("bad selector -> invalid_argument", r["kind"] == "error" and r["payload"]["code"] == "invalid_argument",
      r.get("payload", {}).get("details"))
r = invoke("git", {"worktree": sel or "active", "action": "commit"})
check("commit without message rejected", r["kind"] == "error" and r["payload"]["details"].get("field") == "message")
r = invoke("no_such_tool", {})
check("tool_not_found", r["kind"] == "error" and r["payload"]["code"] == "tool_not_found")
r = invoke("terminal", {"action": "read"})
check("terminal read missing handle", r["kind"] == "error" and r["payload"]["details"].get("field") == "handle")

# --- 收尾 ---
r = call("plugin.shutdown", {})
check("shutdown result", r["kind"] == "result")
proc.wait(timeout=5)
check("exit 0", proc.returncode == 0, proc.returncode)

print(f"\n{len(passed)} passed, {len(failed)} failed")
sys.exit(1 if failed else 0)
