param([ValidateSet('Auto','Host','Client')][string]$Mode='Host',[string]$PairingFile)
$ErrorActionPreference='Stop'
$code=1
Start-Transcript -LiteralPath (Join-Path $PSScriptRoot 'install.log') -Force | Out-Null
# The elevated Setup.ps1 runs in its own window, which closes at once; with -NoPause it keeps its
# messages in setup-log.txt, and the new lines are copied into install.log here.
$setupLog=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync\setup-log.txt'
$logStart=0
if(Test-Path -LiteralPath $setupLog){$logStart=@(Get-Content -LiteralPath $setupLog -Encoding UTF8).Count}
try {
    # FamilySync\Setup.ps1 installs, finishes or upgrades; a joining computer gets the pairing-code window.
    if($PairingFile){& (Join-Path $PSScriptRoot 'FamilySync\Setup.ps1') -Mode $Mode -PairingFile $PairingFile -NoPause}
    else{& (Join-Path $PSScriptRoot 'FamilySync\Setup.ps1') -Mode $Mode -NoPause}
    $setupCode=$LASTEXITCODE
    if(Test-Path -LiteralPath $setupLog){@(Get-Content -LiteralPath $setupLog -Encoding UTF8) | Select-Object -Skip $logStart | ForEach-Object {Write-Host $_}}
    if($setupCode -ne 0){throw 'Setup.ps1 did not finish (see the setup lines above).'}
    $extension=Join-Path $env:LOCALAPPDATA 'FamilyUsageExtension'
    New-Item -ItemType Directory -Path $extension -Force | Out-Null
    Copy-Item -Path (Join-Path $PSScriptRoot 'extension\*') -Destination $extension -Force
    $code=0
}catch{Write-Host ('INSTALL FAILED: '+$_.Exception.Message)}finally{Stop-Transcript | Out-Null}
exit $code
