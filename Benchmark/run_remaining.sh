#!/usr/bin/env bash
# The 13 remaining D-58 runs in blocks of three, 5 minutes apart, on mains power only. run_remaining.sh [check]
ROOT="$(cd "$(dirname "$0")/.." && pwd -W)"; S="$TEMP"; OUT="$ROOT/Benchmark/Results"
PW=$(sed -n 's/^HTU_PG_PASSWORD=//p' "$ROOT/htu-timetabling-api/.env.local" | tr -d '\r\n')
export ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Timetabling="Host=localhost;Port=5435;Database=htu_timetabling;Username=htu;Password=$PW"
power(){ powershell.exe -NoProfile -Command "(Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus | Select-Object -First 1).PowerOnline" | tr -d '\r\n'; }
say(){ echo "$(date +%H:%M:%S) $*"; }
cd "$ROOT/htu-timetabling-api/artifacts/bin/benchmark" || exit 1
run(){ ./Timetabling.Api.exe benchmark "Fall 2026/27" "Benchmark: Saturday 200" 600 "$@" --workers 8 --out "$OUT" 2>&1 | grep --line-buffered -vE "^(info|warn)|^ {6}"; return "${PIPESTATUS[0]}"; }
# Data, template or program changed = another file name: stop before any long run.
run --cpsat-seeds 3 --ga-seeds 2 || exit 1
[ "$(ls "$OUT"/benchmark-600s-*.csv | wc -l)" = 1 ] || { say "STOP: the data or the template changed; the new runs would not match the saved ones"; exit 3; }
[ "$1" = check ] && { say "check ok, mains=$(power)"; exit 0; }
( while :; do echo "$(date '+%d %H:%M') mains=$(power)" >> "$S/power-night.log"; sleep 60; done ) & W=$!; trap 'kill $W' EXIT
block(){ until [ "$(power)" = True ]; do say "waiting for the charger"; sleep 60; done; say "block: $*"; run "$@" || exit 1; }
block --cpsat-seeds 1 --ga-seeds 1,3; sleep 300
block --cpsat-seeds 2 --ga-seeds 4,5; sleep 300
block --cpsat-seeds 4 --ga-seeds 6,7; sleep 300
block --cpsat-seeds 5 --ga-seeds 8,9; sleep 300
block --ga-seeds 10
run --cpsat-seeds 1,2,3,4,5 --ga-seeds 1,2,3,4,5,6,7,8,9,10   # nothing left to run: writes the final report
say finished
