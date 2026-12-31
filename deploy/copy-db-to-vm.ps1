<#
.SYNOPSIS
  Copies the development database from this laptop to the Azure VM (D-75; real data allowed with conditions, D-77).

.DESCRIPTION
  1. pg_dump (custom format) inside the local container htu-timetabling-pg, read only;
  2. scp of the file to the VM;
  3. deploy/vm/restore.sh on the VM, which backs up the VM's current database, replaces it, deletes the copied
     accounts (no shared demo passwords on Azure, D-77) and applies newer migrations.
  Nothing is changed on the laptop. The dump file stays in -OutFolder; delete it when no longer needed.

.EXAMPLE
  .\deploy\copy-db-to-vm.ps1 -VmHost htu-timetabling.app
  .\deploy\copy-db-to-vm.ps1 -VmHost 20.1.2.3 -User azureuser -KeepAccounts
#>
param(
    [Parameter(Mandatory)] [string] $VmHost,
    [string] $User = "azureuser",
    [string] $Container = "htu-timetabling-pg",
    [string] $Database = "htu_timetabling",
    [string] $OutFolder = "$HOME\htu-db-backups",
    # Folder of this repository on the VM (README step 6).
    [string] $RemoteRepo = "~/htu",
    [switch] $KeepAccounts
)
$ErrorActionPreference = "Stop"

New-Item -ItemType Directory -Force $OutFolder | Out-Null
$stamp = Get-Date -Format "yyyy-MM-dd_HHmm"
$name = "${Database}_${stamp}_for-azure.dump"
$local = Join-Path $OutFolder $name

Write-Host "1/3 Dumping $Database from $Container ..."
# Dump inside the container, then copy the file out (a PowerShell pipe would damage the binary file).
docker exec $Container pg_dump -U htu -d $Database -Fc -f "/tmp/$name"
if ($LASTEXITCODE) { throw "pg_dump failed." }
docker cp "${Container}:/tmp/$name" $local
docker exec $Container rm "/tmp/$name"
if ($LASTEXITCODE) { throw "Copying the dump out of the container failed." }
Write-Host ("    {0} ({1:N1} MB)" -f $local, ((Get-Item $local).Length / 1MB))

Write-Host "2/3 Copying to ${User}@${VmHost} ..."
scp $local "${User}@${VmHost}:~/$name"
if ($LASTEXITCODE) { throw "scp failed." }

Write-Host "3/3 Restoring on the VM ..."
$keep = if ($KeepAccounts) { " --keep-accounts" } else { "" }
ssh -t "${User}@${VmHost}" "bash $RemoteRepo/deploy/vm/restore.sh ~/$name$keep && rm ~/$name"
if ($LASTEXITCODE) { throw "Restore on the VM failed. The dump is still at ~/$name on the VM." }
Write-Host "Done."
