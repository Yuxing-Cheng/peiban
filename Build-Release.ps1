$ErrorActionPreference='Stop'
$workspace=$PSScriptRoot
$stage=Join-Path $env:TEMP ('FamilyUsage-release-'+[Guid]::NewGuid().ToString('N'))
$payload=Join-Path $stage 'payload'
$compile=Join-Path $stage 'compile'
New-Item -ItemType Directory -Path $payload,$compile,(Join-Path $compile 'src') -Force | Out-Null
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach($file in @('Guard.cs','FamilySync.cs','Pairing.cs','PairingUi.cs','Updater.cs','Panel.cs','BrowserMonitor.cs','VisiblePlayback.cs','UsageLimit.cs','Supervisor.cs','report.js','report.css','help.html','app.ico')){Copy-Item -LiteralPath (Join-Path $workspace ('src\'+$file)) -Destination (Join-Path $compile ('src\'+$file))}
Copy-Item -LiteralPath (Join-Path $workspace 'Build.ps1') -Destination (Join-Path $compile 'Build.ps1')
Copy-Item -LiteralPath (Join-Path $workspace 'VERSION') -Destination (Join-Path $compile 'VERSION')
$version=(Get-Content -LiteralPath (Join-Path $workspace 'VERSION') -Raw).Trim()
$commit=''
try{$commit=[string](& git -C $workspace rev-parse --short HEAD)}catch{}
& (Join-Path $compile 'Build.ps1') -Commit $commit
foreach($name in @('FamilySync','extension')){New-Item -ItemType Directory -Path (Join-Path $payload $name) -Force | Out-Null}
Copy-Item -LiteralPath (Join-Path $compile 'build\FamilySync.exe') -Destination (Join-Path $payload 'FamilySync\FamilySync.exe')
foreach($name in @('Setup.ps1','Apply-Update.ps1')){Copy-Item -LiteralPath (Join-Path $workspace ('scripts\'+$name)) -Destination (Join-Path $payload ('FamilySync\'+$name))}
foreach($name in @('manifest.json','worker.js','core.mjs','devices.mjs','heartbeat.js','report.html','report.js','report.css','unlock.html','unlock.js','welcome.html','icon16.png','icon32.png','icon48.png','icon128.png')){Copy-Item -LiteralPath (Join-Path $workspace ('extension\'+$name)) -Destination (Join-Path $payload ('extension\'+$name))}
foreach($name in @('Install-Package.ps1','开始使用.txt')){Copy-Item -LiteralPath (Join-Path $workspace ('installer\'+$name)) -Destination (Join-Path $payload $name)}
Get-ChildItem -LiteralPath $payload -Filter '*.ps1' -Recurse | ForEach-Object {$s=[IO.File]::ReadAllText($_.FullName);[IO.File]::WriteAllText($_.FullName,$s,[Text.UTF8Encoding]::new($true))}
$files=Get-ChildItem -LiteralPath $payload -File -Recurse
if($files.Count -ne 20){throw 'Unexpected payload count; review allowlist'}
if($files.Name -match 'password|pairing|config\.json|\.pfx|sessions|backup'){throw 'Private/runtime file detected'}
$manifest=@($files|ForEach-Object{[ordered]@{file=$_.FullName.Substring($payload.Length+1);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}})
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=Join-Path $stage 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($payload,$zip)
$output=Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$exe=Join-Path $output ('Peiban-Setup-'+$version+'.exe')
$versionSource=Join-Path $compile 'SetupVersion.g.cs'
[IO.File]::WriteAllText($versionSource,('static class SetupVersion{public const string Value="'+$version+'";}'),[Text.UTF8Encoding]::new($true))
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /resource:"$zip,payload.zip" "/win32icon:$compile\src\app.ico" /out:"$exe" "$workspace\installer\Setup.cs" "$versionSource"
if($LASTEXITCODE -ne 0){throw 'Installer build failed'}
[IO.File]::WriteAllText((Join-Path $output 'payload-manifest.json'),($manifest|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $output 'SHA256.txt'),((Get-FileHash -LiteralPath $exe).Hash+'  '+[IO.Path]::GetFileName($exe)),[Text.Encoding]::ASCII)
Write-Host ('Built: '+$exe)
Write-Host 'Private configuration and usage data excluded. Clean Windows installation acceptance testing is still required.'
