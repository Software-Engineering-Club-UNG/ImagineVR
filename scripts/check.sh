#!/bin/bash
# Test ImagineVR on this Mac, cheapest first. The Unity editor must be closed on client/.
#
#   scripts/check.sh play [names]         play-mode tests, all of them or only those named ("PlayTests;WalkTests")
#   scripts/check.sh look a.ndjson [...]  play scripts in the editor and save pictures
#   scripts/check.sh build a.ndjson [...] the same pictures from a real Mac player, for shader and material changes
#   scripts/check.sh server               server tests
#   scripts/check.sh apk                  the headset build. Slow and large: only to put it on a headset.
#
# Compile errors show up in `play`; no build is needed to find them. Results go to $CHECK_OUT
# (default: a folder under $TMPDIR). Pictures from the editor do not prove that a build draws the
# same thing: when a shader or a material changes, use `build` as well.
set -u
cd "$(dirname "$0")/.." || exit 2
VERSION=$(sed -n 's/^m_EditorVersion: //p' client/ProjectSettings/ProjectVersion.txt)
# Named every time: an APK build leaves the project set to Android, where the controller tests cannot run.
MAC="-buildTarget StandaloneOSX"
UNITY=${UNITY:-/Applications/Unity/Hub/Editor/$VERSION/Unity.app/Contents/MacOS/Unity}
OUT=${CHECK_OUT:-${TMPDIR:-/tmp}/imaginevr-check}; mkdir -p "$OUT"
errors() { grep -E 'error CS|Shader error|another Unity instance|No valid Unity' "$1" | sort -u | head -20; }

case "${1:-}" in
play)
    rm -f "$OUT/play.xml"
    "$UNITY" -batchmode -projectPath client $MAC -runTests -testPlatform PlayMode ${2:+-testFilter "$2"} -testResults "$OUT/play.xml" -logFile "$OUT/play.log"
    errors "$OUT/play.log"
    [ -f "$OUT/play.xml" ] || { echo "no results: see $OUT/play.log"; exit 1; }
    python3 -I - "$OUT/play.xml" <<'PY'
import sys, xml.etree.ElementTree as E
run = E.parse(sys.argv[1]).getroot()
for case in run.iter('test-case'):
    if case.get('result') == 'Failed':
        print('FAILED', case.get('fullname'), '|', ' '.join((case.findtext('.//message') or '').split())[:400], '|', ' '.join((case.findtext('.//stack-trace') or '').split())[:300])
print(run.get('passed'), 'of', run.get('total'), 'passed')
sys.exit(run.get('total') == '0' or run.get('failed') != '0')
PY
    ;;
look)
    shift; [ $# -gt 0 ] || { echo "look needs at least one .ndjson"; exit 2; }
    list=""; for f in "$@"; do list="$list${list:+;}$(cd "$(dirname "$f")" && pwd)/$(basename "$f")"; done
    mkdir -p "$OUT/look"
    # it may exit with a crash code after writing everything, so the pictures are what counts
    "$UNITY" -batchmode -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Snapshot.Run -snapScripts "$list" -snapOut "$OUT/look" -snapTimes "${SNAP_TIMES:-8}" -snapYaws "${SNAP_YAWS:-0}" -snapBare 1 -logFile "$OUT/look.log" 2>/dev/null
    errors "$OUT/look.log"; ls -t "$OUT"/look/*.png
    ;;
build)
    shift; [ $# -gt 0 ] || { echo "build needs at least one .ndjson"; exit 2; }
    list=""; for f in "$@"; do list="$list${list:+;}$(cd "$(dirname "$f")" && pwd)/$(basename "$f")"; done
    mkdir -p "$OUT/build"
    "$UNITY" -batchmode -quit -projectPath client $MAC -executeMethod ImagineVR.EditorTools.Builder.BuildMacCheck -logFile "$OUT/build.log"
    code=$?; errors "$OUT/build.log"; grep 'ImagineVR check build:' "$OUT/build.log"; [ $code = 0 ] || exit $code
    client/Builds/ImagineVRCheck.app/Contents/MacOS/ImagineVR -batchmode -snapOut "$OUT/build" -snapScripts "$list" -snapTimes "${SNAP_TIMES:-8}" -snapYaws "${SNAP_YAWS:-0}" -snapBare 1 -snapProbe 1 -logFile "$OUT/player.log"
    grep -E 'Exception|Shader .*(error|not supported)' "$OUT/player.log" | sort -u | head -20; ls -t "$OUT"/build/*.png
    ;;
server)
    cd openrouter-api && uv run --no-project --python 3.13 --with-requirements requirements-dev.txt python -m pytest -q
    ;;
apk)
    "$UNITY" -batchmode -projectPath client -buildTarget Android -executeMethod ImagineVR.EditorTools.Builder.BuildAndroid -logFile "$OUT/apk.log"
    code=$?; errors "$OUT/apk.log"; grep 'ImagineVR build:' "$OUT/apk.log"; exit $code
    ;;
*) sed -n '2,13p' "$0"; exit 2 ;;
esac
