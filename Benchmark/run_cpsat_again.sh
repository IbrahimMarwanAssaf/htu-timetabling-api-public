#!/usr/bin/env bash
# The 5 CP-SAT runs of D-58 again, after CP-SAT was changed to stop earlier (A6): one by one, 5 minutes apart, on mains power only.
ROOT="$(cd "$(dirname "$0")/.." && pwd -W)"; OUT="$ROOT/Benchmark/Results"
PW=$(sed -n 's/^HTU_PG_PASSWORD=//p' "$ROOT/htu-timetabling-api/.env.local" | tr -d '\r\n')
export ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Timetabling="Host=localhost;Port=5435;Database=htu_timetabling;Username=htu;Password=$PW"
power(){ powershell.exe -NoProfile -Command "(Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus | Select-Object -First 1).PowerOnline" | tr -d '\r\n'; }
say(){ echo "$(date +%H:%M:%S) $*"; }
cd "$ROOT/htu-timetabling-api/artifacts/bin/benchmark-margin" || exit 1
( while :; do echo "$(date '+%d %H:%M') mains=$(power)" >> "$TEMP/power-cpsat.log"; sleep 60; done ) & W=$!; trap 'kill $W' EXIT
for seed in 1 2 3 4 5; do
  [ "$seed" = 1 ] || sleep 300
  waited=0; until [ "$(power)" = True ]; do [ $waited = 0 ] && say "waiting for the charger"; waited=1; sleep 15; done
  say "seed $seed starts"
  ./Timetabling.Api.exe benchmark "Fall 2026/27" "Benchmark: Saturday 200" 600 --cpsat-seeds "$seed" --workers 8 --out "$OUT" 2>&1 | grep --line-buffered -vE "^(info|warn)|^ {6}"
  [ "${PIPESTATUS[0]}" = 0 ] || { say "STOP: seed $seed failed"; exit 1; }
done
./Timetabling.Api.exe benchmark "Fall 2026/27" "Benchmark: Saturday 200" 600 --cpsat-seeds 1,2,3,4,5 --workers 8 --out "$OUT" 2>&1 | grep -vE "^(info|warn)|^ {6}"   # nothing left to run: the final report
say finished
