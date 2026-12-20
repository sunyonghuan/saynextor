"""Windows x64: python AtomDesktop.py path/to/atom.animation.exe [--preview]"""
import ctypes as c
from ctypes import wintypes as w
from collections import Counter
import itertools
import json
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time

user = c.windll.user32
user.SetProcessDpiAwarenessContext(c.c_void_p(-4))
exe = Path(sys.argv[1]).resolve(strict=True)
if exe.name != 'atom.animation.exe' or not __debug__:
    raise SystemExit('Expected atom.animation.exe and assertions enabled')


def window(pid):
    found = []

    @c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def visit(handle, _):
        owner = w.DWORD()
        h = w.HWND(handle)
        user.GetWindowThreadProcessId(h, c.byref(owner))
        if owner.value == pid and user.IsWindowVisible(h) and not user.IsIconic(h):
            title = c.create_unicode_buffer(128)
            user.GetWindowTextW(h, title, len(title))
            r = w.RECT()
            if title.value == '微元 · Atom' and user.GetWindowRect(h, c.byref(r)):
                client = w.RECT()
                user.GetClientRect(h, c.byref(client))
                found.append((handle, user.GetDpiForWindow(h), r.left, r.top,
                              r.right - r.left, r.bottom - r.top, client.right, client.bottom))
        return True

    assert user.EnumWindows(visit, 0)
    return found


