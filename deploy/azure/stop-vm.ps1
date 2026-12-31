<#
.SYNOPSIS  Stops AND deallocates the Azure copy's VM (D-75), so its compute is no longer billed.
           Only the disk and the static IP cost money while it is off (a few dollars a month, see README).
           'az vm stop' alone, or shutting down inside Ubuntu, would keep the VM allocated and billed.
.EXAMPLE   .\deploy\azure\stop-vm.ps1
#>
param(
    [string] $ResourceGroup = "htu-timetabling-rg",
    [string] $VmName = "htu-timetabling-vm"
)
$ErrorActionPreference = "Stop"
az vm deallocate --resource-group $ResourceGroup --name $VmName
if ($LASTEXITCODE) { throw "az vm deallocate failed." }
& "$PSScriptRoot\status.ps1" -ResourceGroup $ResourceGroup -VmName $VmName
