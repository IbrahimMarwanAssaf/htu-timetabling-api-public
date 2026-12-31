<#
.SYNOPSIS  Shows whether the Azure copy's VM is running (billed) or deallocated, its size and its IP (D-75).
.EXAMPLE   .\deploy\azure\status.ps1
#>
param(
    [string] $ResourceGroup = "htu-timetabling-rg",
    [string] $VmName = "htu-timetabling-vm"
)
$ErrorActionPreference = "Stop"
$state = az vm get-instance-view --resource-group $ResourceGroup --name $VmName `
    --query "instanceView.statuses[?starts_with(code, 'PowerState/')].displayStatus | [0]" --output tsv
if ($LASTEXITCODE) { throw "Could not read the VM. Signed in (az login)? Right resource group and name?" }
$size = az vm show --resource-group $ResourceGroup --name $VmName --query "hardwareProfile.vmSize" --output tsv
$ip = az vm list-ip-addresses --resource-group $ResourceGroup --name $VmName `
    --query "[0].virtualMachine.network.publicIpAddresses[0].ipAddress" --output tsv
Write-Host "VM:     $VmName ($size) in $ResourceGroup"
Write-Host "State:  $state"
Write-Host "IP:     $ip"
if ($state -eq "VM running") { Write-Host "Billing: compute is billed now. Stop with .\deploy\azure\stop-vm.ps1" }
elseif ($state -eq "VM deallocated") { Write-Host "Billing: compute not billed; disk and IP only." }
else { Write-Host "Billing: '$state' may still be billed. Use stop-vm.ps1 to deallocate." }
