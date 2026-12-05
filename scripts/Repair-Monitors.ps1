$ErrorActionPreference='Stop'
# Kept for computers whose Apply-Update.ps1 is older than 2.5: it runs this after copying an update.
# Same as Setup.ps1 -Unattended.
& (Join-Path $PSScriptRoot 'Setup.ps1') -Unattended
if($LASTEXITCODE -ne 0){throw 'Setup.ps1 did not finish; see update-log.txt.'}
