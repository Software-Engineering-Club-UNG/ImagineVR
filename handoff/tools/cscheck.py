#!/usr/bin/env python3
"""Compile a worktree's C# (runtime, tests, editor; plus the Android defines) with Unity's own compiler. No Unity, no lane lock.
usage: cscheck.py <worktree>   exit 0 = compiles"""
import os, re, subprocess, sys, concurrent.futures as cf
S = os.environ['SWARM_DIR']
PROJ = os.environ['IMAGINE_REPO'] + '/client'   # the main checkout, read only: its Library holds the reference assemblies
U = '/Applications/Unity/Hub/Editor/6000.3.26f1/Unity.app/Contents/Resources/Scripting'
wt = os.path.realpath(sys.argv[1]); name = os.path.basename(wt)
A = wt + '/client/Assets/ImagineVR'
tmp = f'{S}/out/{name}/cs'; os.makedirs(tmp, exist_ok=True)
def sources(folder):
    return sorted(os.path.join(r, f) for r, _, fs in os.walk(f'{A}/{folder}') for f in fs if f.endswith('.cs'))
def compile(dag, asm, folder, tag, runtime=None):
    rsp = f'{PROJ}/Library/Bee/artifacts/{dag}/{asm}.rsp'
    out = []
    for line in open(rsp):
        line = line.rstrip('\n')
        if re.match(r'"?.*\.cs"?$', line) and not line.startswith('-'): continue
        if line.startswith(('-out:', '-refout:', '/additionalfile', '-analyzer:', '/debug')): continue
        if runtime and line.startswith('-r:') and 'ImagineVR.Runtime' in line: line = f'-r:"{runtime}"'
        out.append(line)
    dll = f'{tmp}/{asm}.{tag}.dll'
    out += [f'-out:"{dll}"'] + [f'"{s}"' for s in sources(folder)]
    mine = f'{tmp}/{asm}.{tag}.rsp'; open(mine, 'w').write('\n'.join(out))
    p = subprocess.run([U + '/NetCoreRuntime/dotnet', U + '/DotNetSdkRoslyn/csc.dll', '/noconfig', '@' + mine], cwd=PROJ, capture_output=True, text=True)
    err = sorted({l.replace(wt + '/', '') for l in (p.stdout + p.stderr).splitlines() if ' error ' in l or l.startswith('error')})
    return tag + ' ' + asm, p.returncode, err or ([] if p.returncode == 0 else [(p.stdout + p.stderr)[-1500:]]), dll
bad = 0
def show(r):
    global bad
    print(('ok    ' if r[1] == 0 else 'FAILED') + ' ' + r[0])
    if r[1]: bad = 1; print('\n'.join('  ' + e for e in r[2][:25]))
MAC, DROID = '200b0aE.dag', '1300b0aE.dag'
with cf.ThreadPoolExecutor(2) as ex:
    mac = ex.submit(compile, MAC, 'ImagineVR.Runtime', 'Scripts', 'mac')
    droid = ex.submit(compile, DROID, 'ImagineVR.Runtime', 'Scripts', 'android')
    m = mac.result(); show(m); show(droid.result())
    if m[1] == 0:
        jobs = [ex.submit(compile, MAC, 'ImagineVR.RuntimeRules.Tests', 'Tests', 'mac', m[3]), ex.submit(compile, MAC, 'Assembly-CSharp-Editor', 'Editor', 'mac', m[3])]
        for j in jobs: show(j.result())
sys.exit(bad)
