#!/bin/bash
# Crash tests: kill -9 the clean-library writer, Undo and Tidy at random moments and
# exactly at their commit points, resume, and check nothing was lost, duplicated,
# half-written or left behind — and that no original was touched.
#
#   Tests/crash_test.sh <scratch-dir> [random-kills] [rounds]
#
# Uses a synthetic library (drawn here, no real photographs) and a stand-in Trash
# folder inside <scratch-dir>; never the real Trash. Build first with ./test.sh.
set -u
cd "$(dirname "$0")/.."
W=$(mkdir -p "$1" && cd "$1" && pwd); KILLS=${2:-12} ROUNDS=${3:-3}
LIB=$W/lib CAT=$W/cat.sqlite OUT=$W/out TRASH=$W/trash
[ -x ./build/tests ] || { echo "build/tests is missing: run ./test.sh first"; exit 1; }
python3 -c "import PIL" 2>/dev/null || { echo "python3 with Pillow is needed (pip install pillow); the library is drawn with it"; exit 1; }
command -v ffmpeg >/dev/null || { echo "ffmpeg is needed (brew install ffmpeg) for the test videos"; exit 1; }
T=./build/tests; CHECK="python3 Tests/crash_check.py $LIB $CAT"
rm -rf "$W"/{lib,out,trash} "$CAT"*
fails=0
verdict() { if "$@"; then :; else fails=$((fails+1)); fi; }

python3 - "$LIB" <<'PY'
import random, shutil, subprocess, sys
from pathlib import Path
from PIL import Image, ImageDraw
out = Path(sys.argv[1]); (out / "Camera").mkdir(parents=True); (out / "Backup").mkdir()
for i in range(300):
    r = random.Random(i); im = Image.new("RGB", (800, 600), tuple(r.randrange(256) for _ in range(3)))
    d = ImageDraw.Draw(im)
    for _ in range(12):
        x, y, s = r.randrange(800), r.randrange(600), r.randrange(40, 300)
        d.ellipse([x, y, x + s, y + s], fill=tuple(r.randrange(256) for _ in range(3)))
    ex = im.getexif(); ifd = ex.get_ifd(0x8769)
    ifd[0x9003] = f"2021:0{1 + i % 9}:{1 + i % 28:02d} {i % 24:02d}:{i % 60:02d}:00"; ifd[0x9011] = "+01:00"
    p = out / "Camera" / f"IMG_{i:04d}.jpg"; im.save(p, quality=90, exif=ex)
    if i % 4 == 0: shutil.copy(p, out / "Backup" / p.name)
for i in range(30):          # nothing to date these by: a move renames them, writing nothing
    r = random.Random(5000 + i); im = Image.new("RGB", (640, 480), tuple(r.randrange(256) for _ in range(3)))
    d = ImageDraw.Draw(im)
    for _ in range(14):
        x, y, s = r.randrange(640), r.randrange(480), r.randrange(30, 200)
        d.rectangle([x, y, x + s, y + s], fill=tuple(r.randrange(256) for _ in range(3)))
    im.save(out / "Camera" / f"scan {i}.png")
for i in range(4):
    p = out / "Camera" / f"clip_{i}.mov"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", f"testsrc2=size=640x360:rate=24:duration={3 + i}",
                    "-vf", f"hue=h={i * 70}", "-c:v", "libx264", "-pix_fmt", "yuv420p", str(p)], check=True)
    if i % 2 == 0: shutil.copy(p, out / "Backup" / p.name)
print(sum(1 for _ in out.rglob("*.*")), "files")
PY
$CHECK snapshot >/dev/null
$T prep "$LIB" "$CAT"

# Kill a step at a random moment within DUR seconds, again and again, until KILLS
# kills have landed on unfinished work (or a run ends on its own); then let it finish.
killer() {  # killer <label> <command...>
    local label=$1; shift; local n=0 tries=0
    while [ $n -lt "$KILLS" ] && [ $tries -lt $((KILLS * 4)) ]; do
        tries=$((tries+1))
        "$@" > "$W/run.log" 2>&1 & local pid=$!
        sleep "$(python3 -c "import random; print(round(random.uniform(0.02, $DUR), 3))")"
        if kill -9 $pid 2>/dev/null; then n=$((n+1)); wait $pid 2>/dev/null; else wait $pid; break; fi
    done
    "$@" > "$W/run.log" 2>&1
    echo "  $label: killed $n times mid-run, then finished: $(tail -1 "$W/run.log")"
}
# Kill a step exactly at a commit point the n-th time it is reached, then finish.
inject() {  # inject <point> <n> <command...>
    local point=$1 n=$2; shift 2
    PM_CRASH=$point:$n "$@" > "$W/run.log" 2>&1; local st=$?
    "$@" > "$W/run.log" 2>&1
    echo "  $point #$n: first run exit $st, then: $(tail -1 "$W/run.log")"
}

