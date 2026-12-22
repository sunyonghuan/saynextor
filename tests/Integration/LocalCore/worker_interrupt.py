"""Stop an active Worker request, then confirm next turn is not contaminated by late frames."""
import json
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from voice_e2e import Host, wav_to_raw


class ScriptedModel(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        self.server.roles.append([m['role'] for m in req['messages']])
        if len(self.server.roles) == 1:
            self.server.pending.set()
            self.connection.settimeout(5)
            try:
                if not self.connection.recv(1):
                    self.server.cancelled.set()
            except ConnectionResetError:
                self.server.cancelled.set()
            return
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        for delta, finish in [({'role': 'assistant', 'content': '。'}, None), ({}, 'stop')]:
            chunk = dict(id='chatcmpl-test', object='chat.completion.chunk', created=1, model=req['model'],
                         choices=[dict(index=0, delta=delta, finish_reason=finish)])
            self.wfile.write(('data: ' + json.dumps(chunk) + '\n\n').encode())
        self.wfile.write(b'data: [DONE]\n\n')


def run(host, server):
    hello = host.wait(lambda f: f['name'] == 'plugin.hello')
    host.reply(hello, dict(instanceId='probe', protocolMajor=1, protocolMinor=1, capabilities=[]))
    cfg = dict(apiKey='offline-probe', llmProtocol='deepseek', llmBaseUrl=f'http://127.0.0.1:{server.server_port}/v1')
    sid = 'interrupt-1'
    start = host.call('session.start', dict(config=cfg, mode='voice', inputDeviceId='default', outputDeviceId='default'),
                      session=sid, timeout=30000, wait=35)
    assert start['kind'] == 'result', start['payload']
    try:
        first = host.wait(lambda f: f['name'] == 'session.state' and f['payload']['state'] == 'thinking', 25)
        assert server.pending.wait(4)
        ack = host.call('session.interrupt', {'responseId': first['payload']['responseId']}, session=sid)
        assert ack['kind'] == 'result' and ack['payload']['state'] == 'listening'
        assert server.cancelled.wait(5), 'HTTP request was not cancelled'
        host.wait(lambda f: f['name'] == 'caption.changed' and f['payload']['final'] and
                  f['payload']['segmentId'].startswith('assistant:'), 25)
        assert server.roles == [['system', 'user'], ['system', 'user']], server.roles
        assert [e['payload']['text'] for e in host.events('caption.changed')
                if e['payload']['segmentId'].startswith('assistant:')] == ['。']
        print('PASS interrupt, upstream cancellation and clean second turn')
    finally:
        assert host.call('session.stop', {'reason': 'test'}, session=sid)['payload']['released']
        host.call('plugin.shutdown', {'reason': 'test'})
        assert host.proc.wait(10) == 0


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(dir='temp') as work, ThreadingHTTPServer(('127.0.0.1', 0), ScriptedModel) as server:
        server.roles = []
        server.pending = threading.Event()
        server.cancelled = threading.Event()
        threading.Thread(target=server.serve_forever, daemon=True).start()
        Path(work, 'sdlaudio-in.raw').write_bytes((wav_to_raw(sys.argv[2]) + bytes(96000)) * 2)
        host = Host(str(Path(sys.argv[1]).resolve()), work)
        try:
            run(host, server)
        finally:
            if host.proc.poll() is None:
                host.proc.kill()
                host.proc.wait()
            server.shutdown()
