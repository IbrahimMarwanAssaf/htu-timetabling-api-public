# Online copy: running the whole system at https://htu-timetabling.app

This folder puts the timetabling system on **one Ubuntu 24.04 VM** (D-75), with real data allowed under the D-77
conditions. The VM is only for previews and demos: the official benchmark stays the laptop's (D-75). **You switch the
VM on and off yourself**, and it costs money only while it is on, apart from a few dollars a month for its disk and IP
address.

Everything except the section **Provider: Azure** works on any provider's Ubuntu 24.04 VM. The chosen provider is
Azure for Students with a 4-vCPU VM in Austria East (D-81). It only shows that the system is
deployed: **runs are made and shown on the laptop**, and the two systems stay separate after the first setup (step 6). Nothing has been created on Azure yet: each Azure step needs
your approval when you do it.

## What runs on the VM

```
Internet ──► Caddy (ports 80, 443) ──┬─ /        the built frontend (static files)
                                     └─ /api/*   the API (ASP.NET Core, port 8080, not public)
                                                     └─ PostgreSQL 18 (port 5432, not public; data on a volume)
```

- **Caddy** is the only public part. It gets a free **Let's Encrypt** certificate for `htu-timetabling.app`
  by itself, renews it, and redirects every `http://` address to `https://` (D-77: HTTPS only). It also sends HSTS,
  so browsers keep using HTTPS.
- The frontend and the API are on **the same domain**, so the sign-in cookie and the antiforgery check work
  exactly as on the laptop.
- All passwords and keys are in `deploy/.env` **on the VM only**. That file is never committed.

| File | What it is |
|---|---|
| `docker-compose.yml` | The four services: `db`, `migrate` (updates the database, then stops), `api`, `web` |
| `api.Dockerfile` | Builds the API (Release, Linux) |
| `web.Dockerfile`, `Caddyfile` | Builds the frontend from the partner's repository and serves it with Caddy |
| `.env.example` | Template for `deploy/.env` (placeholders only) |
| `azure/create.ps1` | Azure only: creates the resources (`-WhatIf` only prints the commands) |
| `azure/start-vm.ps1`, `stop-vm.ps1`, `status.ps1` | Azure only: switch the VM on and off, and check it |
| `push-code-to-vm.ps1` | Sends the committed code to the VM and rebuilds it there |
| `copy-db-to-vm.ps1` | Copies the laptop's development database to the VM |
| `vm/setup-vm.sh` | One-time setup on the VM: Docker, security updates, daily backup |
| `vm/backup.sh`, `vm/restore.sh`, `vm/create-admin.sh` | Backups, restoring a dump, creating an administrator |

All PowerShell commands below run **on the laptop**, from the main project folder
(`...\Grad Project\Implmentation`). Commands marked *on the VM* run in the SSH session.

## Step 1. The VM

You need, at any provider:
- **Ubuntu 24.04 LTS**, x86-64, 4 vCPU (D-80; more is better for the solvers), at least 8 GiB memory, a 64 GiB disk;
- a **static public IPv4 address** (it must stay the same across stop and start, because DNS points at it);
- a firewall that lets in only **22** (SSH, from your own IP address only), **80** and **443** (from anywhere);
- SSH sign-in with a key, user `azureuser` (or pass `-User` to the scripts).

For Azure, the section **Provider: Azure** below does all of this with one script. Write down the **static IP**.

Set `SOLVER_WORKERS` in `deploy/.env` (step 4) to the VM's vCPU count: 4 on the Azure copy. It is the default
number of solver threads of a run (`Solver__Workers`); the Runs page uses that default.

## Step 2. DNS at Name.com

In Name.com → My Domains → `htu-timetabling.app` → **Manage DNS Records**:

| Type | Host | Answer | TTL |
|---|---|---|---|
| A | *(empty, i.e. `@`)* | the static IP | 300 |
| A | `www` | the static IP | 300 |

Delete any parking or forwarding records for `@` and `www` that Name.com added. Check after a few minutes:
```powershell
Resolve-DnsName htu-timetabling.app
Resolve-DnsName www.htu-timetabling.app
```
Both must show the static IP **before** step 5, or Caddy cannot get the certificate.

## Step 3. Prepare the VM (once)

Send the code from the laptop (the main checkout, on `main`; the first SSH connection asks you to accept the VM's
key: answer `yes`):
```powershell
.\deploy\push-code-to-vm.ps1 -VmHost <static IP>
```
Then sign in to the VM and run the setup:
```powershell
ssh azureuser@<static IP>
```
*On the VM:*
```bash
bash ~/htu/deploy/vm/setup-vm.sh
exit
```
Sign in again (`ssh azureuser@<static IP>`), so Docker can be used without `sudo`.

## Step 4. The secrets file

