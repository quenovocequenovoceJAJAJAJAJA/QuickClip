# Sends an update to everyone:  powershell -ExecutionPolicy Bypass -File scripts/release.ps1 1.0.1 "What changed"
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Message
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
function Invoke-Git { git @args; if ($LASTEXITCODE) { throw "git $($args[0]) failed" } }

$latest = git tag --list 'v*' | ForEach-Object { [version]$_.TrimStart('v') } | Sort-Object | Select-Object -Last 1
if ($latest -and [version]$Version -le $latest) { throw "The version must be higher than $latest, or nobody will get the update." }

# The no-reply address keeps your real email out of the public history.
$email = git config user.email
if ($email -notlike '*@users.noreply.github.com') { throw "Git would publish the email '$email'. See 'Before the first release' in README.md." }

Invoke-Git add -A
git diff --cached --quiet
if ($LASTEXITCODE) { Invoke-Git commit -m $Message }
Invoke-Git tag "v$Version"
Invoke-Git push origin HEAD "v$Version"
Write-Host "Version $Version is building on GitHub. Your friends get it within about 3 hours of it finishing, or when they next start the app."
