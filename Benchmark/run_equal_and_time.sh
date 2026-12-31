#!/usr/bin/env bash
# 10 CP-SAT and 10 GA runs with the same seeds, 600 s each, then the time study (3 + 3 runs of 1800 s; RPT-009).
# On a copy of the database, so the saved timetables never reach the real one. Mains power only.
# Finished runs are kept; an interrupted or crashed run is repeated with its seed, at most twice. run_equal_and_time.sh [check]
ROOT="$(cd "$(dirname "$0")/.." && pwd -W)"; OUT="$ROOT/Benchmark/Results/Equal_10x10"; STUDY="$ROOT/Benchmark/Results/Time_study"
PW=$(sed -n 's/^HTU_PG_PASSWORD=//p' "$ROOT/htu-timetabling-api/.env.local" | tr -d '\r\n')
export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development ConnectionStrings__Timetabling="Host=localhost;Port=5435;Database=htu_bench_equal;Username=htu;Password=$PW"
T="Fall 2026/27"; W="Benchmark: Saturday 200"
power(){ powershell.exe -NoProfile -Command "(Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus | Select-Object -First 1).PowerOnline" | tr -d '\r\n'; }
say(){ echo "$(date '+%d %H:%M:%S') $*"; }
mkdir -p "$OUT" "$STUDY"; cd "$ROOT/htu-timetabling-api/artifacts/night/bin/Timetabling.Api/release" || exit 1
run(){ ./Timetabling.Api.exe benchmark "$@" --workers 8 2>&1 | grep --line-buffered -vE "^(info|warn)|^ {6}"; return "${PIPESTATUS[0]}"; }
try(){ for n in 1 2 3; do until [ "$(power)" = True ]; do say "waiting for the charger"; sleep 60; done; run "$@" && return 0; say "FAILED attempt $n: $*"; sleep 60; done; return 1; }
if [ "$1" = check ]; then run "$T" "$W" 10 --cpsat-seeds 1 --ga-seeds 1 --out "$TEMP/bench-check" && say "check ok, mains=$(power)"; exit; fi
( while :; do echo "$(date '+%d %H:%M') mains=$(power)" >> "$TEMP/power-equal.log"; sleep 60; done ) & P=$!; trap 'kill $P' EXIT
for s in 1 2 3 4 5 6 7 8 9 10; do say "== seed $s"; try "$T" "$W" 600 --cpsat-seeds $s --ga-seeds $s --save-versions --out "$OUT"; sleep 120; done
say "== time study"; try time "$T" "$W" 1800 --seeds 1,2,3 --rest 120 --out "$STUDY"
say finished
