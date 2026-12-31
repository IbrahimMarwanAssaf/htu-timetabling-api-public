#!/usr/bin/env bash
# Azure only (D-75, D-81): the VM stops and deallocates itself, so compute is no longer billed. Austria East has no
# auto-shutdown service. Uses the VM's own identity, whose role "HTU VM self switch-off" allows only reading and
# deallocating this VM. No password or key is stored.
#   self-switch-off.sh            deallocate now (cron: 19:00 UTC = 22:00 in Amman)
#   self-switch-off.sh --check    only check that the permission works
#   self-switch-off.sh --install  add the nightly cron job
set -euo pipefail
if [ "${1:-}" = "--install" ]; then
  self="$(cd "$(dirname "$0")" && pwd)/$(basename "$0")"
  mkdir -p "$HOME/htu-backups"
  ( crontab -l 2>/dev/null | grep -v 'self-switch-off.sh' || true ; echo "0 19 * * * bash $self >> $HOME/htu-backups/switch-off.log 2>&1" ) | crontab -
  crontab -l; exit 0
fi
imds="http://169.254.169.254/metadata"
id="$(curl -sf -H Metadata:true --noproxy '*' "$imds/instance/compute/resourceId?api-version=2021-02-01&format=text")"
token="$(curl -sf -H Metadata:true --noproxy '*' "$imds/identity/oauth2/token?api-version=2018-02-01&resource=https://management.azure.com/" \
  | python3 -c 'import json,sys; print(json.load(sys.stdin)["access_token"])')"
call() { curl -s -o /dev/null -w '%{http_code}' -H @<(printf 'Authorization: Bearer %s' "$token") "$@"; }
if [ "${1:-}" = "--check" ]; then
  code="$(call "https://management.azure.com$id?api-version=2024-07-01")"
  echo "Permission check: HTTP $code (200 = works)"; [ "$code" = 200 ]; exit
fi
code="$(call -X POST -H 'Content-Length: 0' "https://management.azure.com$id/deallocate?api-version=2024-07-01")"
echo "$(date -u +%FT%TZ) switch-off requested: HTTP $code (202 = accepted)"; [ "$code" = 202 ]
