#!/bin/bash
# Test ImagineVR on this Mac, cheapest first. The Unity editor must be closed on client/.
#
#   scripts/check.sh play [names]         play-mode tests, all of them or only those named ("PlayTests;WalkTests")
#   scripts/check.sh look a.ndjson [...]  play scripts in the editor and save pictures
#   scripts/check.sh build a.ndjson [...] the same pictures from a real Mac player, for shader and material changes
#   scripts/check.sh look|build host      pictures of the screens of the Mac app that hosts, in every state they can be in
#   scripts/check.sh catalog              export the catalog; fails if the committed one differs
#   scripts/check.sh server               server tests
#   scripts/check.sh service              the Mac app starts the real service, hears that speech is ready, and ends it. By hand: it needs
#                                         the speech weights in ~/.cache/huggingface (it reads them, and fetches nothing)
#   scripts/check.sh app                  the Mac app with its service in it, as somebody opens it, tried out: client/Builds/mac
#   scripts/check.sh hosted               the headset's end of the line finds the real service on this computer's network, pairs with it, plays
#                                         and comes back, and once more by the spare. By hand: macOS may ask whether the service may be found there
#                                         A long evening of it, before a build is given to anybody: IMAGINE_PLAY_SECONDS=1800 CHECK_TIMEOUT=2700
#                                         scripts/check.sh play HostedRunTests.ALongEveningLeavesNothingBehind. What piles up is in long-evening.ndjson
#   scripts/check.sh apk [beta]           the headset build. Slow and large: only to put it on a headset.
#                                         `beta` is an app of its own, which leaves the one that is installed alone
#   scripts/check.sh pair                  what `app` and `apk beta` have made, checked and put together: client/Builds/pairs
#                                         Builds nothing and starts no Unity
#
# Compile errors show up in `play`; no build is needed to find them. Results go to $CHECK_OUT
# (default: a new folder under $TMPDIR for each run, whose path is printed). A second run is refused
# a $CHECK_OUT, or a player being built, that another is still using. Pictures from the editor do not
# prove that a build draws the same thing: when a shader or a material changes, use `build` as well.
# `look` and `build` pass only if Unity exits well and this run made every picture: one at each of
# $SNAP_TIMES and a `_final_` one, each way in $SNAP_YAWS. What it made before failing is kept.
# A script with `name.see.json` beside it also fails unless what that names can be seen (SnapshotRunner.See).
# A step that hangs is stopped; $CHECK_TIMEOUT, in seconds, replaces the limit on each step.
set -u
cd "$(dirname "$0")/.." || exit 2
VERSION=$(sed -n 's/^m_EditorVersion: //p' client/ProjectSettings/ProjectVersion.txt)
# Named every time: an APK build leaves the project set to Android, where the controller tests cannot run.
MAC="-buildTarget StandaloneOSX"
UNITY=${UNITY:-/Applications/Unity/Hub/Editor/$VERSION/Unity.app/Contents/MacOS/Unity}
case "${1:-}" in play|look|build|catalog|server|service|hosted|app|apk|pair) ;; *) sed -n '2,27p' "$0"; exit 2 ;; esac
case "$1:${2:-}" in apk:|apk:beta) ;; apk:*) echo "there is no edition called $2: apk, or apk beta"; exit 2 ;; esac
if [ -n "${CHECK_OUT:-}" ]; then
    OUT=$CHECK_OUT; mkdir -p "$OUT" || exit 2
else
    tmp=${TMPDIR:-/tmp}
    OUT=$(mktemp -d "${tmp%/}/imaginevr-check.XXXXXX") || exit 2
    echo "results: $OUT"
fi
export CHECK_OUT="$OUT"      # tests leave what they found there too: $OUT/playbooks
# hold <descriptor> <file>: this run's alone for as long as it lasts, or stop here. The system lets go of it however the run ends.
hold() {
    eval "exec $1>>\"\$2\"" || exit 2
    python3 -I scripts/snapshots.py lock "$1" || { echo "FAILED: another check is using $(dirname "$2"): nothing was touched"; exit 1; }
}
hold 9 "$OUT/check.lock"
errors() { grep -E 'error CS|Shader error|another Unity instance|No valid Unity' "$1" | sort -u | head -20; }
limited() { local seconds=${CHECK_TIMEOUT:-$1}; shift; python3 -I scripts/snapshots.py limit "$seconds" "$@"; }

