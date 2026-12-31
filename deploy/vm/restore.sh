#!/usr/bin/env bash
# Restores a pg_dump (custom format) into the VM's database (D-75, D-77), e.g. the copy of the development database.
#   bash deploy/vm/restore.sh <file.dump> [--keep-accounts]
# Replaces everything in the database. The API is stopped meanwhile. A backup of the current state is made first.
# By default all accounts in the restored data are deleted, because development and demo accounts often share
# simple passwords (D-77: none on Azure); create the administrator afterwards with deploy/vm/create-admin.sh.
set -euo pipefail
file="${1:?Usage: restore.sh <file.dump> [--keep-accounts]}"
keep_accounts="${2:-}"
[ -f "$file" ] || { echo "No such file: $file"; exit 1; }
file="$(cd "$(dirname "$file")" && pwd)/$(basename "$file")"
cd "$(dirname "$0")/.."

docker compose exec -T db pg_restore --list < "$file" > /dev/null || { echo "Not a pg_dump custom-format file."; exit 1; }

if docker compose exec -T db psql -U htu -d htu_timetabling -qAtc "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL" | grep -q t; then
  bash vm/backup.sh _before-restore
fi

docker compose stop api
docker compose exec -T db psql -U htu -d postgres -v ON_ERROR_STOP=1 -qc "DROP DATABASE IF EXISTS htu_timetabling WITH (FORCE)" -c "CREATE DATABASE htu_timetabling OWNER htu"
docker compose exec -T db pg_restore -U htu -d htu_timetabling --no-owner --exit-on-error < "$file"

if [ "$keep_accounts" != "--keep-accounts" ]; then
  docker compose exec -T db psql -U htu -d htu_timetabling -v ON_ERROR_STOP=1 -qc "DELETE FROM users"
  echo "Accounts from the file were deleted. Create the administrator: bash deploy/vm/create-admin.sh <name>"
fi

# Newer code may have newer migrations than the file: apply them, then start the API again.
docker compose run --rm migrate
docker compose up -d api
echo "Restored from $file."
