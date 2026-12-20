import json,subprocess,sys,time
from pathlib import Path
exe=str(Path('outputs/notes-publish/out/notes.tools.exe').resolve())
data=Path('outputs/notes-publish/out/data')
import shutil
if data.exists(): shutil.rmtree(data)
p=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
def send(o): p.stdin.write((json.dumps(o,ensure_ascii=False)+'\n').encode());p.stdin.flush()
hid=[0]
def cmd(name,payload,sid=None,timeout=5000):
    hid[0]+=1;i=f'h:{hid[0]}'
    f={'kind':'command','name':name,'payload':payload,'timeoutMs':timeout}
    if sid:f['sessionId']=sid
    f['id']=i;send(f);return i
def recv():
    line=p.stdout.readline()
    if not line: raise SystemExit('EOF from plugin; stderr='+p.stderr.read().decode(errors='replace'))
    return json.loads(line)
def wait_reply(rid):
    while True:
        f=recv()
        if f.get('replyTo')==rid:return f
results=[]
def check(label,cond,extra=''):
    results.append((label,cond));print(('PASS ' if cond else 'FAIL ')+label+('  '+str(extra) if extra else ''))
f=recv();check('hello first frame',f['kind']=='command' and f['name']=='plugin.hello' and f['payload']['role']=='tools' and f['payload']['id']=='notes',f['payload'])
send({'kind':'result','name':'plugin.hello','replyTo':f['id'],'id':'h:1','payload':{'instanceId':'t1','protocolMajor':1,'protocolMinor':1,'capabilities':[]}})
f=recv();check('catalog after hello',f['kind']=='command' and f['name']=='tools.catalog' and f['payload']['revision']==1,f['payload'].get('revision'))
items={i['name']:i for i in f['payload']['items']}
check('catalog has 5 tools',set(items)=={'write','append','read','delete','list'},sorted(items))
check('write schema additionalProperties=false',items['write']['inputSchema']['additionalProperties'] is False and items['write']['inputSchema']['required']==['name','text'])
send({'kind':'result','name':'tools.catalog','replyTo':f['id'],'id':'h:2','payload':{'revision':1}})
rid=cmd('plugin.ping',{});f=wait_reply(rid);check('ping ok',f['kind']=='result' and f['payload']=={})
rid=cmd('tool.invoke',{'callId':'c1','name':'write','arguments':{'name':'diary/2026-12-20.md','text':'今天开始测试工具插件。\n'}},'s1')
f=wait_reply(rid);check('write ok',f['kind']=='result' and f['sessionId']=='s1' and f['payload']['callId']=='c1' and f['payload']['value']['name']=='diary/2026-12-20.md',f['payload'])
check('file created on disk',(data/'diary/2026-12-20.md').exists())
rid=cmd('tool.invoke',{'callId':'c2','name':'append','arguments':{'name':'diary/2026-12-20.md','text':'第二行。'}},'s1')
f=wait_reply(rid);check('append ok',f['kind']=='result' and f['payload']['value']['appended'] is True)
rid=cmd('tool.invoke',{'callId':'c3','name':'read','arguments':{'name':'diary/2026-12-20.md'}},'s1')
f=wait_reply(rid);check('read ok',f['kind']=='result' and f['payload']['value']['text']=='今天开始测试工具插件。\n第二行。' and f['payload']['value']['truncated'] is False,f['payload'])
rid=cmd('tool.invoke',{'callId':'c4','name':'read','arguments':{'name':'diary/2026-12-20.md','limit':5}},'s1')
f=wait_reply(rid);check('read truncated',f['kind']=='result' and f['payload']['value']['truncated'] is True and len(f['payload']['value']['text'])==5)
rid=cmd('tool.invoke',{'callId':'c5','name':'list','arguments':{}},'s1')
f=wait_reply(rid);check('list 1 file',f['kind']=='result' and f['payload']['value']['count']==1)
rid=cmd('tool.invoke',{'callId':'c6','name':'delete','arguments':{'name':'diary/2026-12-20.md'}},'s1')
f=wait_reply(rid);check('delete ok',f['kind']=='result' and f['payload']['value']['deleted'] is True)
check('file removed',not (data/'diary/2026-12-20.md').exists())
check('empty dir pruned',not (data/'diary').exists())
rid=cmd('tool.invoke',{'callId':'c7','name':'delete','arguments':{'name':'diary/2026-12-20.md'}},'s1')
f=wait_reply(rid);check('delete missing -> false',f['kind']=='result' and f['payload']['value']['deleted'] is False)
rid=cmd('tool.invoke',{'callId':'c8','name':'read','arguments':{'name':'nope.txt'}},'s1')
f=wait_reply(rid);check('read missing -> tool_not_found',f['kind']=='error' and f['payload']['code']=='tool_not_found' and f['payload']['retryable'] is False,f['payload'])
for bad in ['../x.txt','a/../../x.txt','/abs.txt','C:\\x.txt','a\\b.txt','a//b.txt','a/./b.txt','a/../b.txt']:
    rid=cmd('tool.invoke',{'callId':'c9','name':'write','arguments':{'name':bad,'text':'x'}},'s1')
    f=wait_reply(rid);check(f'traverse rejected: {bad!r}',f['kind']=='error' and f['payload']['code']=='invalid_argument')
check('nothing escaped sandbox',not (Path('outputs/notes-publish/out/x.txt').exists()))
rid=cmd('tool.invoke',{'callId':'c10','name':'rm_rf','arguments':{}},'s1')
f=wait_reply(rid);check('unknown tool -> tool_not_found',f['kind']=='error' and f['payload']['code']=='tool_not_found')
rid=cmd('bogus.method',{});f=wait_reply(rid);check('unknown method -> unsupported_method',f['kind']=='error' and f['payload']['code']=='unsupported_method')
rid=cmd('tools.catalog',{'revision':2,'items':[]});f=wait_reply(rid);check('host->tools.catalog -> unsupported_method',f['kind']=='error' and f['payload']['code']=='unsupported_method')
r1=cmd('tool.invoke',{'callId':'o1','name':'write','arguments':{'name':'a.txt','text':'A'}},'s1')
r2=cmd('tool.invoke',{'callId':'o2','name':'write','arguments':{'name':'b.txt','text':'B'}},'s1')
got={}
while len(got)<2:
    f=recv();got[f['replyTo']]=f['payload']['callId']
check('out-of-order matched',got=={r1:'o1',r2:'o2'},got)
send({'kind':'event','name':'rpc.cancel','id':'h:900','seq':1,'payload':{'requestId':'h:999'}})
rid=cmd('plugin.ping',{});f=wait_reply(rid);check('alive after cancel for unknown id',f['kind']=='result')
rid=cmd('plugin.shutdown',{'reason':'shutdown'});f=wait_reply(rid);check('shutdown ack',f['kind']=='result')
t=time.time();code=p.wait(timeout=5);check('exits 0 promptly',code==0 and time.time()-t<3,f'code={code} in {time.time()-t:.2f}s')
err=p.stderr.read().decode(errors='replace');check('stderr empty',err=='',err[:200])
p2=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
f=json.loads(p2.stdout.readline());p2.stdin.close();code=p2.wait(timeout=5);check('EOF after hello -> exit 0',code==0,f'code={code}')
p3=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
p3.stdin.close();code=p3.wait(timeout=5);check('EOF immediately -> exit 0',code==0,f'code={code}')
fails=[l for l,c in results if not c]
print(f'\n{len(results)-len(fails)}/{len(results)} passed');sys.exit(1 if fails else 0)