# pictures <folder> <log> <limit> <probe 0|1> <command...> -- <script...>|host: run the snapshot runner, then check what it made
pictures() {
    local dir=$1 log=$2 seconds=$3 probe=$4; shift 4
    local command=() files=() list="" host=0 f run code
    while [ "$1" != -- ]; do command+=("$1"); shift; done; shift
    if [ "$*" = host ]; then host=1 files=(host); set --; fi
    for f in "$@"; do f="$(cd "$(dirname "$f")" && pwd)/$(basename "$f")"; files+=("$f"); list="$list${list:+;}$f"; done
    run="$(date +%Y%m%d%H%M%S)-$$-$RANDOM"
    python3 -I scripts/snapshots.py clear "$dir/profile" || return 1      # what earlier runs marked as their own, and nothing else
    mkdir -p "$dir"; rm -rf "$dir/manifest.ndjson" "$dir/census.ndjson" "$log"
    limited "$seconds" "${command[@]}" -snapRun "$run" -snapHost "$host" -snapScripts "$list" -snapOut "$dir" -snapTimes "${SNAP_TIMES:-8}" -snapYaws "${SNAP_YAWS:-0}" -snapBare 1 -snapProbe "$probe" -logFile "$log"
    code=$?
    local say='^Snapshot: (missing|failed|refusing|two)|^Snapshot: .* timed out'
    [ "$probe" = 1 ] && say="$say|Exception|Shader .*(error|not supported)"    # the editor's log has exceptions of its own
    if [ -f "$log" ]; then errors "$log"; grep -E "$say" "$log" | sort -u | head -20; fi
    python3 -I scripts/snapshots.py verify "$dir" "$run" "$code" "${SNAP_TIMES:-8}" "${SNAP_YAWS:-0}" "$probe" "${files[@]}" || { echo "see $log"; return 1; }
}

# what these run by hand is one of the play mode tests each, which a whole `play` leaves out
case "$1" in
service) export UV_OFFLINE=1; set -- play ServiceRunTests ;;
hosted) export UV_OFFLINE=1; set -- play HostedRunTests ;;
esac
case "${1:-}" in
play)
    rm -f "$OUT/play.xml"
    limited 1800 "$UNITY" -batchmode -projectPath client $MAC -runTests -testPlatform PlayMode ${2:+-testFilter "$2"} -testResults "$OUT/play.xml" -logFile "$OUT/play.log"
    code=$?
    errors "$OUT/play.log"
    [ -f "$OUT/play.xml" ] || { echo "no results: see $OUT/play.log"; exit 1; }
    python3 -I - "$OUT/play.xml" "$code" <<'PY'
import sys, xml.etree.ElementTree as E
report = sys.argv[1]
def unreadable(why):
    print('FAILED:', why, 'in', report)
    sys.exit(1)
try:
    run = E.parse(report).getroot()
except (E.ParseError, OSError) as error:
    unreadable('no report can be read (%s)' % error)
if run.tag != 'test-run':
    unreadable('no test run is reported')
for case in run.iter('test-case'):
    if case.get('result') == 'Failed':
        print('FAILED', case.get('fullname'), '|', ' '.join((case.findtext('.//message') or '').split())[:400], '|', ' '.join((case.findtext('.//stack-trace') or '').split())[:300])
for suite in run.iter('test-suite'):     # what is looked at when they are all over: whose folder they were in (OwnProfile)
    said = ' '.join((suite.findtext('failure/message') or '').split())
    if 'TearDown :' in said:
        print('FAILED after', suite.get('fullname'), '|', said[said.index('TearDown :'):][:400])
names = ('total', 'passed', 'failed', 'skipped', 'inconclusive')
try:
    total, passed, failures, skipped, inconclusive = (int(run.get(name)) for name in names)
except (TypeError, ValueError):
    unreadable('the counts of ' + ', '.join(names) + ' are not all there')
