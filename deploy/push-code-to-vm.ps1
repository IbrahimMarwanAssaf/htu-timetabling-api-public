<#
.SYNOPSIS
  Copies the committed code to the Azure VM and (with -Up) rebuilds and restarts the system there (D-75).

.DESCRIPTION
  Uses 'git archive', so only committed files are sent (plus the private import-reference.json) and the VM needs no GitHub access or keys:
    - this repository's deploy/ and htu-timetabling-api/ folders (no SourceData, no spec, no .env files);
    - the partner's frontend repository's frontend/ folder (only read here, never changed).
  On the VM they go to ~/htu (deploy/.env there is kept). Deploy from main after a merge: check out main first.

.EXAMPLE
  .\deploy\push-code-to-vm.ps1 -VmHost htu-timetabling.app -Up
#>
param(
    [Parameter(Mandatory)] [string] $VmHost,
    [string] $User = "azureuser",
    # The partner's repository; in the main checkout it is the htu-timetabling folder next to deploy/.
    [string] $FrontendRepo,
    [string] $Ref = "HEAD",
    [string] $FrontendRef = "HEAD",
    [string] $RemoteRepo = "~/htu",
    [switch] $Up
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $FrontendRepo) { $FrontendRepo = Join-Path $root "htu-timetabling" }
if (-not (Test-Path (Join-Path $FrontendRepo "frontend\package.json"))) { throw "No frontend at $FrontendRepo\frontend. Pass -FrontendRepo." }

$tmp = Join-Path ([IO.Path]::GetTempPath()) "htu-deploy"
New-Item -ItemType Directory -Force $tmp | Out-Null
$api = Join-Path $tmp "api.tar.gz"
$web = Join-Path $tmp "web.tar.gz"
# The importer's private reference file (instructor names) is not in Git; send it along if it is here.
$refDir = "htu-timetabling-api/src/Timetabling.Infrastructure/Import/Reference/"
$private = @()
if (Test-Path (Join-Path $root "${refDir}import-reference.json")) {
    $private = @("--prefix=$refDir", "--add-file=${refDir}import-reference.json", "--prefix=")
} else { Write-Warning "import-reference.json is missing: the server gets the sample without instructor names." }
git -C $root archive --format=tar.gz -o $api @private $Ref deploy htu-timetabling-api
if ($LASTEXITCODE) { throw "git archive of this repository failed." }
git -C $FrontendRepo archive --format=tar.gz --prefix=htu-timetabling/ -o $web $FrontendRef frontend
if ($LASTEXITCODE) { throw "git archive of the frontend failed." }
Write-Host ("Code: {0} ({1}), frontend {2}" -f (git -C $root rev-parse --short $Ref), $Ref, (git -C $FrontendRepo rev-parse --short $FrontendRef))

scp $api $web "${User}@${VmHost}:~/"
if ($LASTEXITCODE) { throw "scp failed." }
$remote = "set -e; mkdir -p $RemoteRepo; cd $RemoteRepo; rm -rf htu-timetabling-api htu-timetabling; " +
          "tar -xzf ~/api.tar.gz; tar -xzf ~/web.tar.gz; rm ~/api.tar.gz ~/web.tar.gz; echo 'Code updated in $RemoteRepo.'"
if ($Up) { $remote += "; cd deploy; docker compose up -d --build; docker compose ps" }
ssh "${User}@${VmHost}" $remote
if ($LASTEXITCODE) { throw "Updating the VM failed." }
Remove-Item -Recurse -Force $tmp
