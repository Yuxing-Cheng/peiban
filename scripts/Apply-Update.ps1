param([string]$Target=(Join-Path $env:SystemDrive 'FamilyUsage'))
$ErrorActionPreference='Stop'
# Runs elevated from the scheduled task FamilyUsageUpdate-<SID>, which FamilySync.exe starts after
# it has downloaded and checked an update from the record host (see FamilySync\Updater.cs).
# Checks every file against the staged manifest again, copies the files to the local copy in
# C:\FamilyUsage and runs Setup.ps1 -Unattended, which checks the new program and puts the previous
# one (and the pre-2.5 Roblox monitor) back if it does not come up.
$root=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync'
$staging=Join-Path $root 'update-staging'
$log=Join-Path $root 'update-log.txt'
function Write-Log($m){Add-Content -LiteralPath $log -Value ((Get-Date -Format s)+' '+$m) -Encoding UTF8}
$installed=Join-Path $env:ProgramFiles 'FamilyUsageSync\FamilySync.exe'
try{
    $manifest=Get-Content -LiteralPath (Join-Path $staging 'manifest.json') -Raw -Encoding UTF8|ConvertFrom-Json
    if($manifest.id -notmatch '^[A-Fa-f0-9]{64}$'){throw 'bad manifest id'}
    if(Get-Process -Name RobloxPlayerBeta -ErrorAction SilentlyContinue){Write-Log 'Roblox is running; the update waits.';exit 3}
    $allowed='^(FamilySync\\[^\\/:*?"<>|]+|RobloxGuardV2\\[^\\/:*?"<>|]+|YouTubeUsage\\extension\\[^\\/:*?"<>|]+|使用说明\.md)$'
    foreach($f in $manifest.files){
        if($f.path -notmatch $allowed -or $f.path -match '(^|\\)\.\.?(\\|$)'){throw ('path not allowed: '+$f.path)}
        if((Get-FileHash -LiteralPath (Join-Path $staging $f.path) -Algorithm SHA256).Hash -ne $f.sha256.ToUpperInvariant()){Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue;throw ('hash mismatch, staged files removed: '+$f.path)}
    }
    foreach($f in $manifest.files){
        $to=Join-Path $Target $f.path
        New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $staging $f.path) -Destination $to -Force
        Unblock-File -LiteralPath $to
    }
    Write-Log ('copied '+@($manifest.files).Count+' files to '+$Target)
    # Setup.ps1 owns the rollback: it puts the previous program and the old monitor back and
    # restarts the agent itself when the new version fails its checks (lines above in this log).
    & (Join-Path $Target 'FamilySync\Setup.ps1') -Unattended
    if($LASTEXITCODE -ne 0){throw 'Setup.ps1 did not finish; it restored what was there before.'}
    [IO.File]::WriteAllText((Join-Path $root 'update-applied.json'),('{"id":"'+$manifest.id+'","at":"'+(Get-Date -Format o)+'"}'),[Text.UTF8Encoding]::new($false))
    Write-Log ('applied update '+$manifest.id.Substring(0,12))
    exit 0
}catch{
    Write-Log ('update failed: '+$_.Exception.Message)
    exit 1
}
