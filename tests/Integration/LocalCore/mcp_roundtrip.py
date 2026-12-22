"""Real MCP worker, isolated stdio server. Repeat with a warm catalog."""
import json
import os
import sys
import tempfile
import time
from pathlib import Path
from voice_e2e import Host


def serve():
    for line in sys.stdin:
        req = json.loads(line)
        if 'id' not in req:
            continue
        if req['method'] == 'initialize':
            result = dict(protocolVersion='2024-11-05', capabilities={'tools': {}}, serverInfo=dict(name='test', version='1'))
        elif req['method'] == 'tools/list':
            result = dict(tools=[dict(name='echo', description='Echo', inputSchema={'type': 'object'})])
        else:
            assert req['method'] == 'tools/call' and req['params']['name'] == 'echo'
            result = dict(content=[dict(type='text', text='probe-963')])
        print(json.dumps(dict(jsonrpc='2.0', id=req['id'], result=result)), flush=True)


def probe(exe, work):
    host = Host(exe, work)
    try:
        hello = host.wait(lambda f: f['name'] == 'plugin.hello')
        host.reply(hello, dict(instanceId='test', protocolMajor=1, protocolMinor=1, capabilities=[]))
        catalog = host.wait(lambda f: f['name'] == 'tools.catalog')
        host.reply(catalog, dict(revision=catalog['payload']['revision']))
        name = catalog['payload']['items'][0]['name']
        assert name == 'mcp_4_demo_echo'
        for i in range(2):
            time.sleep(0.05 if i == 0 else 1)
            out = host.call('tool.invoke', dict(name=name, callId='c'+str(i), arguments={}), session='demo')
            assert out['kind'] == 'result', out['payload']
            assert out['payload']['value']['content'][0]['text'] == 'probe-963'
        host.call('plugin.shutdown', {'reason': 'test'})
        assert host.proc.wait(10) == 0
    finally:
        if host.proc.poll() is None:
            host.proc.kill()
            host.proc.wait()


if __name__ == '__main__':
    if sys.argv[1] == '--server':
        serve()
    else:
        with tempfile.TemporaryDirectory(dir='temp') as work:
            root = Path(work).resolve()
            os.environ['SAYNEXTOR_DATA_ROOT'] = str(root)
            cfg = root / 'data' / 'mcp'
            cfg.mkdir(parents=True)
            (cfg / 'demo.json').write_text(json.dumps(dict(Version=1, Id='demo', DisplayName='Demo', Enabled=True,
                Transport='stdio', Command=sys.executable, Arguments=['-B', str(Path(__file__).resolve()), '--server'])))
            for phase in ('cold', 'warm'):
                probe(str(Path(sys.argv[1]).resolve()), str(root))
                assert (root / 'data/mcp-cache/catalog-cache.json').exists()
                print('PASS MCP', phase, 'immediate and delayed tools/call')
