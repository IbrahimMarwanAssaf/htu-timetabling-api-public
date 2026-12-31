#!/usr/bin/env bash
# Creates an administrator account (FR-001, D-32) with the API's create-admin command.
#   bash deploy/vm/create-admin.sh <userName>
# The password is typed twice at a hidden prompt (nothing is stored). Alternatively put HTU_ADMIN_PASSWORD=... in
# deploy/.env for this one run and delete that line right after. Use a long, unique password (D-77).
set -euo pipefail
name="${1:?Usage: create-admin.sh <userName>}"
cd "$(dirname "$0")/.."
password="$(grep -E '^HTU_ADMIN_PASSWORD=' .env 2>/dev/null | cut -d= -f2- || true)"
if [ -n "$password" ]; then
  HTU_ADMIN_PASSWORD="$password" docker compose run --rm -e HTU_ADMIN_PASSWORD api create-admin "$name"
  echo "Now delete the HTU_ADMIN_PASSWORD line from deploy/.env."
else
  docker compose run --rm api create-admin "$name"
fi