*On the VM:*
```bash
cd ~/htu/deploy
cp .env.example .env
openssl rand -base64 24      # run it, use the output as DB_PASSWORD
nano .env                    # set DB_PASSWORD; leave the site addresses as they are
chmod 600 .env
```
- `DB_PASSWORD`: long and random. Nobody types it; only the API uses it.
- AI assistant: leave `HTU_AI_PROVIDER=Off` here. To switch it on later, run `bash ~/htu/deploy/vm/enable-ai.sh` on the VM
  and paste the Groq key at the hidden prompt (`--off` switches it off).
  Instructor names are coded before anything is sent (D-71, D-77). Type the key into the file on the VM; don't copy
  the laptop's `.env.local` there.

## Step 5. First start

*On the VM:*
```bash
cd ~/htu/deploy
docker compose up -d --build       # the first build takes several minutes
docker compose ps                  # db healthy, migrate exited (0), api and web up
docker compose logs web | grep -i certificate
```
You should see `certificate obtained successfully` for `htu-timetabling.app` and `www.htu-timetabling.app`.
Open https://htu-timetabling.app: the sign-in page appears.

## Step 6. Data (real data allowed, D-77)

Either copy the laptop's development database (recommended for a demo), or start empty and import.

**Copy the development database** (laptop, with `htu-timetabling-pg` running):
```powershell
.\deploy\copy-db-to-vm.ps1 -VmHost <static IP>
```
It dumps the database (read only), copies it to the VM, backs up the VM's current database, restores, **deletes
all accounts from the copy** (development and demo accounts often share simple passwords, which D-77 rules out) and
applies any newer migrations. `-KeepAccounts` keeps them; only use it if every account has a strong, unique password.

**Or import the source files** (*on the VM*, after copying `SourceData` there with `scp -r`):
```bash
docker compose run --rm -v ~/SourceData:/data:ro api import /data
```

## Step 7. The administrator account

*On the VM:*
```bash
bash ~/htu/deploy/vm/create-admin.sh <name>
```
Type a long, unique password twice (hidden). Then sign in at https://htu-timetabling.app and create the other
accounts on the Accounts page, each with its own strong password. **No shared demo passwords** (D-77): for a demo,
make accounts for that demo and deactivate them afterwards.

## Step 8. Updating the code

After a merge into `main` (laptop, main checkout on `main`, frontend repository pulled):
```powershell
.\deploy\push-code-to-vm.ps1 -VmHost htu-timetabling.app -Up
```
It sends only committed code, rebuilds, applies new migrations (the `migrate` service) and restarts. Sign-ins
survive, because the cookie keys are on a volume.

## Backups

- `setup-vm.sh` schedules `vm/backup.sh` daily at 02:30 UTC (only when the VM is on), keeping 14 days in
  `~/htu-backups`. `restore.sh` also makes one before it replaces anything.
- Make one by hand and copy it to the laptop:
  ```bash
  bash ~/htu/deploy/vm/backup.sh          # on the VM
  ```
  ```powershell
  scp "azureuser@htu-timetabling.app:~/htu-backups/*.dump" $HOME\htu-db-backups\
  ```
- Restore one: `bash ~/htu/deploy/vm/restore.sh ~/htu-backups/<file>.dump --keep-accounts` (on the VM).
- The disk survives stop/start. It is lost only when the resource group is deleted, so copy a backup to the laptop
  first.

## Provider: Azure (D-75, D-80)

### Costs (list prices from the Azure Retail Prices API, checked 21-12-2026, Austria East, US dollars)

