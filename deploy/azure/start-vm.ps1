<#
.SYNOPSIS  Starts the Azure copy's VM (D-75). Compute is billed from now until stop-vm.ps1.
.EXAMPLE   .\deploy\azure\start-vm.ps1
#>
param(
    [string] $ResourceGroup = "htu-timetabling-rg",
    [string] $VmName = "htu-timetabling-vm"
)
$ErrorActionPreference = "Stop"
az vm start --resource-group $ResourceGroup --name $VmName
if ($LASTEXITCODE) { throw "az vm start failed." }
Write-Host "Started. The containers start by themselves; the site answers within about a minute: https://htu-timetabling.app"
Write-Host "Remember: .\deploy\azure\stop-vm.ps1 when done (the VM is billed per hour while it runs)."
