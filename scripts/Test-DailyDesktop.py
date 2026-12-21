"""本机桌面检查：只操作本次副本；强制收尾不代表托盘正常退出。"""
import csv,hashlib,os,shutil,tempfile,subprocess,json,time
from pathlib import Path
import win32gui as w, win32process as wp,win32api,psutil
from win32com.shell import shell,shellcon
import comtypes.client as c
u=c.GetModule('UIAutomationCore.dll')
ui=c.CreateObject(u.CUIAutomation,interface=u.IUIAutomation)
def check(x):
    if not x: raise RuntimeError('check failed')
def windows(pid):
    a=[]
    def visit(h,_):
        if wp.GetWindowThreadProcessId(h)[1]==pid:
            a.append((h,w.GetWindowText(h),w.GetClassName(h),w.IsWindowVisible(h)))
    w.EnumWindows(visit,None)
    return a
def visible(pid): return [(a,t) for a,t,_,v in windows(pid) if v]
def elements(h):
    r=ui.ElementFromHandle(h)
    arr=r.FindAll(4,ui.CreateTrueCondition())
    return [arr.GetElement(i) for i in range(arr.Length) if arr.GetElement(i).CurrentProcessId==p.pid]
def pattern(e,i,k):
    check(p.poll() is None and e.CurrentProcessId==p.pid)
    return e.GetCurrentPattern(i).QueryInterface(k)
def choose(h):
    nav=next(e for e in elements(h) if e.CurrentName=='动画表现' and e.CurrentControlType==50000)
    pattern(nav,10000,u.IUIAutomationInvokePattern).Invoke()
    time.sleep(.6)
    combo=next(e for e in elements(h) if e.CurrentName=='动画选择' and e.CurrentControlType!=50020)
    pattern(combo,10005,u.IUIAutomationExpandCollapsePattern).Expand()
    time.sleep(.5)
    item=next(e for a,_,_,v in windows(p.pid) if v for e in elements(a) if (e.CurrentName or '').startswith('微元 Atom') and e.CurrentControlType==50007)
    pattern(item,10010,u.IUIAutomationSelectionItemPattern).Select()
base=Path(__file__).resolve().parents[1]/'outputs/bundle-portable-win-x64-20261220-110440-970'
manifest=base/'inventory.csv'
digest=lambda f: hashlib.sha256(f.read_bytes()).hexdigest().upper()
check(digest(manifest)=='53B09C81CC0C82D828D49DC2EB044036088E3D51B13AA1E8C77D48CAAFB18480')
rows=list(csv.DictReader(manifest.open(encoding='utf-8-sig')))
check(len(rows)==19)
with tempfile.TemporaryDirectory(prefix='SaynextorDaily-') as tmp:
    app=Path(tmp)/'Saynextor'
    local=app/'data/plugins'
    for row in rows:
        src=base/'Saynextor'/row['Path']
        dst=app/row['Path']
        check(src.resolve()==src and digest(src)==row['SHA256'])
        dst.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(src,dst)
        check(digest(dst)==row['SHA256'])
    exe=app/'Saynextor.exe'
    ver=win32api.GetFileVersionInfo(str(exe),'\\')
    expected=list(map(int,(json.loads((app/'plugins/atom/plugin.json').read_text(encoding='utf-8'))['version']+'.0').split('.')))
    want=((expected[0]<<16)|expected[1],(expected[2]<<16)|expected[3])
    print(tmp,'19/19',ver['FileVersionMS'],ver['FileVersionLS'],'expected',want)
    check((ver['FileVersionMS'],ver['FileVersionLS'])==want)
    pref=app/'settings/settings.json'
    check(not pref.exists())
    env={k:v for k,v in os.environ.items() if k.upper() in ('SYSTEMROOT','WINDIR','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA','COMSPEC')}
    env['PATH']=os.environ['SystemRoot']+'\\System32'
    seeded=False
    for n in (1,2):
        cwd=Path(tmp)/str(n)
        cwd.mkdir()
        check(local.is_absolute() and not os.path.lexists(local) and not any(cwd.iterdir()))
        p=subprocess.Popen([str(exe)],cwd=cwd,env=env)
        atom=None
        try:
            time.sleep(3)
            proc=psutil.Process(p.pid)
            print(n,p.pid,proc.cwd(),visible(p.pid))
            h=next(a for a,t,_,v in windows(p.pid) if v and t=='Saynextor')
            if n==1:
                try: choose(h)
                except Exception as err:
                    print('UIA item unavailable; target focused Select',repr(err))
                    combo=next(e for e in elements(h) if e.CurrentName=='动画选择' and e.CurrentControlType==50003)
                    combo.SetFocus()
                    time.sleep(.25)
                    for key in [40,13]:
                        check(p.poll() is None and wp.GetWindowThreadProcessId(h)[1]==p.pid )
                        if not combo.CurrentHasKeyboardFocus: break
                        w.PostMessage(h,256,key,1)
                        w.PostMessage(h,257,key,0xc0000001)
                        time.sleep(.25)
            time.sleep(2)
            if n==2: check(pref.exists())
            if pref.exists():
                d=json.loads(pref.read_bytes())
                print('prefs',d['animationId'],d['standby'],d['wakeConsent'],len(d['voice']),d.get('providerId'))
                check(d['animationId']=='atom' and not d['standby'] and not d['wakeConsent'] and not d['voice'] and not d.get('providerId'))
            print('children',[(x.pid,x.name()) for x in proc.children()])
            for x in proc.children():
                if Path(x.exe()).samefile(app/'plugins/atom/win-x64/atom.animation.exe'):
                    atom=x
                    print('atom',x.pid,visible(x.pid))
            if pref.exists(): check(atom and any(t=='微元 · Atom' for _,t in visible(atom.pid)))
            check(wp.GetWindowThreadProcessId(h)[1]==p.pid and p.poll() is None)
            w.PostMessage(h,16,0,0)
            time.sleep(2)
            check(p.poll() is None and not visible(p.pid))
            if atom: check(atom.is_running() and visible(atom.pid))
            print('close',p.poll(),visible(p.pid),atom and atom.is_running(),atom and visible(atom.pid))
        finally:
            if not atom and p.poll() is None:
                atom=next((x for x in psutil.Process(p.pid).children() if Path(x.exe()).samefile(app/'plugins/atom/win-x64/atom.animation.exe')),None)
            if p.poll() is None:
                print('forced cleanup',p.pid)
                p.kill();p.wait(5)
            if atom:
                try: atom.wait(6)
                except psutil.TimeoutExpired:
                    print('forced atom cleanup');atom.kill();atom.wait(5)
                print('atom gone',not atom.is_running())
        check(not (cwd/'settings').exists())
        print('host exit',p.returncode,'cwd contents',[x.name for x in cwd.iterdir()])
        if n==1 and not pref.exists():
            seeded=True
            print('fallback seed')
            pref.write_text('{"animationId":"atom","voice":{},"standby":false,"wakeConsent":false}',encoding='utf8')


    print('preference source:', 'seed' if seeded else 'UI')
    if seeded: raise SystemExit(2)