print(passed, 'of', total, 'passed,', skipped, 'skipped,', inconclusive, 'inconclusive')
# "Skipped" is what a whole run with one ignored test among its passes may be called, so only these are failures
result = run.get('result') or ''
failed = failures != 0
if result.split(':')[0].split('(')[0] not in ('Passed', 'Skipped', 'Inconclusive'):
    print("FAILED: the run's result is '%s', in %s" % (result, report))
    failed = True
if passed < 1:
    print('FAILED: no test passed, in', report)
    failed = True
if not failed and sys.argv[2] != '0':
    print('FAILED: the tests passed but Unity exited with code', sys.argv[2])
    failed = True
sys.exit(failed)
PY
    ;;
look)
    shift; [ $# -gt 0 ] || { echo "look needs at least one .ndjson, or host"; exit 2; }
    pictures "$OUT/look" "$OUT/look.log" $((900 + 240 * $#)) 0 "$UNITY" -batchmode -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Snapshot.Run -- "$@"
    ;;
build)
    shift; [ $# -gt 0 ] || { echo "build needs at least one .ndjson, or host"; exit 2; }
    player=client/Builds/ImagineVRCheck.app; program="$player/Contents/MacOS/ImagineVR Check"      # by a name and an identifier of its own (Builder.As)
    mkdir -p client/Builds; hold 8 client/Builds/check.lock    # every output folder shares the one player
    rm -rf "$player" "$OUT/build.log"    # a player left from before must not stand in for this one
    limited 3600 "$UNITY" -batchmode -quit -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Builder.BuildMacCheck -logFile "$OUT/build.log"
    code=$?; errors "$OUT/build.log"; grep 'ImagineVR check build:' "$OUT/build.log"; [ $code = 0 ] || exit $code
    [ -x "$program" ] || { echo "FAILED: no player was built: see $OUT/build.log"; exit 1; }
    pictures "$OUT/build" "$OUT/player.log" $((120 + 240 * $#)) 1 "$program" -batchmode -- "$@"
    ;;
catalog)
    log="$OUT/catalog.log"; rm -f "$log"
    limited 1800 "$UNITY" -batchmode -quit -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Catalog.Export -logFile "$log"
    code=$?; errors "$log"; [ $code = 0 ] || exit $code
    grep 'ImagineVR: exported catalog' "$log" || { echo "FAILED: nothing was exported: see $log"; exit 1; }
    git diff --exit-code --stat HEAD -- shared/catalog.json client/Assets/ImagineVR/Resources/CatalogVersion.txt || { echo "FAILED: the library exports a catalog other than the committed one"; exit 1; }
    ;;
server)
    cd openrouter-api && uv run --no-project --python 3.13 --with-requirements requirements-dev.txt python -m pytest -q
    ;;
app)
    app=client/Builds/ImagineVR-beta.app
    of=$(python3 scripts/pack_app.py --ready) || exit 1
    python3 scripts/pack_service.py --if-needed || exit 1
    mkdir -p client/Builds; hold 8 client/Builds/check.lock
    rm -rf "$app" "$OUT/app.log"
    limited 3600 "$UNITY" -batchmode -quit -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Builder.BuildMacApp -imagineOf "$of" -imagineChanged false -logFile "$OUT/app.log"
    code=$?; errors "$OUT/app.log"; grep 'ImagineVR app build:' "$OUT/app.log"; [ $code = 0 ] || exit $code
    [ -d "$app" ] || { echo "FAILED: no app was built: see $OUT/app.log"; exit 1; }
    python3 scripts/pack_app.py "$app" --clean-at "$of"
    ;;
pair)
    mkdir -p client/Builds; hold 8 client/Builds/check.lock     # no build takes away what is being read
    python3 scripts/pair.py
    ;;
apk)
    of=$(git rev-parse HEAD); changed=false       # looked at before Unity begins, which writes into some of its own files
    [ -z "$(git status --porcelain -- openrouter-api shared scripts client/Assets client/Packages client/ProjectSettings)" ] || changed=true
    "$UNITY" -batchmode -projectPath client -buildTarget Android -executeMethod ImagineVR.EditorTools.Builder.BuildAndroid ${2:+-imagineEdition "$2"} -imagineOf "$of" -imagineChanged "$changed" -logFile "$OUT/apk.log"
    code=$?; errors "$OUT/apk.log"; grep 'ImagineVR build:' "$OUT/apk.log"; exit $code
    ;;
esac
