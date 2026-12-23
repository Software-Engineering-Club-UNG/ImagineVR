#!/usr/bin/env python3
"""Mirror a worktree into a free lane project and run its scripts/check.sh there. Two lanes; the second only when memory allows.
usage: ucheck.py <worktree> play                      every play mode test, split over both lanes
       ucheck.py <worktree> play "ClassA;ClassB"      only those
       ucheck.py <worktree> look|build a.ndjson ...   pictures from the editor | from a real Mac player
exit 75 = lanes stayed busy, run it again. Output: scratchpad/out/<worktree>/<shard>/"""
import fcntl, glob, os, re, signal, subprocess, sys, time, threading, xml.etree.ElementTree as E
S = os.environ['SWARM_DIR']   # holds wt/<lane>, lane, lane2, out
LANES = [S + '/lane', S + '/lane2']
wt = os.path.realpath(sys.argv[1]); args = sys.argv[2:]; name = os.path.basename(wt)
if not wt.startswith(os.path.realpath(S + '/wt') + '/'): sys.exit('not a swarm worktree: ' + wt)
args = [args[0]] + [os.path.realpath(a) if a.endswith('.ndjson') else a for a in args[1:]]
WAIT = int(os.environ.get('LANE_WAIT', '330')); LIMIT = int(os.environ.get('LANE_LIMIT', '240'))
EX = [x for p in ('.git', 'client/Library', 'client/Temp', 'client/Logs', 'client/Builds', '__pycache__', '.pytest_cache') for x in ('--exclude', p)]
say = threading.Lock()
def room():
    m = re.search(r'free percentage: (\d+)%', subprocess.run(['memory_pressure', '-Q'], capture_output=True, text=True).stdout)
    return not m or int(m.group(1)) >= 30
def take():
    start = time.time()
    while time.time() - start < WAIT:
        for i, lane in enumerate(LANES):
            if i and not room(): continue
            f = open(lane + '.lock', 'a+')
            try: fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB); return lane, f, time.time() - start
            except BlockingIOError: f.close()
        time.sleep(1.5)
    return None, None, WAIT
def run(shard, argv, codes):
    lane, lock, waited = take()
    if not lane:
        with say: print('LANES BUSY for %ds (%s). Nothing was run: run it again.' % (WAIT, shard))
        codes[shard] = 75; return
    out = f'{S}/out/{name}/{shard}'; os.makedirs(out, exist_ok=True)
    for old in glob.glob(out + '/play.*'): os.remove(old)
    subprocess.run(['rsync', '-rlc', '--delete', *EX, wt + '/', lane + '/'], check=True)
    t = time.time(); log = open(out + '/console.txt', 'w')
    p = subprocess.Popen(['bash', lane + '/scripts/check.sh', *argv], env={**os.environ, 'CHECK_OUT': out}, start_new_session=True, stdout=log, stderr=subprocess.STDOUT)
    try: code = p.wait(LIMIT if argv[0] != 'build' else 900)
    except subprocess.TimeoutExpired: os.killpg(p.pid, signal.SIGKILL); p.wait(); code = 124
    with say:
        print(open(out + '/console.txt').read().rstrip())
        for root, _, files in os.walk(lane + '/client/Assets'):
            for f in files:
                src = os.path.join(root, f); dst = wt + src[len(lane):]
                if f.endswith('.meta') and not os.path.exists(dst) and os.path.exists(dst[:-5]):
                    open(dst, 'wb').write(open(src, 'rb').read()); print('new meta copied back:', dst[len(wt) + 1:])
        print('[%s] %s: waited %ds, ran %ds, exit %d%s, output in %s' % (os.path.basename(lane), shard, waited, time.time() - t, code, ' (TIMED OUT)' if code == 124 else '', out), flush=True)
    codes[shard] = code; lock.close()
codes = {}
if args == ['play']:
    classes = set()
    for f in glob.glob(wt + '/client/Assets/ImagineVR/Tests/**/*.cs', recursive=True):
        text = open(f, encoding='utf-8').read()
        if re.search(r'\[(Unity)?Test\b|\[TestCase', text):
            for c in re.split(r'(?m)^\s*public (?:sealed |partial )*class ', text)[1:]:
                if re.search(r'\[(Unity)?Test\b|\[TestCase', c): classes.add(re.match(r'\w+', c).group())
    heavy = ['ReactingWorldTests', 'PanelTests', 'FuzzTests', 'ExamplesTests', 'SkyTests']
    cost = {'ReactingWorldTests': 22, 'PanelTests': 15, 'FuzzTests': 12, 'ExamplesTests': 4, 'SkyTests': 2}
    shards = [[], []]; load = [0, 0]
    for c in sorted(classes, key=lambda c: (-cost.get(c, .6), c)):
        i = load.index(min(load)); shards[i].append(c); load[i] += cost.get(c, .6)
    ts = [threading.Thread(target=run, args=('all%d' % i, ['play', ';'.join(s)], codes)) for i, s in enumerate(shards)]
    [t.start() for t in ts]; [t.join() for t in ts]
    seen = set(); total = passed = 0
    for i in range(2):
        x = f'{S}/out/{name}/all{i}/play.xml'
        if os.path.exists(x) and codes.get('all%d' % i) != 75:
            r = E.parse(x).getroot(); total += int(r.get('total')); passed += int(r.get('passed'))
            seen |= {c.get('classname').split('.')[-1] for c in r.iter('test-case')}
    missing = sorted(classes - seen)
    print('ALL: %d of %d passed over %d classes%s' % (passed, total, len(seen), '; NOT RUN: ' + ', '.join(missing) if missing else ''))
    code = max(codes.values()) or (1 if missing else 0)
else:
    run(args[0], args, codes); code = max(codes.values())
sys.exit(code)