# how long an uninterrupted write takes, so kills can land anywhere inside one
t0=$(python3 -c "import time; print(time.time())"); $T actc "$CAT" "$W/timing" >/dev/null
DUR=$(python3 -c "import time; print(round((time.time() - $t0) * 0.9, 2))"); $T undoc "$CAT" "$W/timing" >/dev/null
echo "an uninterrupted write takes ~${DUR}s"
for round in $(seq 1 "$ROUNDS"); do
    echo "clean library, then undo, random kills (round $round)"
    killer act $T actc "$CAT" "$OUT";            verdict $CHECK output "$OUT"
    DUR=0.05 killer undo $T undoc "$CAT" "$OUT"; verdict $CHECK undone "$OUT"
done
echo "clean library, killed right after a file is moved into place"
for n in 1 7 40; do inject act.moved $n $T actc "$CAT" "$OUT"; verdict $CHECK output "$OUT"; $T undoc "$CAT" "$OUT" >/dev/null; done
verdict $CHECK undone "$OUT"

# The same folder under its other spelling: /tmp is a link to /private/tmp, and a
# manifest keyed on the path as typed once matched nothing from the other side
# (review round 2, R2). One write-and-undo round from there must agree.
if [[ "$W" != /private/* ]] && [ -d "/private$W" ]; then
    echo "clean library from the /private spelling of the same folder"
    $T actc "$CAT" "/private$W/out" > "$W/run.log" 2>&1; echo "  $(tail -1 "$W/run.log")"; verdict $CHECK output "$OUT"
    $T undoc "$CAT" "/private$W/out" > "$W/run.log" 2>&1; echo "  $(tail -1 "$W/run.log")"; verdict $CHECK undone "$OUT"
fi

echo "tidy, random kills"
DUR=0.05 killer tidy $T tidyc "$CAT" "$TRASH";      verdict $CHECK tidied "$TRASH"
DUR=0.05 killer restore $T restorec "$CAT" "$TRASH";         verdict $CHECK restored "$TRASH"
echo "tidy, killed right after a file is moved to the Trash"
for n in 1 9; do inject tidy.moved $n $T tidyc "$CAT" "$TRASH"; verdict $CHECK tidied "$TRASH"
                 $T restorec "$CAT" "$TRASH" > "$W/run.log"; echo "  restore: $(tail -1 "$W/run.log")"; verdict $CHECK restored "$TRASH"; done

# Moving takes the originals away, so it runs last, and each attempt gets its own copy
# of the library's state: after every single kill, each photograph must still exist.
echo "move into a clean library, removing originals: checked after every kill"
MOVE=$W/moved; rm -rf "$MOVE"
for point in tidy.moved:3 act.moved:5 act.released:9 act.moved:60; do
    PM_CRASH=$point $T movec "$CAT" "$MOVE" > "$W/run.log" 2>&1; echo "  killed at $point (exit $?)"; verdict $CHECK moving "$MOVE"
done
n=0; tries=0
while [ $n -lt "$KILLS" ] && [ $tries -lt $((KILLS * 4)) ]; do
    tries=$((tries+1))
    $T movec "$CAT" "$MOVE" > "$W/run.log" 2>&1 & pid=$!
    sleep "$(python3 -c "import random; print(round(random.uniform(0.02, $DUR / 4), 3))")"
    if kill -9 $pid 2>/dev/null; then n=$((n+1)); wait $pid 2>/dev/null; if ! $CHECK moving "$MOVE" > "$W/check.log"; then fails=$((fails+1)); cat "$W/check.log"; fi
    else wait $pid; break; fi
done
$T movec "$CAT" "$MOVE" > "$W/run.log" 2>&1
# A writer killed mid-file can leave its helper finishing for a moment; a file that
# collides with it fails, stays where it was, and is written by the next run — as
# pressing Continue would.
if grep -q "FAILED" "$W/run.log"; then echo "  $(grep -c FAILED "$W/run.log") file(s) failed and stayed in place; continuing"; sleep 1; $T movec "$CAT" "$MOVE" > "$W/run.log" 2>&1; fi
echo "  killed $n times at random and 4 times at commit points, then finished: $(head -1 "$W/run.log")"
verdict $CHECK moved "$MOVE"

[ $fails -eq 0 ] && echo "ALL CRASH CHECKS PASSED" || echo "$fails CRASH CHECK(S) FAILED"
exit $fails
