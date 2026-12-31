#!/usr/bin/env bash
# One-time preparation of the Azure VM (Ubuntu 24.04, D-75): Docker Engine with the Compose plugin, automatic
# security updates, and a daily database backup. Run once after the first SSH login:  bash deploy/vm/setup-vm.sh
set -euo pipefail

# Docker's own apt repository (docs.docker.com/engine/install/ubuntu).
sudo apt-get update
sudo apt-get install -y ca-certificates curl git unattended-upgrades
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo "$VERSION_CODENAME") stable" \
  | sudo tee /etc/apt/sources.list.d/docker.list >/dev/null
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
sudo systemctl enable --now docker
sudo usermod -aG docker "$USER"

# Security updates install themselves.
sudo dpkg-reconfigure -f noninteractive unattended-upgrades

# Daily backup at 02:30 server time (UTC), kept 14 days. It only runs while the VM is on.
here="$(cd "$(dirname "$0")" && pwd)"
# '|| true': a new VM has no crontab yet, and grep finding no lines must not stop the script (set -e).
( crontab -l 2>/dev/null | grep -v 'deploy/vm/backup.sh' || true ; echo "30 2 * * * bash $here/backup.sh >> $HOME/htu-backups/backup.log 2>&1" ) | crontab -
mkdir -p "$HOME/htu-backups"

echo "Done. Sign out and in again (so the docker group applies), then follow deploy/README.md step 6."
