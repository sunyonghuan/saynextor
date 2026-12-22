"""Measure Local's voice path using disk audio, loopback SSE and real online TTS.
Run from repository root: python -B tests/Integration/LocalCore/voice_latency.py EXE WAV
Only a fixed greeting is sent to TTS; no saved credentials or microphone needed.
"""
import argparse
import json
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from voice_e2e import Host, wav_to_raw


class LoopbackModel(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if not self.path.endswith('/chat/completions') or not req.get('stream'):
            self.send_error(400)
            return
        self.server.arrivals.append(time.perf_counter())
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream')
        self.end_headers()
        for delta, finish in [({'role': 'assistant', 'content': '你好。'}, None), ({}, 'stop')]:
            part = dict(id='chatcmpl-test', object='chat.completion.chunk', created=1, model=req['model'],
                        choices=[dict(index=0, delta=delta, finish_reason=finish)])
            self.wfile.write(('data: ' + json.dumps(part) + '\n\n').encode())
        self.wfile.write(b'data: [DONE]\n\n')
        self.wfile.flush()


class TimedFrames(list):
    def append(self, frame):
        frame['_received'] = time.perf_counter()
        super().append(frame)


def measure(host, server, turns):
    hello = host.wait(lambda f: f['name'] == 'plugin.hello')
    host.reply(hello, dict(instanceId='latency', protocolMajor=1, protocolMinor=1, capabilities=[]))
    with host.lock:
        host.frames = TimedFrames(host.frames)
    cfg = dict(llmProtocol='deepseek', apiKey='offline-probe', llmModel='deepseek-chat',
               llmBaseUrl=f'http://127.0.0.1:{server.server_port}/v1')
    sid = 'latency-' + str(time.time_ns())
    before = time.perf_counter()
    start = host.call('session.start', dict(config=cfg, mode='voice', inputDeviceId='default', outputDeviceId='default'),
                      session=sid, timeout=30000, wait=35)
    if start['kind'] != 'result':
        raise RuntimeError(start['payload'].get('code'))
    after = start['_received']
    print('start_ms', round(1000 * (after - before)))
    print('turn stt_to_thinking thinking_to_http http_to_first_sentence sentence_to_speaking stt_to_speaking (ms)')
    for i in range(turns):
        def mark(name, pred):
            f = host.wait(lambda f: f.get('_received', 0) > after and (f['name'] == 'session.ended' or
                          (f['name'] == name and pred(f['payload']))), 40)
            if f['name'] == 'session.ended':
                raise RuntimeError(f['payload'].get('reason'))
            return f['_received']

        stt = mark('caption.changed', lambda p: p['final'] and p['segmentId'].startswith('user:'))
        thinking = mark('session.state', lambda p: p['state'] == 'thinking')
        sentence = mark('caption.changed', lambda p: p['segmentId'].startswith('assistant:') and not p['final'])
        speaking = mark('session.state', lambda p: p['state'] == 'speaking')
        after = mark('session.state', lambda p: p['state'] == 'listening')
        if len(server.arrivals) != i + 1:
            raise RuntimeError('expected one loopback model request per turn')
        http = server.arrivals[i]
        print(i + 1, *(round(x * 1000) for x in (thinking-stt, http-thinking, sentence-http,
                                                 speaking-sentence, speaking-stt)), flush=True)
    stop = host.call('session.stop', {'reason': 'probe'}, session=sid)
    if not stop['payload'].get('released'):
        raise RuntimeError('session did not release')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('exe', type=Path)
    ap.add_argument('wav')
    ap.add_argument('--turns', type=int, default=3, choices=range(1, 11))
    args = ap.parse_args()
    with tempfile.TemporaryDirectory(dir='temp') as work, ThreadingHTTPServer(('127.0.0.1', 0), LoopbackModel) as server:
        Path(work, 'sdlaudio-in.raw').write_bytes((wav_to_raw(args.wav) + bytes(96000)) * args.turns)
        server.arrivals = []
        host = Host(str(args.exe.resolve()), work)
        thread = threading.Thread(target=server.serve_forever)
        thread.start()
        try:
            measure(host, server, args.turns)
        finally:
            server.shutdown()
            thread.join()
            if host.proc.poll() is None:
                try:
                    host.call('plugin.shutdown', {'reason': 'probe'}, wait=10)
                    host.proc.wait(10)
                finally:
                    if host.proc.poll() is None:
                        host.proc.kill()
                        host.proc.wait()
        return host.proc.returncode


if __name__ == '__main__':
    sys.exit(main())
