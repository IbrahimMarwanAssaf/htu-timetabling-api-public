#!/usr/bin/env bash
# Backup of the VM's database (D-75): pg_dump in custom format to ~/htu-backups, keeping the last 14 days.
#   bash deploy/vm/backup.sh [label]    e.g. label "_before-restore". Copy backups to the laptop with scp (README, "Backups").
set -euo pipefail
cd "$(dirname "$0")/.."
dir="$HOME/htu-backups"
mkdir -p "$dir"
file="$dir/htu_timetabling_$(date -u +%Y-%m-%d_%H%M%S)${1:-}.dump"
docker compose exec -T db pg_dump -U htu -d htu_timetabling -Fc > "$file.part"
mv "$file.part" "$file"
# A quick check that the file is a readable archive.
docker compose exec -T db pg_restore --list < "$file" > /dev/null
find "$dir" -name 'htu_timetabling_*.dump' -mtime +14 -delete
echo "Backup written: $file ($(du -h "$file" | cut -f1))"
