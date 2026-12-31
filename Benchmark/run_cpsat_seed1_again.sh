#!/usr/bin/env bash
# Seed 1 again: Brave was open during its first run. Repeats only this seed.
ROOT="$(cd "$(dirname "$0")/.." && pwd -W)"; R="$ROOT/Benchmark/Results"; N=benchmark-600s-8w-8b4bc5041a4ff9f1-faaa20fa
PW=$(sed -n 's/^HTU_PG_PASSWORD=//p' "$ROOT/htu-timetabling-api/.env.local" | tr -d '\r\n')
export ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Timetabling="Host=localhost;Port=5435;Database=htu_timetabling;Username=htu;Password=$PW"
power(){ powershell.exe -NoProfile -Command "(Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus | Select-Object -First 1).PowerOnline" | tr -d '\r\n'; }
say(){ echo "$(date +%H:%M:%S) $*"; }
# The first result was set aside in Results/brave-open and its row taken out of the main CSV on 16-12, 13:41; the first try of
# this repeat then stopped at the sign-in to the database, before any solving (.env.local had got a second line).
cd "$ROOT/htu-timetabling-api/artifacts/bin/benchmark-margin" || exit 1
( while :; do echo "$(date '+%d %H:%M') mains=$(power)" >> "$TEMP/power-cpsat.log"; sleep 60; done ) & W=$!; trap 'kill $W' EXIT
until [ "$(power)" = True ]; do say "waiting for the charger"; sleep 15; done
say "seed 1 again"
./Timetabling.Api.exe benchmark "Fall 2026/27" "Benchmark: Saturday 200" 600 --cpsat-seeds 1,2,3,4,5 --workers 8 --out "$R" 2>&1 | grep --line-buffered -vE "^(info|warn)|^ {6}"
say "seed 1 finished"
