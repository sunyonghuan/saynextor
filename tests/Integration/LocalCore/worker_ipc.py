"""Direct Worker IPC v3 smoke test. No Runtime, real credentials, audio or external service."""
import json
import queue
import struct
import subprocess
import sys
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

LIMIT = 16 * 1024 * 1024
TOOL = dict(toolId='host.mcp_dprobe', namespace='host', displayName='mcp_dprobe', description='Read marker',
            inputSchemaJson='{"type":"object","properties":{"x":{"type":"integer"}},"required":["x"]}',
            executionTarget=1)


class Model(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        arrival = time.perf_counter()
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        messages = req['messages']
        names = [t['function']['name'] for t in req.get('tools', [])]
        self.server.observed.put((arrival, names, messages))
        if messages[-1]['content'] == 'hold':
            self.connection.settimeout(4)
            try:
                if not self.connection.recv(1):
                    self.server.cancelled.set()
            except ConnectionResetError:
                self.server.cancelled.set()
            except TimeoutError:
                pass
            return
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()

        def send(delta, finish=None):
            obj = dict(id='chatcmpl-test', object='chat.completion.chunk', created=1, model=req['model'],
                       choices=[dict(index=0, delta=delta, finish_reason=finish)])
            if finish:
                obj['usage'] = dict(prompt_tokens=12, completion_tokens=4, total_tokens=16)
            self.wfile.write(('data: ' + json.dumps(obj) + '\n\n').encode())
            self.wfile.flush()

        send({'role': 'assistant'})
        if names and messages[-1]['role'] == 'user':
            send({'tool_calls': [dict(index=0, id='probe-1', type='function',
                                      function=dict(name=names[0], arguments='{"x":7}'))]})
            send({}, 'tool_calls')
        else:
            send({'content': '你'})
            send({'content': '好。'})
            send({}, 'stop')
        self.wfile.write(b'data: [DONE]\n\n')


class Worker:
    def __init__(self, exe, port):
        self.conn = dict(providerId='local-llm', protocol='DeepSeek', baseUrl=f'http://127.0.0.1:{port}/v1',
                         apiKey='offline-probe')
        self.frames = queue.Queue()
        self.closed = set()
        self.late = 0
        self.read_error = None
        self.proc = subprocess.Popen([str(Path(exe).resolve())], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                     stderr=subprocess.DEVNULL)
        self.reader = threading.Thread(target=self.read)
        self.reader.start()

    def read(self):
        try:
            while head := self.proc.stdout.read(4):
                size, = struct.unpack('>I', head)
                if not 0 < size <= LIMIT:
                    raise ValueError('frame size')
                self.frames.put(json.loads(self.proc.stdout.read(size)))
        except Exception as exc:
            self.read_error = exc
        finally:
            self.frames.put({'type': 'eof'})

    def send(self, **frame):
        body = json.dumps(frame).encode()
        self.proc.stdin.write(struct.pack('>I', len(body)) + body)
        self.proc.stdin.flush()

    def invoke(self, messages, tools=False):
        key = dict(invocationId=uuid.uuid4().hex, generation=uuid.uuid4().hex)
        req = dict(invocationId=key['invocationId'], agentId='local-voice', providerId='local-llm',
                   modelId='deepseek-chat', messages=messages, tools=[TOOL] if tools else [], maxTokens=128)
        self.send(type='invoke', **key, connection=self.conn, request=req, maximumBufferedBlobBytes=1048576,
                  historyMessageCount=0)
        return key

    def events(self, key):
        events = []
        while True:
            f = self.frames.get(timeout=5)
            assert f['type'] == 'event', (f['type'], f.get('code'))
            if not all(f[k] == v for k, v in key.items()):
                assert (f["invocationId"], f["generation"]) in self.closed
                self.late += 1
                continue
            e = f['event']
            assert e['invocationId'] == key['invocationId']
            events.append(e)
            if e['type'] in ('invocation_completed', 'invocation_failed'):
                self.closed.add((key["invocationId"], key["generation"]))
                return events


def verify(w, server, started):
    w.send(type='hello', ipcVersion=3, protocol='DeepSeek', slug='deepseek', runtimeVersion='0.1.148')
    hello = w.frames.get(timeout=3)
    assert hello['type'] == 'hello.ok' and hello['ipcVersion'] == 3 and hello['slug'] == 'deepseek'
    print('handshake_ms', round(1000 * (time.perf_counter()-started)))
    w.send(type='ping', id='probe')
    assert w.frames.get(timeout=3) == dict(type='pong', id='probe')
    history = []
    for turn in range(3):
        history.append(dict(role='user', content=[dict(type='text', text=f'turn {turn}')]))
        start = time.perf_counter()
        events = w.events(w.invoke(history))
        assert events[-1]['type'] == 'invocation_completed', events[-1].get('error', {}).get('code')
        arrival, names, sent = server.observed.get(timeout=2)
        assert not names and len(sent) == len(history)
        reply = ''.join(e['delta'] for e in events if e['type'] == 'text_delta')
        assert reply == '你好。'
        history.append(dict(role='assistant', content=[dict(type='text', text=reply)]))
        print('turn', turn+1, 'invoke_to_http_ms', round((arrival-start)*1000, 1))
    msgs = [dict(role='user', content=[dict(type='text', text='marker')])]
    events = w.events(w.invoke(msgs, True))
    _, names, _ = server.observed.get(timeout=2)
    assert names == ['mcp_dprobe'], names
    call, = [e for e in events if e['type'] == 'tool_call_complete']
    assert json.loads(call['argumentsJson']) == {'x': 7} and call['callId'] == 'probe-1'
    assert call['name'] == names[0] and call['toolId'] == TOOL['toolId'], call
    ids = dict(callId=call['callId'], toolId=call['toolId'])
    msgs += [dict(role='assistant', content=[dict(type='tool_call', **ids, name=call['name'], arguments={'x': 7})]),
             dict(role='tool', content=[dict(type='tool_result', **ids, success=True,
                                             content=[dict(type='text', text='probe-963')])])]
    result = w.events(w.invoke(msgs, True))
    _, names, sent = server.observed.get(timeout=2)
    assert sent[-1]['role'] == 'tool' and 'probe-963' in str(sent[-1]) and sent[-1]['tool_call_id'] == 'probe-1'
    assert result[-1]['type'] == 'invocation_completed'
    print('PASS streamed text, history, single declared tool and result')
    key = w.invoke([dict(role='user', content=[dict(type='text', text='hold')])])
    server.observed.get(timeout=3)
    w.closed.add((key['invocationId'], key['generation']))
    w.send(type='cancel', **key)
    assert server.cancelled.wait(5), 'upstream HTTP request did not close'
    events = w.events(w.invoke(history[:1]))
    assert events[-1]['type'] == 'invocation_completed'
    print('PASS cancellation; post-cancel invocation completed')
    w.send(type='ping', id='last')
    while True:
        f = w.frames.get(timeout=3)
        if f == dict(type='pong', id='last'):
            break
        assert f['type'] == 'event' and (f['invocationId'], f['generation']) in w.closed
        w.late += 1
    print('ignored closed-generation frames', w.late)


if __name__ == '__main__':
    with ThreadingHTTPServer(('127.0.0.1', 0), Model) as server:
        server.observed = queue.Queue()
        server.cancelled = threading.Event()
        thread = threading.Thread(target=server.serve_forever)
        thread.start()
        try:
            start = time.perf_counter()
            worker = Worker(sys.argv[1], server.server_port)
            try:
                verify(worker, server, start)
                worker.send(type='shutdown')
                assert worker.proc.wait(2) == 0
                worker.reader.join(2)
                assert not worker.reader.is_alive() and worker.read_error is None, worker.read_error
                print('PASS shutdown')
            finally:
                if worker.proc.poll() is None:
                    worker.proc.kill()
                    worker.proc.wait()
                worker.reader.join()
        finally:
            server.shutdown()
            thread.join()
