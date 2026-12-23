import json, subprocess, sys, time, threading, os, tempfile

EXE = sys.argv[1]
p = subprocess.Popen([EXE], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
hid = 0; pid_seen = 0
def send(kind, name, payload, timeout=None, extra=None):
    global hid; hid += 1
    f = {"kind": kind, "id": f"h:{hid}", "name": name, "payload": payload}
    if timeout is not None: f["timeoutMs"] = timeout
    if extra: f.update(extra)
    p.stdin.write((json.dumps(f, ensure_ascii=False) + "\n").encode("utf-8")); p.stdin.flush()
    return f["id"]
def recv(deadline=35):
    global pid_seen
    line = p.stdout.readline()
    assert line, "plugin closed stdout"
    f = json.loads(line.decode("utf-8"))
    if f["kind"] != "event":
        n = int(f["id"][2:]); assert n > pid_seen, f"p:n not increasing: {f}"; pid_seen = n
    return f
def wait_reply(reply_to):
    while True:
        f = recv()
        if f.get("replyTo") == reply_to: return f
        if f["kind"] == "command": send("result", f["name"], {}, extra={"replyTo": f["id"]})

passed = failed = 0
def check(ok, label, extra=""):
    global passed, failed
    print(("PASS " if ok else "FAIL ") + label + (f"  {extra}" if extra else ""))
    passed += ok; failed += (not ok)

# handshake
hello = recv(); assert hello["name"] == "plugin.hello"
send("result", "plugin.hello", {"instanceId": "x", "protocolMajor": 1, "protocolMinor": 1, "capabilities": []}, extra={"replyTo": hello["id"]})
cat = recv(); assert cat["name"] == "tools.catalog"
check(cat["payload"]["items"][0]["name"] == "run", "catalog has run")
send("result", "tools.catalog", {"revision": cat["payload"]["revision"]}, extra={"replyTo": cat["id"]})

def invoke(args, timeout=30000, sid="s1"):
    rid = send("command", "tool.invoke", {"name": "run", "callId": "c", "arguments": args}, timeout, {"sessionId": sid})
    return wait_reply(rid)

r = invoke({"script": "echo hello-中文"})
v = r["payload"]["value"]; check(r["kind"] == "result" and v["exitCode"] == 0 and "hello-中文" in v["stdout"] and v["stdoutEncoding"] == "utf-8", "echo utf-8", v)
r = invoke({"script": "[Console]::Error.WriteLine(\"err\"); exit 3"})
v = r["payload"]["value"]; check(r["kind"] == "result" and v["exitCode"] == 3 and "err" in v["stderr"], "nonzero exit + stderr", v)
r = invoke({"script": "set A=1\r\necho %A%\npowershell -NoProfile -Command \"Write-Output ok\"" if os.name == "nt" else "A=1; echo $A"})
v = r["payload"]["value"]; check("ok" in v["stdout"] or "1" in v["stdout"], "multi-line script", v)
d = os.path.realpath(tempfile.mkdtemp())
r = invoke({"script": "(Get-Location).Path" if os.name == "nt" else "pwd", "workingDirectory": d})
v = r["payload"]["value"]; check(d.lower().strip("\\") in v["stdout"].lower(), "workingDirectory", v)
r = invoke({"script": "cat" if os.name != "nt" else "[Console]::In.ReadToEnd()", "stdin": "from-stdin"})
v = r["payload"]["value"]; check("from-stdin" in v["stdout"], "stdin", v)
r = invoke({"script": "ping -n 4 127.0.0.1 >nul" if os.name == "nt" else "sleep 4", "timeoutMs": 1500})
v = r["payload"]["value"]; check(r["kind"] == "result" and v["timedOut"] and v["exitCode"] == -1, "timeoutMs -> timedOut", v)
t0 = time.time(); r = invoke({"script": "ping -n 5 127.0.0.1 >nul" if os.name == "nt" else "sleep 5"}, timeout=1500)
check(r["kind"] == "error" and r["payload"]["code"] == "timeout" and time.time() - t0 < 4, "host deadline -> timeout error", r["payload"])
for bad in [{"script": ""}, {"script": "x" * 9000}, {"script": "echo", "timeoutMs": 500}, {"script": "echo", "timeoutMs": 90000000}, {"script": "echo", "workingDirectory": r"Z:\nope\xyz"}, {"script": 5}]:
    r = invoke(bad); check(r["kind"] == "error" and r["payload"]["code"] == "invalid_argument", "invalid_argument " + json.dumps(bad)[:40], r["payload"].get("details"))
r = invoke({"script": "echo", "extra": 1}); check(r["kind"] == "error", "unknown arg rejected")
# cancel mid-run, verify process tree killed
rid = send("command", "tool.invoke", {"name": "run", "callId": "c", "arguments": {"script": "ping -n 30 127.0.0.1"}, "sessionId": "s1"}, 30000)
time.sleep(1.5)
send("event", "rpc.cancel", {"requestId": rid}, extra={"seq": 1})
t0 = time.time(); r = wait_reply(rid)
check(r["kind"] == "error" and r["payload"]["code"] == "cancelled" and time.time() - t0 < 4, "rpc.cancel -> cancelled", r["payload"])
time.sleep(0.5)
out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq PING.EXE"], capture_output=True, text=True).stdout if os.name == "nt" else subprocess.run(["pgrep", "-c", "ping"], capture_output=True, text=True).stdout
check("PING.EXE" not in out, "child process tree killed after cancel", out.strip()[-60:] if os.name == "nt" else out.strip())
r = invoke({"script": "echo", "unknownTool": 1}); 
r = wait_reply(send("command", "tool.invoke", {"name": "nope", "callId": "c", "arguments": {}}, 5000, {"sessionId": "s1"}))
check(r["kind"] == "error" and r["payload"]["code"] == "tool_not_found", "tool_not_found")
# real commands with GBK output (Chinese Windows console tools emit CP936)
if os.name == "nt":
    r = invoke({"script": "tasklist /FO CSV /NH | Select-Object -First 3"})
    v = r["payload"]["value"]; check(r["kind"] == "result" and v["stdout"].count(",") >= 4, "tasklist real output", {k: v[k] for k in ("stdoutEncoding", "stdout")})
    r = invoke({"script": "ipconfig | Select-Object -First 12"})
    v = r["payload"]["value"]; check("Windows IP" in v["stdout"] or "IPv4" in v["stdout"], "ipconfig GBK decoded", v["stdout"][:60])
    r = invoke({"script": "cmd /c dir /A:D \"%USERPROFILE%\" | findstr /C:\"<DIR>\" | Select-Object -First 2"})
    v = r["payload"]["value"]; check(r["kind"] == "result" and "<DIR>" in v["stdout"], "cmd dir GBK decoded", v["stdout"][:80])
    r = invoke({"script": "[Console]::OutputEncoding=[Text.Encoding]::GetEncoding(936); Write-Output '中文GBK输出'"})
    v = r["payload"]["value"]; check("中文GBK输出" in v["stdout"] and v["stdoutEncoding"] == "gbk", "GBK program decoded via CP_ACP", v["stdoutEncoding"])
    r = invoke({"script": "[Console]::OutputEncoding=[Text.Encoding]::GetEncoding(936); [Console]::Error.WriteLine('错误GBK')"})
    v = r["payload"]["value"]; check("错误GBK" in v["stderr"] and v["stderrEncoding"] == "gbk", "GBK stderr decoded", v["stderrEncoding"])
    r = invoke({"script": "$OutputEncoding=[Text.Encoding]::UTF8; '中文' | Select-String '中文'"})
    v = r["payload"]["value"]; check("中文" in v["stdout"], "pwsh pipe with Chinese", v["stdout"])
r = invoke({"script": "git --version && git log -1 --format=%s", "workingDirectory": os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))})
v = r["payload"]["value"]; check(r["kind"] == "result" and v["exitCode"] == 0 and "git version" in v["stdout"], "real git command", v["stdout"].strip()[:80])
r = invoke({"script": "dotnet --version"})
v = r["payload"]["value"]; check(r["kind"] == "result" and v["exitCode"] == 0 and v["stdout"].strip()[0].isdigit(), "real dotnet command", v["stdout"].strip())
# large output truncated
r = invoke({"script": "1..30000 | ForEach-Object { 'x' * 20 }" if os.name == "nt" else "for i in $(seq 1 20000); do echo xxxxxxxxxxxxxxxxxxxx; done"})
v = r["payload"]["value"]; check(v["stdoutTruncated"] and len(v["stdout"].encode()) <= 200 * 1024 , "output truncated under 200 KiB", f"{len(v['stdout'])} chars")
sid = send("command", "plugin.shutdown", {"reason": "test"}, 3000)
r = wait_reply(sid); check(r["kind"] == "result", "shutdown")
p.stdin.close(); check(p.wait(3) == 0, "exit code 0")
print(f"\n{passed} passed, {failed} failed"); sys.exit(1 if failed else 0)