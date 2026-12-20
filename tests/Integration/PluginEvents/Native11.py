"""Independent JSONL host. Only launch the two plugin binaries."""
import itertools
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import uuid

if not __debug__:
    raise SystemExit('Assertions required')
root = Path(sys.argv[1]).resolve(strict=True)


def probe(key, role):
    exe = root / key.capitalize() / f'{key}.{role}.exe'
    env = {k: os.environ[k] for k in ('SystemRoot', 'TEMP', 'TMP', 'WINDIR')}
    p = subprocess.Popen([exe], cwd=exe.parent, env=env, stdin=subprocess.PIPE,
                         stdout=subprocess.PIPE)
    incoming = queue.Queue()
    ids = itertools.count(1)
    received = itertools.count(1)

    def read():
        for line in p.stdout:
            incoming.put(line)
        incoming.put(None)

    def send(kind, name, payload, **extra):
        mid = f'h:{next(ids)}'
        frame = dict(id=mid, kind=kind, name=name, payload=payload, **extra)
        p.stdin.write(json.dumps(frame).encode() + b'\n')
        p.stdin.flush()
        return mid

    def receive(name, reply=None):
        raw = incoming.get(timeout=3 if reply else 5)
        assert raw, (name, 'EOF', p.poll())
        msg = json.loads(raw.decode('utf8'))
        assert msg['name'] == name and msg['id'] == f'p:{next(received)}'
        assert 'sessionId' not in msg
        if reply:
            assert msg['kind'] == 'result' and msg['replyTo'] == reply
        else:
            assert msg['kind'] == 'command' and msg['timeoutMs'] == 5000
        print(key, name, msg['id'], reply or '')
        return msg['payload']

    def call(name, **payload):
        return receive(name, send('command', name, payload, timeoutMs=3000))

    try:
        threading.Thread(target=read, daemon=True).start()
        hello = receive('plugin.hello')
        assert (hello['id'], hello['role'], hello['version']) == (key, role, '0.0.1')
        assert (hello['protocolMajor'], hello['protocolMinor']) == (1, 1)
        caps = hello['capabilities']
        if key == 'atom':
            assert caps == ['events.initialSnapshot']
        send('result', 'plugin.hello', dict(instanceId=str(uuid.uuid4()), protocolMajor=1,
             protocolMinor=1, capabilities=caps), replyTo='p:1')
        if key == 'moss':
            desc = call('provider.describe')
            assert all(desc[k] == hello[k] for k in ('id', 'version', 'protocolMajor', 'protocolMinor', 'capabilities'))
            assert desc['configSchema']
        else:
            topics = receive('events.subscribe')['topics']
            assert sorted(topics) == sorted(('session.state provider.connection audio.level '
                'caption.changed tools.count wake.detected audio.output.level').split())
            print(topics)
            send('result', 'events.subscribe', dict(topics=topics, sessionId=None, revision=7,
                 snapshot={'session.state': {'state': 'idle'}}), replyTo='p:2')
            assert call('plugin.ping') == {}
            events = [('wake.detected', {}), ('session.state', dict(state='starting')),
                      ('session.state', dict(state='listening')),
                      ('session.state', dict(state='thinking', responseId='r1')),
                      ('session.state', dict(state='speaking', responseId='r1')),
                      ('audio.output.level', dict(level=0.6))]
            seq = {}
            for revision, (topic, body) in enumerate(events, 8):
                seq[topic] = seq.get(topic, 0) + 1
                send('event', topic, body, revision=revision, seq=seq[topic],
                     **({} if revision == 8 else {'sessionId': 'synthetic'}))
                print(revision, topic)
        assert call('plugin.ping') == {}
        assert call('plugin.shutdown', reason='offline') == {}
        assert p.wait(timeout=3) == 0 and incoming.get(timeout=1) is None
        print(key, 'PASS exit=0')
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()
        p.stdin.close()
        p.stdout.close()


probe('moss', 'provider')
probe('atom', 'animation')
