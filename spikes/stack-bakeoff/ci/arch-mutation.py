import subprocess, shutil, os, sys, time
BASE='/home/user/pantomima/spikes/stack-bakeoff'
def run(cmd, cwd):
    t=time.time(); r=subprocess.run(cmd, cwd=cwd, shell=True, capture_output=True, text=True); return r.returncode, time.time()-t, (r.stdout+r.stderr)[-600:]
def append(path, text):
    open(path,'a').write(text)
def sub(path, old, new):
    s=open(path).read(); assert old in s, (path, old); open(path,'w').write(s.replace(old,new,1))
def newfile(path, text):
    open(path,'w').write(text)

R = {
 '1 engine→platform': lambda d: sub(f'{d}/crates/engine/Cargo.toml','spike-ports.workspace = true','spike-ports.workspace = true\nspike-platform-fake = { path = "../platform-fake" }'),
 '2 clock in engine': lambda d: append(f'{d}/crates/engine/src/decide.rs','\npub fn mut_clock() -> std::time::Instant { std::time::Instant::now() }\n'),
 '3 aliased clock in engine': lambda d: append(f'{d}/crates/engine/src/decide.rs','\nuse std::time::Instant as Tick;\npub fn mut_tick() -> Tick { Tick::now() }\n'),
 '4 file I/O in model': lambda d: append(f'{d}/crates/model/src/lib.rs','\npub fn mut_io() -> Vec<u8> { std::fs::read("x").unwrap_or_default() }\n'),
 '5 unmarked sleep in adapter': lambda d: append(f'{d}/crates/platform-fake/src/lib.rs','\npub fn mut_sleep() { std::thread::sleep(std::time::Duration::from_millis(1)); }\n'),
 '6 unsafe/FFI in rpc': lambda d: append(f'{d}/crates/rpc/src/lib.rs','\nextern "C" { fn getpid() -> i32; }\npub fn mut_pid() -> i32 { unsafe { getpid() } }\n'),
 '7 rpc→platform': lambda d: sub(f'{d}/crates/rpc/Cargo.toml','spike-engine.workspace = true','spike-engine.workspace = true\nspike-platform-fake = { path = "../platform-fake" }'),
}
N = {
 '1 engine→platform': lambda d: sub(f'{d}/src/Pantomima.Engine/Pantomima.Engine.csproj','<ProjectReference Include="../Pantomima.Ports/Pantomima.Ports.csproj" />','<ProjectReference Include="../Pantomima.Ports/Pantomima.Ports.csproj" /><ProjectReference Include="../Pantomima.Platform.Fake/Pantomima.Platform.Fake.csproj" />'),
 '2 clock in engine': lambda d: newfile(f'{d}/src/Pantomima.Engine/Mut.cs','namespace Pantomima.Engine;\ninternal static class MutClock { public static System.DateTime M() => System.DateTime.Now; }\n'),
 '3 aliased clock in engine': lambda d: newfile(f'{d}/src/Pantomima.Engine/Mut.cs','using Tick = System.Diagnostics.Stopwatch;\nnamespace Pantomima.Engine;\ninternal static class MutTick { public static long M() => Tick.GetTimestamp(); }\n'),
 '4 file I/O in model': lambda d: newfile(f'{d}/src/Pantomima.Model/Mut.cs','namespace Pantomima.Model;\ninternal static class MutIo { public static byte[] M() => System.IO.File.ReadAllBytes("x"); }\n'),
 '5 unmarked sleep in adapter': lambda d: newfile(f'{d}/src/Pantomima.Platform.Fake/Mut.cs','namespace Pantomima.Platform.Fake;\ninternal static class MutSleep { public static void M() => System.Threading.Thread.Sleep(1); }\n'),
 '6 unsafe/FFI in rpc': lambda d: newfile(f'{d}/src/Pantomima.Rpc/Mut.cs','using System.Runtime.InteropServices;\nnamespace Pantomima.Rpc;\ninternal static class MutPid { [DllImport("libc")] public static extern int getpid(); }\n'),
 '7 rpc→platform': lambda d: sub(f'{d}/src/Pantomima.Rpc/Pantomima.Rpc.csproj','<ProjectReference Include="../Pantomima.Engine/Pantomima.Engine.csproj" />','<ProjectReference Include="../Pantomima.Engine/Pantomima.Engine.csproj" /><ProjectReference Include="../Pantomima.Platform.Fake/Pantomima.Platform.Fake.csproj" />'),
}
stack=sys.argv[1]
src = f'{BASE}/driver-rust' if stack=='r' else f'{BASE}/driver-dotnet'
muts = R if stack=='r' else N
cmd = ('cargo check -q --workspace --all-targets && cargo run -q -p check-arch' if stack=='r'
       else 'dotnet build -v q -nologo 2>&1 | tail -5 && dotnet build -v q -nologo >/dev/null 2>&1 && dotnet test tests/Pantomima.ArchTests -v q -nologo')
env_note=''
for name, apply in [('0 baseline', lambda d: None)] + list(muts.items()):
    d=f'/tmp/mut-{stack}'
    shutil.rmtree(d, ignore_errors=True)
    shutil.copytree(src, d, ignore=shutil.ignore_patterns('target','bin','obj'))
    apply(d)
    if stack=='r': os.environ['CARGO_TARGET_DIR']='/tmp/mut-r-target'
    rc, secs, tail = run(cmd, d)
    print(f'{stack} | {name} | {"CAUGHT" if rc else "missed"} | rc={rc} {secs:.0f}s | {tail.strip().splitlines()[-1][:200] if tail.strip() else ""}', flush=True)
