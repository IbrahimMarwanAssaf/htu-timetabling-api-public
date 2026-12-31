#!/usr/bin/env bash
# Switches the AI assistant on (FR-045, D-70): asks for the Groq key at a hidden prompt, writes it to deploy/.env
# on this machine only, and restarts the API. Instructor names are coded before anything is sent (D-71, D-77).
#   bash deploy/vm/enable-ai.sh          bash deploy/vm/enable-ai.sh --off
set -euo pipefail
cd "$(dirname "$0")/.."
umask 077
provider=OpenAiCompatible; key=""
if [ "${1:-}" = "--off" ]; then provider=Off
else
  read -rsp "Paste the Groq key (nothing is shown), then press Enter: " key; echo
  key="$(printf '%s' "$key" | tr -d '[:space:]')"
  [ -n "$key" ] || { echo "No key given; nothing changed."; exit 1; }
fi
tmp="$(mktemp .env.XXXX)"
grep -vE '^HTU_AI_(PROVIDER|KEY)=' .env > "$tmp"
printf 'HTU_AI_PROVIDER=%s\nHTU_AI_KEY=%s\n' "$provider" "$key" >> "$tmp"
mv "$tmp" .env; chmod 600 .env
docker compose up -d --no-build api
echo "AI assistant: $provider."