def replay(mode):
    p = subprocess.Popen([str(exe)], cwd=exe.parent, stdin=subprocess.PIPE,
                         stdout=subprocess.PIPE, stderr=None)
    print(mode, p.pid, flush=True)
    lines = queue.Queue()
    ids = itertools.count(1)
    seq = Counter()
    revisions = itertools.count(8)

    def read():
        for line in p.stdout:
            lines.put(line)
        lines.put(None)

    threading.Thread(target=read, daemon=True).start()

    def receive(kind, name, num):
        raw = lines.get(timeout=5)
        assert raw, ('EOF', p.poll())
        msg = json.loads(raw.decode('utf8'))
        assert (msg['kind'], msg['name'], msg['id']) == (kind, name, f'p:{num}'), msg
        if kind == 'command':
            assert msg['timeoutMs'] == 5000
        print(msg)
        return msg

    def send(kind, name, payload, **fields):
        mid = f'h:{next(ids)}'
        frame = dict(kind=kind, name=name, id=mid, payload=payload, **fields)
        p.stdin.write((json.dumps(frame, ensure_ascii=False) + '\n').encode())
        p.stdin.flush()
        return mid

    def command(name, num):
        mid = send('command', name, {}, timeoutMs=5000)
        response = receive('result', name, num)
        assert response['replyTo'] == mid and response['payload'] == {}

    def event(topic, **body):
        seq[topic] += 1
        session = {} if body.get('state') == 'idle' else {'sessionId': 's1'}
        send('event', topic, body, seq=seq[topic], revision=next(revisions), **session)

    def measure(label, check):
        deadline = time.monotonic() + 4
        last = None
        while time.monotonic() < deadline:
            time.sleep(.1)
            rows = window(p.pid)
            if len(rows) == 1 and rows == last and check(rows[0]):
                print(label, 'visible hwnd dpi x y width height clientW clientH', *rows[0])
                return rows[0]
            last = rows
        raise AssertionError((label, last, p.poll()))

    def exit_check():
        start = time.monotonic()
        code = p.wait(timeout=8)
        if mode.endswith('timeout'):
            elapsed = time.monotonic() - start
            print('timeout seconds', round(elapsed, 2))
            assert 4 < elapsed < 8
        print(mode, 'exit', code)
        assert lines.get(timeout=2) is None and not window(p.pid)
        return code

    try:
        hello = receive('command', 'plugin.hello', 1)['payload']
        assert hello == dict(id='atom', role='animation', version='0.0.1',
                             protocolMajor=1, protocolMinor=0, capabilities=[])
        if mode == 'hello-timeout':
            return exit_check()
        time.sleep(.15)
        assert lines.empty()
        send('result', 'plugin.hello', dict(instanceId='offline', protocolMajor=1,
             protocolMinor=0, capabilities=[]), replyTo='p:1')
        topics = receive('command', 'events.subscribe', 2)['payload']['topics']
        assert sorted(topics) == sorted('session.state caption.changed audio.level tools.count provider.connection'.split())
        if mode == 'subscribe-timeout':
            return exit_check()
        send('result', 'events.subscribe', dict(topics=topics, revision=7,
             sessionId=None, snapshot={'session.state': {'state': 'idle'}}), replyTo='p:2')
        command('plugin.ping', 3)
        if mode == 'EOF':
            p.stdin.close()
            return exit_check()
        if mode == 'invalid':
            p.stdin.write(b'{bad}\n')
            p.stdin.flush()
            return exit_check()
        base = measure('idle', lambda r: all(27 <= size * 96/r[1] <= 45 for size in r[4:]))
        work = w.RECT()
        assert user.SystemParametersInfoW(0x30, 0, c.byref(work), 0)  # SPI_GETWORKAREA
        # Windows can enlarge the idle HWND. The core stays 14 DIP from its origin.
        pad = round(14 * base[1] / 96)
        x, y = base[2] + pad, base[3] + pad
        print('primary work', work.left, work.top, work.right, work.bottom, 'core', x, y, flush=True)
        assert abs(x - (work.left + work.right) / 2) <= 1
        assert abs(y - work.top - .8 * (work.bottom - work.top)) <= 1
        state = 'session.state'
        if mode == 'preview':
            for cycle in range(12):
                rid = f'r{cycle}'
                event(state, state='starting')
                time.sleep(1)
                event(state, state='listening')
                time.sleep(4)
                event(state, state='thinking', responseId=rid)
                time.sleep(3)
                command('plugin.ping', 4 + cycle * 2)
                event(state, state='speaking', responseId=rid)
                text = ''
                parts = ['微元 · 离线预览', '，窗外的月亮刚刚升起。🌙', ' 跟着声波，看这一句自然换行。',
                         '\n第二段 · Hello Atom 👋', ' 让旧行轻轻上移，留下最近两行。', ' 到这里就说完啦。✨']
                for i, part in enumerate(parts):
                    text += part
                    event('caption.changed', segmentId='assistant:' + rid, text=text, final=i == len(parts)-1)
                    for tick in range(20):
                        event('audio.level', level=.2 + abs(tick % 10 - 5) / 8)
                        time.sleep(.1)
                if cycle % 2 == 0:
                    event(state, state='stopping')
                    time.sleep(.2)
                event(state, state='idle')
                command('plugin.ping', 5 + cycle * 2)
                time.sleep(5)
            command('plugin.shutdown', 28)
            return exit_check()
        for phase in ('starting', 'listening', 'thinking', 'speaking'):
            event(state, state=phase, **({'responseId': 'r1'} if phase in ('thinking', 'speaking') else {}))
            time.sleep(.3)
        event('caption.changed', segmentId='assistant:r1', text='离线', final=False)
        small = measure('partial', lambda r: r[4] > r[5])
        assert small[5] <= 38 * base[1]/96
        event('caption.changed', segmentId='assistant:r1', text='离线\r\nHello 🌙', final=False)
        multi = measure('explicit', lambda r: abs(r[5]-54*r[1]/96) <= 1)
        event('caption.changed', segmentId='assistant:r1', text='Atom123'*110+'最新🌙', final=True)
        wide = measure('wrapped', lambda r: r[5] == multi[5] and r[4] > multi[4]+100)
        assert wide[4] <= 356*wide[1]/96+1
        assert abs(wide[2]+18*wide[1]/96-x) <= 1 and abs(wide[3]+wide[5]/2-y) <= 1
        event(state, state='listening')
        measure('interrupt', lambda r: r[4] == r[5] and abs(r[4] - 62*r[1]/96) <= 1 and r[:2] == base[:2])
        event(state, state='stopping')
        time.sleep(.3)
        event(state, state='idle')
        measure('idle', lambda r: r == base)
        for ending in ('stopping', 'direct'):
            event(state, state='starting')
            event(state, state='speaking', responseId=ending)
            event('caption.changed', segmentId='assistant:'+ending, text='多行字幕 🌙 Hello '*10, final=True)
            start = measure(ending, lambda r: r[5] == multi[5] and r[4] > small[4]+100)
            if ending == 'stopping':
                event(state, state='stopping')
                time.sleep(.06)
            event(state, state='idle')
            widths = []
            for _ in range(20):
                time.sleep(.015)
                rows = window(p.pid)
                if rows:
                    widths.append(rows[0][4])
            print('return', ending, widths)
            assert len({v for v in widths if base[4] < v < start[4]}) >= 3
            measure('restored', lambda r: r == base)
        command('plugin.shutdown', 4)
        return exit_check()
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()


if sys.argv[2:] == ['--preview']:
    sys.exit(replay('preview'))

for scenario in ('desktop', 'EOF', 'invalid', 'hello-timeout', 'subscribe-timeout'):
    result = replay(scenario)
    assert result == (0 if scenario in ('desktop', 'EOF') else 1), result
