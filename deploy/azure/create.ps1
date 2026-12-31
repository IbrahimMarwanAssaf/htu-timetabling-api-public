<#
.SYNOPSIS
  Creates the Azure copy's resources (D-75, D-80): resource group, static public IP, network security group, Ubuntu 24.04 VM.
  Costs money while the VM runs. Run it only after the owner has approved this step.

.DESCRIPTION
  The NSG allows only SSH (22) from the owner's IP address, and HTTP (80) and HTTPS (443) from anywhere; Caddy
  redirects HTTP to HTTPS (D-77). Auto-shutdown deallocates the VM every evening as a safety net against
  forgotten VMs; start it again with start-vm.ps1.
  -WhatIf prints the az commands without running them.

.EXAMPLE
  .\deploy\azure\create.ps1 -OwnerIp 203.0.113.7 -WhatIf
  .\deploy\azure\create.ps1 -OwnerIp 203.0.113.7
#>
param(
    # The owner's public IPv4 address, the only one allowed to use SSH (find it with: curl ifconfig.me).
    [Parameter(Mandatory)] [string] $OwnerIp,
    [string] $ResourceGroup = "htu-timetabling-rg",
    [string] $VmName = "htu-timetabling-vm",
    # The regions the Azure for Students policy allows (D-80); others are refused.
    [ValidateSet("uaenorth", "italynorth", "germanywestcentral", "francecentral", "austriaeast")]
    [string] $Location = "austriaeast",
    # D-81: demos only, runs stay on the laptop. Standard_B4as_v2 = 4 vCPU, 16 GiB, burstable. Checked 21-12-2026:
    # only Austria East offers this subscription 4-vCPU sizes; Standard_D4as_v4 and Standard_F4s_v2 are refused.
    [string] $Size = "Standard_B4as_v2",
    [string] $AdminUser = "azureuser",
    # Your SSH public key; created with ssh-keygen -t ed25519 if missing (README step 2).
    [string] $SshPublicKeyPath = "$HOME\.ssh\id_ed25519.pub",
    [int] $OsDiskGb = 64,
    # StandardSSD_LRS is enough for this load and costs less than Premium SSD while the VM is off.
    [string] $DiskSku = "StandardSSD_LRS",
    # Daily automatic deallocation, in UTC (19:00 UTC = 22:00 in Amman). Empty to switch it off.
    [string] $AutoShutdownUtc = "1900",
    [switch] $WhatIf
)
$ErrorActionPreference = "Stop"

if ($OwnerIp -notmatch '^\d{1,3}(\.\d{1,3}){3}$') { throw "OwnerIp must be an IPv4 address like 203.0.113.7." }
if (-not $WhatIf -and -not (Test-Path $SshPublicKeyPath)) { throw "No SSH public key at $SshPublicKeyPath. Run: ssh-keygen -t ed25519" }

$ip = "$VmName-ip"
$nsg = "$VmName-nsg"
$commands = @(
    , @("group", "create", "--name", $ResourceGroup, "--location", $Location)
    , @("network", "public-ip", "create", "--resource-group", $ResourceGroup, "--name", $ip,
        "--sku", "Standard", "--allocation-method", "Static", "--version", "IPv4")
    , @("network", "nsg", "create", "--resource-group", $ResourceGroup, "--name", $nsg)
    , @("network", "nsg", "rule", "create", "--resource-group", $ResourceGroup, "--nsg-name", $nsg,
        "--name", "ssh-owner-only", "--priority", "100", "--direction", "Inbound", "--access", "Allow",
        "--protocol", "Tcp", "--source-address-prefixes", "$OwnerIp/32", "--destination-port-ranges", "22")
    , @("network", "nsg", "rule", "create", "--resource-group", $ResourceGroup, "--nsg-name", $nsg,
        "--name", "http", "--priority", "110", "--direction", "Inbound", "--access", "Allow",
        "--protocol", "Tcp", "--source-address-prefixes", "Internet", "--destination-port-ranges", "80")
    , @("network", "nsg", "rule", "create", "--resource-group", $ResourceGroup, "--nsg-name", $nsg,
        "--name", "https", "--priority", "120", "--direction", "Inbound", "--access", "Allow",
        "--protocol", "*", "--source-address-prefixes", "Internet", "--destination-port-ranges", "443")
    , @("vm", "create", "--resource-group", $ResourceGroup, "--name", $VmName, "--location", $Location,
        "--image", "Canonical:ubuntu-24_04-lts:server:latest", "--size", $Size,
        "--admin-username", $AdminUser, "--ssh-key-values", $SshPublicKeyPath, "--authentication-type", "ssh",
        "--public-ip-address", $ip, "--nsg", $nsg,
        "--os-disk-size-gb", "$OsDiskGb", "--storage-sku", $DiskSku)
)
if ($AutoShutdownUtc -and $Location -eq "austriaeast") {
    # Checked 21-12-2026: Azure does not offer the auto-shutdown service in Austria East.
    Write-Warning "Azure has no auto-shutdown in austriaeast: always switch the VM off yourself with stop-vm.ps1."
} elseif ($AutoShutdownUtc) {
    $commands += , @("vm", "auto-shutdown", "--resource-group", $ResourceGroup, "--name", $VmName, "--time", $AutoShutdownUtc)
}
$commands += , @("network", "public-ip", "show", "--resource-group", $ResourceGroup, "--name", $ip, "--query", "ipAddress", "--output", "tsv")

function Format-Az([string[]] $a) { "az " + (($a | ForEach-Object { if ($_ -match '[\s"]') { "`"$_`"" } else { $_ } }) -join " ") }

if ($WhatIf) {
    Write-Host "WhatIf: these commands would run (nothing was created):"
    $commands | ForEach-Object { Write-Host ("  " + (Format-Az $_)) }
    return
}

foreach ($c in $commands) {
    Write-Host (Format-Az $c)
    & az @c
    if ($LASTEXITCODE) { throw "Failed: $(Format-Az $c)" }
}
Write-Host "Created. The last line above is the static IP: point the DNS A records at it (README step 4)."
