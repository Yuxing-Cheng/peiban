param([string]$Target,[switch]$NoBuild)
$ErrorActionPreference='Stop'
# Builds and assembles the folder a family installs from, then copies it to the shared folder.
#   build\deploy\
#     <one click file>.cmd          the only file a person runs (scripts\*.cmd)
#     <user guide>.md               docs\ file named in scripts\Update-Files.txt
#     FamilySync\                   FamilySync.exe and the install scripts
#     YouTubeUsage\extension\       the browser extension
# That layout is what installed computers know (Update-Files.txt, the path allowlist in
# Apply-Update.ps1), so it stays as it is while the repository is organised differently.
# -Target: the shared folder. Without it, the path in publish-target.txt (one line, not in git)
# is used; without either, only build\deploy is made.
# Files are copied, never moved: a copy takes the shared folder's permissions, a moved file keeps
# its own and other computers get "access denied".
Set-Location -LiteralPath $PSScriptRoot
if(-not $NoBuild){& (Join-Path $PSScriptRoot 'Build.ps1')}
$deploy=Join-Path $PSScriptRoot 'build\deploy'
if(Test-Path -LiteralPath $deploy){Remove-Item -LiteralPath $deploy -Recurse -Force}
$program=Join-Path $deploy 'FamilySync'
$extension=Join-Path $deploy 'YouTubeUsage\extension'
New-Item -ItemType Directory -Path $program,$extension -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build\FamilySync.exe') -Destination $program
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'scripts') -File | ForEach-Object {
    if($_.Extension -eq '.cmd'){Copy-Item -LiteralPath $_.FullName -Destination $deploy}
    else{Copy-Item -LiteralPath $_.FullName -Destination $program}
}
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'extension') -File | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination $extension}
# Root-level files named in Update-Files.txt come from docs\.
$listed=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'scripts\Update-Files.txt') -Encoding UTF8 | Where-Object {$_.Trim() -and -not $_.StartsWith('#')} | ForEach-Object {$_.Trim()})
foreach($name in $listed){
    if($name -notmatch '\\'){Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('docs\'+$name)) -Destination $deploy}
    elseif(-not(Test-Path -LiteralPath (Join-Path $deploy $name))){throw ('Update-Files.txt names a file that is not in the deploy folder: '+$name)}
}
$files=@(Get-ChildItem -LiteralPath $deploy -File -Recurse)
if($files.Name -match 'password|pairing|config\.json|\.pfx|sessions|family\.json'){throw 'A private file is in the deploy folder.'}
Write-Host ('Deploy folder: '+$deploy+' ('+$files.Count+' files)')

if(-not $Target){
    $saved=Join-Path $PSScriptRoot 'publish-target.txt'
    if(Test-Path -LiteralPath $saved){$Target=(Get-Content -LiteralPath $saved -Encoding UTF8 | Select-Object -First 1).Trim()}
}
if(-not $Target){Write-Host 'No -Target and no publish-target.txt: nothing was copied to a shared folder.';exit 0}
if(-not(Test-Path -LiteralPath $Target)){throw ('Target folder not found: '+$Target)}
foreach($file in $files){
    $relative=$file.FullName.Substring($deploy.Length+1)
    $to=Join-Path $Target $relative
    New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $to -Force
    if((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $to).Hash){throw ('Copy incomplete: '+$relative)}
}
# Extension files that no longer exist would still be loaded or shipped: remove them.
$extensionTarget=Join-Path $Target 'YouTubeUsage\extension'
Get-ChildItem -LiteralPath $extensionTarget -File | Where-Object {-not(Test-Path -LiteralPath (Join-Path $extension $_.Name))} | ForEach-Object {
    Write-Host ('Removing old extension file '+$_.Name)
    Remove-Item -LiteralPath $_.FullName -Force
}
Write-Host ('Published '+$files.Count+' files to '+$Target)
