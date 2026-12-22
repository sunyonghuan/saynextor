"""Isolated local voice -> direct Worker -> scripted DeepSeek/OpenAI SSE -> fake host tool roundtrip."""
import json
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from voice_e2e import Host, wav_to_raw


class Model(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def respond_openai(self, req):
        assert self.path == '/v1/responses'
        names = [x['name'] for x in req.get('tools', [])]
        self.server.snapshots.append(names)
        results = [m for m in req['input'] if m.get('type') == 'function_call_output']
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()

        def send(kind, **kwargs):
            packet = dict(type=kind, **kwargs)
            self.wfile.write((f'event: {kind}\ndata: ' + json.dumps(packet) + '\n\n').encode())

        if len(results) < 2 and names:
            item = dict(type='function_call', name='mcp_dprobe', arguments='{"x":7}',
                        call_id=f'call_{len(results)}', id=f'fc_{len(results)}', status='completed')
            send('response.output_item.done', item=item, output_index=0)
        else:
            if not names and self.server.received.is_set():
                self.server.removed.set()
            if len(results) == 2 and all('probe-963' in str(m) for m in results):
                self.server.received.set()
            send('response.output_text.delta', delta='。', output_index=0, content_index=0)
        send('response.completed', response={'id': 'resp_1', 'status': 'completed', 'output': []})

    def do_POST(self):
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if self.server.protocol == 'openai':
            return self.respond_openai(req)
        tools = [x['function']['name'] for x in req.get('tools', [])]
        self.server.snapshots.append(tools)
        alias = next((name for name in tools if name == 'mcp_dprobe'), None)
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()

        def send(delta, reason=None):
            packet = dict(id='chatcmpl-test', object='chat.completion.chunk', created=1, model=req['model'],
                          choices=[dict(index=0, delta=delta, finish_reason=reason)])
            self.wfile.write(('data: ' + json.dumps(packet) + '\n\n').encode())

        send({'role': 'assistant'})
        results = [m for m in req['messages'] if m['role'] == 'tool']
        if self.server.received.is_set() and not alias:
            self.server.removed.set()
        if len(results) >= 2 or not alias:
            if results:
                if len(results) == 2 and all('probe-963' in str(m) for m in results):
                    self.server.received.set()
                else:
                    print('unexpected tool result')
            send({'content': '。'})
            send({}, 'stop')
        else:
            send({'tool_calls': [dict(index=0, id=f'call_probe_{time.time_ns()}', type='function',
                                      function=dict(name=alias, arguments='{"x":7}'))]})
            send({}, 'tool_calls')
        self.wfile.write(b'data: [DONE]\n\n')


def run(host, server):
    sid = 'voice-probe-' + str(time.time_ns())
    hello = host.wait(lambda f: f['name'] == 'plugin.hello')
    host.reply(hello, dict(instanceId='test', protocolMajor=1, protocolMinor=1, capabilities=[]))
    item = dict(name='mcp.probe', description='Read test marker', inputSchema=dict(
        type='object', properties={'x': {'type': 'integer'}}, required=['x']))
    catalog = dict(revision=1, items=[item])
    assert host.call('session.tools', catalog)['payload'] == {'revision': 1}
    assert host.call('session.tools', catalog)['payload']['code'] == 'conflict'
    assert host.call('session.tools', dict(revision=2, items=[dict(item, name='host.forbidden')]))['kind'] == 'error'
    cfg = dict(apiKey='offline-probe', llmProtocol=server.protocol, llmBaseUrl=f'http://127.0.0.1:{server.server_port}/v1', llmModel='deepseek-chat')
    start = host.call('session.start', dict(config=cfg, mode='voice', inputDeviceId='default', outputDeviceId='default'),
                      session=sid, timeout=30000, wait=35)
    assert start['kind'] == 'result', start['payload']
    try:
        seen = set()
        for _ in range(2):
            f = host.wait(lambda f: f['name'] in ('tool.request', 'session.ended') and f['id'] not in seen, 24)
            seen.add(f['id'])
            assert f['name'] == 'tool.request', f['payload']
            assert f['sessionId'] == sid and f['payload']['name'] == item['name'] and f['payload']['arguments'] == {'x': 7}
            assert host.call('plugin.ping', {})['kind'] == 'result'
            host.reply(f, dict(callId=f['payload']['callId'], value={'marker': 'probe-963'}))
        assert server.received.wait(10), 'result not returned to model'
        assert host.call('session.tools', dict(revision=2, items=[]))['payload'] == {'revision': 2}
        assert server.removed.wait(22), 'removed tool still visible or second turn failed'
        assert server.snapshots == [['mcp_dprobe']] * 3 + [[]], server.snapshots
        print('PASS catalog, two callbacks, ping, results and next-turn removal')
    finally:
        print('states', [e['payload']['state'] for e in host.events('session.state')])
        assert host.call('session.stop', {'reason': 'test'}, session=sid)['payload']['released']
        host.call('plugin.shutdown', {'reason': 'test'})
        assert host.proc.wait(10) == 0


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(dir='temp') as work, ThreadingHTTPServer(('127.0.0.1', 0), Model) as server:
        server.protocol = sys.argv[3] if len(sys.argv) > 3 else 'deepseek'
        server.snapshots = []
        server.received = threading.Event()
        server.removed = threading.Event()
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
