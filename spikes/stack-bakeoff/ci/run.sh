#!/usr/bin/env bash
# Runs the bake-off on a CI runner or a VM: builds both stacks (timed), the fixture, then conformance
# and the fixture bench, alternating stacks. Usage: ci/run.sh <out-dir> [rounds] [reps]
set -uo pipefail
cd "$(dirname "$0")/.."
OUT=${1:-results/ci}; ROUNDS=${2:-3}; REPS=${3:-50}
mkdir -p "$OUT"
case "$(uname -s)" in
  Darwin) OS=macos; EXE=""; RID=osx-$(uname -m | sed 's/x86_64/x64/');;
  MINGW*|MSYS*|CYGWIN*) OS=windows; EXE=".exe"; RID=win-$( [ "${PROCESSOR_ARCHITECTURE:-AMD64}" = ARM64 ] && echo arm64 || echo x64 );;
  *) echo "unsupported OS"; exit 2;;
esac
log() { echo "[$(date -u +%H:%M:%S)] $*" | tee -a "$OUT/run.log"; }
timed() { local name=$1; shift; local s=$(date +%s); "$@" >>"$OUT/build.log" 2>&1; local rc=$?; local e=$(( $(date +%s) - s )); echo "{\"step\":\"$name\",\"seconds\":$e,\"rc\":$rc}" >>"$OUT/build-times.jsonl"; log "$name: ${e}s rc=$rc"; if [ $rc -ne 0 ]; then echo "---- last build.log lines for $name"; tail -40 "$OUT/build.log"; fi; return $rc; }

log "OS=$OS RID=$RID $(uname -a)"
{ rustc -V; cargo -V; dotnet --version; } >>"$OUT/run.log" 2>&1

timed rust-clean-release bash -c "cd driver-rust && cargo build --release"
touch driver-rust/crates/engine/src/decide.rs
timed rust-incremental-release bash -c "cd driver-rust && cargo build --release"
timed dotnet-publish-singlefile bash -c "cd driver-dotnet && dotnet publish src/Pantomima.Driver -c Release -r $RID --self-contained -p:PublishSingleFile=true -o out/$RID"
touch driver-dotnet/src/Pantomima.Engine/Decisions.cs
timed dotnet-incremental-publish bash -c "cd driver-dotnet && dotnet publish src/Pantomima.Driver -c Release -r $RID --self-contained -p:PublishSingleFile=true -o out/$RID"
if [ "$OS" = macos ]; then
  timed dotnet-publish-aot bash -c "cd driver-dotnet && dotnet publish src/Pantomima.Driver -c Release -r $RID -p:PublishAot=true -o out/$RID-aot" || true
else
  timed dotnet-publish-aot bash -c "cd driver-dotnet && dotnet publish src/Pantomima.Driver -c Release -r $RID -p:PublishAot=true -o out/$RID-aot" || true
fi

R=$PWD/driver-rust/target/release/pantomima-spike$EXE
N=$PWD/driver-dotnet/out/$RID/pantomima-spike$EXE
ls -l "$R" "$N" driver-dotnet/out/$RID-aot/pantomima-spike$EXE 2>&1 | tee -a "$OUT/run.log"

if [ "$OS" = windows ]; then
  timed fixture-build dotnet build fixtures/wpf -c Release
  APP=$PWD/fixtures/wpf/bin/Release/net10.0-windows/PantomimaWpfTestApp.exe
else
  timed fixture-build dotnet build fixtures/mac -c Release
  ARCH=$(uname -m | sed 's/x86_64/x64/')
  APP=$(find "$PWD/fixtures/mac/bin/Release" -maxdepth 3 -name "*.app" -path "*osx-$ARCH*" | head -1)
fi
log "APP=$APP"
timed harness-build bash -c "dotnet build tests/Bakeoff.Conformance -c Release && dotnet build bench/Bakeoff.Bench -c Release"

for s in rust dotnet; do
  D=$R; [ $s = dotnet ] && D=$N
  log "conformance $s"
  BAKEOFF_DRIVER="$D" BAKEOFF_APP="$APP" dotnet test tests/Bakeoff.Conformance -c Release --no-build \
    --logger "trx;LogFileName=$PWD/$OUT/conformance-$OS-$s.trx" >"$OUT/conformance-$OS-$s.txt" 2>&1
  grep -E "Passed!|Failed!|^\s+Failed " "$OUT/conformance-$OS-$s.txt" | tee -a "$OUT/run.log"
  echo "---- conformance $s failure details"; grep -A8 "Error Message" "$OUT/conformance-$OS-$s.txt" | head -120
done
# Runs a command with a time limit (no GNU timeout on macOS).
limited() { local secs=$1; shift; "$@" & local pid=$!; ( sleep "$secs"; kill -TERM $pid 2>/dev/null ) & local w=$!; wait $pid; local rc=$?; kill $w 2>/dev/null; return $rc; }

for i in $(seq 1 "$ROUNDS"); do
  for s in rust dotnet; do
    D=$R; [ $s = dotnet ] && D=$N
    log "bench $s round $i"
    limited 1500 dotnet run --project bench/Bakeoff.Bench -c Release --no-build -- fixture --driver "$D" --app "$APP" --other "$APP" \
      --reps "$REPS" --out "$OUT/bench-$OS-$s-$i.json" >"$OUT/bench-$OS-$s-$i.log" 2>&1
    rc=$?; log "bench $s round $i rc=$rc"; if [ $rc -ne 0 ]; then tail -25 "$OUT/bench-$OS-$s-$i.log"; [ "$OS" = macos ] && pkill -f 'PantomimaMacTestApp|pantomima-spike|Bakeoff.Bench'; fi
  done
done
for f in "$OUT"/bench-*.log; do echo "==== $f"; tail -30 "$f"; done
for f in "$OUT"/bench-*.json; do echo "==== JSON $f"; cat "$f"; echo; done
for s in rust dotnet; do echo "==== conformance $s"; grep -B2 -A12 "Failed " "$OUT/conformance-$OS-$s.txt" | head -150; done
log done