Your Azure for Students credit pays for these until it runs out. Taxes are not included; check the
[pricing calculator](https://azure.microsoft.com/pricing/calculator/) before creating.

| Part | Price | While on | While off (deallocated) |
|---|---|---|---|
| VM `Standard_B4as_v2` (4 vCPU, 16 GiB, Linux, burstable) | $0.173 per hour | billed | **not billed** |
| OS disk, Standard SSD E6 (64 GiB) | $5.41 per month | billed | billed |
| Static public IP (Standard) | $0.005 per hour (≈ $3.65 per month) | billed | billed |
| Outgoing traffic | first 100 GB a month free | – | – |

- **On:** about **$0.19 per hour** with everything, e.g. a 3-hour demo ≈ $0.60, 8 hours ≈ $1.50.
- **Off:** about **$9 per month** (disk + IP).
- Left on by mistake for a whole month: about $135. That is why the VM **switches itself off** every evening at 22:00
  Amman time (19:00 UTC). Austria East has no Azure auto-shutdown, so the VM does it with `azure/self-switch-off.sh`.
- With $100 of credit: roughly 500 hours on, or about eleven months off.
- To stop all costs for good, delete the resource group (below).

### Limits of the Azure for Students subscription (checked 20-12-2026, D-80)

- Allowed regions (a policy refuses others): `austriaeast` (default), `uaenorth`, `italynorth`,
  `germanywestcentral`, `francecentral`. Only `austriaeast` offers 4-vCPU sizes (21-12-2026, D-81). `create.ps1 -Location` only accepts these.
- At most 6 vCPU per region and 4 per VM family, so 4 vCPU is the largest single VM.
- `Microsoft.Compute` is registered.

### A. Sign in and check the quota

```powershell
az login
az account show --output table
az vm list-usage --location austriaeast --output table
```
The subscription must be the Azure for Students one. In the usage list, **Total Regional vCPUs** and the family of
the size (**Standard Basv2 Family vCPUs** for `Standard_B4as_v2`) must each have 4 free. A free quota does not mean the
size is offered: check `restrictions` too, e.g. `az vm list-skus --location austriaeast --size Standard_B4as_v2 --all`.

### B. SSH key

If `C:\Users\<you>\.ssh\id_ed25519.pub` does not exist:
```powershell
ssh-keygen -t ed25519
```
Give it a passphrase. The private key never leaves the laptop.

### C. Create the resources

1. Find your public IP address (only this address may use SSH):
   ```powershell
   (Invoke-RestMethod https://ifconfig.me/ip).Trim()
   ```
2. See what would be created, without creating anything:
   ```powershell
   .\deploy\azure\create.ps1 -OwnerIp <your IP> -WhatIf
   ```
3. When you are ready to pay for it, run it without `-WhatIf`.
   It creates the resource group `htu-timetabling-rg`, a static public IP, a network security group (SSH from your IP
   only, 80 and 443 from anywhere), and the VM `htu-timetabling-vm` (Ubuntu 24.04). The last line it prints is the
   **static IP**. Then continue with step 2 (DNS).

If your home IP changes later, SSH stops working; update the rule:
```powershell
az network nsg rule update -g htu-timetabling-rg --nsg-name htu-timetabling-vm-nsg -n ssh-owner-only --source-address-prefixes <new IP>/32
```

### D. Switching on and off (D-75)

On the laptop:
```powershell
.\deploy\azure\start-vm.ps1      # about a minute until the site answers
.\deploy\azure\status.ps1        # running (billed) or deallocated
.\deploy\azure\stop-vm.ps1       # deallocates: compute is no longer billed
```
- Always stop with `stop-vm.ps1` (or **Stop** in the portal). Shutting down inside Ubuntu leaves the VM allocated
  and **still billed**.
- The containers start by themselves when the VM starts. The IP stays the same, so DNS needs no change.
- The switch-off at 22:00 Amman time is a cron job on the VM (`azure/self-switch-off.sh`, log in
  `~/htu-backups/switch-off.log`). It uses the VM's own identity with the role *HTU VM self switch-off*, which allows
  only reading and deallocating this VM. A VM started after 22:00 stays on until the next evening.

### E. Removing everything (stops all costs)

```powershell
az group delete --name htu-timetabling-rg
```
Then remove the two A records at Name.com.

## If the certificate fails

Caddy retries by itself, but Let's Encrypt limits failed attempts (about 5 per hour per domain), so fix the cause
first:
1. `docker compose logs web` on the VM shows the reason.
2. **DNS:** `Resolve-DnsName htu-timetabling.app` must show the VM's static IP (step 2). New records can take up to an
   hour; a wrong old record can take longer.
3. **Ports:** 80 and 443 must be open in the provider's firewall (on Azure the NSG; `create.ps1` does that) and nothing else on the VM may use them.
   Let's Encrypt checks over port 80 or 443 from the internet.
4. **CAA records:** if Name.com has a CAA record for the domain, it must allow `letsencrypt.org`.
5. After fixing: `docker compose restart web`.

While there is no certificate, browsers show nothing for `htu-timetabling.app` at all: `.app` domains are HTTPS-only
in every browser.

## Using the Name.com certificate instead (not recommended)

Name.com offers a free SSL certificate with the domain. To use it:
1. In Name.com, create the certificate for `htu-timetabling.app` and `www.htu-timetabling.app` and download the
   certificate (with its chain) and the private key.
2. Copy both to the VM, e.g. `~/htu/deploy/certs/fullchain.pem` and `privkey.pem` (`chmod 600` the key; never
   commit them).
3. Mount the folder into the `web` service (`- ./certs:/certs:ro`) and, in the `Caddyfile`, add
   `tls /certs/fullchain.pem /certs/privkey.pem` inside both site blocks.

**Recommendation: keep Let's Encrypt.** It needs no files, renews itself every 60–90 days with no action, and is
trusted by all browsers. The Name.com certificate must be renewed and copied again by hand before it expires
(usually after a year), and a forgotten renewal makes the whole site unreachable.

## Checked on the laptop (20-12-2026)

The full stack ran with Docker on the laptop under a test name (`localhost`, Caddy's local certificate, ports 8088
and 8443), with its own throwaway database, then was removed:
- `http://` redirects to `https://`; HSTS is sent; the app and its deep links load;
- sign-in, `/api/auth/me`, a POST with the antiforgery header (and refused without it), sign-out;
- the cookies are `Secure`, the session cookie `HttpOnly` and `SameSite=Strict`;
- a plain-HTTP request to the antiforgery endpoint is refused in Production, as intended (HTTPS only);
- sign-in through the browser, Home and Timetable with imported data;
- a 25-second CP-SAT run and a 25-second GA run inside the Linux container;
- backup, restore (with and without accounts), create-admin; a session survives an API restart.
