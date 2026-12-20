"""Windows desktop integration: python AtomHost.py <published atom.animation.exe>"""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[3]


def patch(path, old, new):
    text = path.read_text(encoding='utf-8')
    if text.count(old) != 1:
        raise ValueError(f'Unexpected source: {path}: {old}')
    path.write_text(text.replace(old, new), encoding='utf-8')


PROBE = r'''
using System.Diagnostics;
using Netor.Seenextor.PluginRuntime;
namespace Netor.Seenextor.App;
internal sealed partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr handle);
    static IntPtr VisibleWindow(Process child)
    {
        foreach (ProcessThread thread in child.Threads)
        {
            IntPtr visible = IntPtr.Zero;
            EnumThreadWindows(thread.Id, (h, _) => {
                if (IsWindowVisible(h)) visible = h;
                return true;
            }, IntPtr.Zero);
            if (visible != IntPtr.Zero) return visible;
        }
        throw new Exception("No visible Atom window");
    }
    delegate bool Callback(IntPtr handle, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumThreadWindows(int thread, Callback callback, IntPtr data);
    private async Task VerifyHost()
    {
        var seen = new HashSet<string>();
        var ids = new HashSet<int>();
        try
        {
            if (_settings.DirectoryPath != Path.Combine(AppContext.BaseDirectory, "settings") ||
                _catalog.Issues.Count != 0 || Prefs.Standby || Prefs.WakeConsent || Prefs.ProviderId != null || Prefs.Voice.Count != 0 ||
                Prefs.AnimationId != "atom" || _catalog.For("animation").Single().Id != "atom" ||
                _catalog.For("provider").Any()) throw new Exception("Isolation");
            Console.WriteLine($"host {Environment.ProcessId} {_settings.DirectoryPath}");
            for (int i = 0; i < 4; i++)
            {
                var timeout = Stopwatch.StartNew();
                while (animationPeer == null || seen.Contains(animationPeer.InstanceId))
                {
                    if (timeout.Elapsed.TotalSeconds > 13) throw new TimeoutException(_notice.Text);
                    await Task.Delay(25);
                }
                var peer = animationPeer;
                var child = peer.TestChild;
                if (!peer.FirstSnapshotWritten.IsCompletedSuccessfully || !ids.Add(child.Id) ||
                    !seen.Add(peer.InstanceId)) throw new Exception("Invalid restart");
                await Task.Delay(650);
                child.Refresh();
                Console.WriteLine($"ready {child.Id} {peer.InstanceId} hwnd={VisibleWindow(child)}");
                if (i == 0)
                {
                    Navigate(4);
                    Close();
                    await Task.Delay(300);
                    Console.WriteLine($"visible={IsVisible} tray={CanHideToTray()} closing={_closing}");
                }
                if (IsVisible || _closing || CanHideToTray() != true || _capture != null || child.HasExited)
                    throw new Exception("Background");
                if (Environment.GetEnvironmentVariable("CASE") == "exit") break;
                child.Kill(); // Only the retained Process returned by this peer's Process.Start.
                if (!await peer.Exited.WaitAsync(TimeSpan.FromSeconds(5))) throw new Exception("Exit");
            }
            if (seen.Count == 4)
            {
                await Task.Delay(9500);
                Console.WriteLine("budget checked");
                if (_notice.Text?.Contains("已停止自动重启") != true || PluginPeer.TestStarts != 4)
                    throw new Exception("Budget");
            }
            Console.WriteLine("verified");
        }
        catch (Exception error) { Console.WriteLine(error); }
        finally { exitRequested = true; Close(); }
    }
}
'''


def run(native, tmp):
    shutil.copy(ROOT/'Directory.Build.props', tmp)
    shutil.copytree(ROOT/'src/Host', tmp/'src/Host', ignore=shutil.ignore_patterns('obj', 'bin', 'settings'))
    app = tmp/'src/Host/Netor.Seenextor.App'
    peer = tmp/'src/Host/Netor.Seenextor.PluginRuntime/PluginPeer.cs'
    # Keep the production LocalSettings constructor; isolate only the user plugin root.
    patch(app/'MainWindow.cs', 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)',
          'Path.Combine(AppContext.BaseDirectory, "test-user")')
    patch(app/'VoiceUi.cs', 'bool complete = false;',
          'Opened += (_, _) => _ = VerifyHost(); bool complete = false;')
    (app/'Probe.cs').write_text(PROBE, encoding='utf-8')
    patch(peer, 'private readonly Process process;', '''private readonly Process process;
    public Process TestChild => process;
    public static int TestStarts;''')
    patch(peer, 'var child = Process.Start', '''Console.WriteLine($"start {Environment.TickCount64} {++TestStarts}");
        var child = Process.Start''')
    patch(peer, 'process.Dispose();', '''Console.WriteLine($"end {Environment.TickCount64} {process.Id} {process.ExitCode}");
            process.Dispose();''')
    out = tmp/'output'
    subprocess.run(['dotnet', 'build', app, '-c', 'Release', '--source', tmp,
                    '-p:NuGetAudit=false', '-o', out, '-v:q'], check=True)
    package = out/'plugins/atom'
    (package/'win-x64').mkdir(parents=True)
    shutil.copy(ROOT/'src/Animations/Atom/plugin.json', package)
    for dll in native.parent.glob('*.dll'):
        shutil.copy(dll, package/'win-x64')
    shutil.copy(native, package/'win-x64/atom.animation.exe')
    local = out/'settings'
    work = tmp/'work'
    work.mkdir()
    local.mkdir()
    (local/'plugins/invalid').mkdir(parents=True)
    (local/'settings.json').write_text('{"standby":false,"wakeConsent":false,"animationId":"atom"}')
    env = {k: os.environ[k] for k in ('SystemRoot', 'WINDIR', 'PATH', 'TEMP', 'TMP')}
    for case in ('exit', 'budget'):
        result = subprocess.run([out/'Seenextor.exe'], cwd=work, env=dict(env, CASE=case),
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=45)
        log = result.stdout.decode('utf-8', errors='replace')
        print(log.encode('ascii', 'backslashreplace').decode(), flush=True)
        result.check_returncode()
        if (work/'settings').exists():
            raise RuntimeError('Preferences created under working directory')
        rows = [s.split() for s in log.splitlines()]
        starts = [int(r[1]) for r in rows if r and r[0] == 'start']
        ends = [int(r[1]) for r in rows if r and r[0] == 'end']
        if 'verified' not in log or len(starts) != len(ends) or len(ends) != (1 if case == 'exit' else 4):
            raise RuntimeError(case)
        codes = [int(r[3]) for r in rows if r and r[0] == 'end']
        if case == 'exit' and codes != [0] or case == 'budget' and 0 in codes:
            raise RuntimeError(codes)
        for i, start in enumerate(starts[1:]):
            if start - ends[i] < 1000 << i:
                raise RuntimeError(f'early restart {start - ends[i]}')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as folder:
        run(Path(sys.argv[1]).resolve(strict=True), Path(folder))

