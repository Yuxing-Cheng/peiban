param([string]$Commit)
$ErrorActionPreference='Stop'
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
# One version number for the program, the installer and the 陪伴时光 window: the VERSION file
# (next to this script). The commit is shown beside
# it, with "+" when files were changed after that commit, so an installed build can be identified.
$versionFile=Join-Path $PSScriptRoot 'VERSION'
$src=Join-Path $PSScriptRoot 'src'
$out=Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$version=(Get-Content -LiteralPath $versionFile -Raw).Trim()
if($version -notmatch '^(\d+\.\d+\.\d+)(-[0-9A-Za-z.]+)?$'){throw ('VERSION must look like 2.5.0 or 2.5.0-beta.2, not '+$version)}
$numeric=$Matches[1]
if(-not $Commit){
    try{
        $Commit=[string](& git -C $PSScriptRoot rev-parse --short HEAD)
        if($LASTEXITCODE -ne 0){$Commit=''}elseif(& git -C $PSScriptRoot status --porcelain){$Commit+='+'}
    }catch{$Commit=''}
}
$generated=Join-Path $env:TEMP ('FamilySync-version-'+[Guid]::NewGuid().ToString('N')+'.cs')
[IO.File]::WriteAllText($generated,@"
using System.Reflection;
[assembly: AssemblyTitle("陪伴时光")]
[assembly: AssemblyProduct("陪伴时光 (Peiban)")]
[assembly: AssemblyVersion("$numeric.0")]
[assembly: AssemblyFileVersion("$numeric.0")]
[assembly: AssemblyInformationalVersion("$version $Commit")]
partial class FamilySync {
    internal const string AppVersion="$version";
    internal const string AppCommit="$Commit";
}
"@,[Text.UTF8Encoding]::new($true))
try{
    & $compiler /nologo /target:exe /platform:x64 /optimize+ "/win32icon:$src\app.ico" "/resource:$src\app.ico,app.ico" "/resource:$src\help.html,help.html" "/resource:$src\report.css,report.css" "/resource:$src\report.js,report.js" /main:FamilySync /reference:System.Management.dll /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:"$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll" /reference:"$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationTypes.dll" /reference:"$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" /out:"$out\FamilySync.exe" "$src\FamilySync.cs" "$src\Pairing.cs" "$src\PairingUi.cs" "$src\Updater.cs" "$src\Panel.cs" "$src\BrowserMonitor.cs" "$src\VisiblePlayback.cs" "$src\UsageLimit.cs" "$src\Guard.cs" "$src\Supervisor.cs" "$generated"
    if($LASTEXITCODE -ne 0){throw 'Sync compilation failed.'}
}finally{Remove-Item -LiteralPath $generated -ErrorAction SilentlyContinue}
# Test helper for the Roblox monitor's launch check (not shipped).
if(Test-Path -LiteralPath "$PSScriptRoot\tests\Probe.cs"){
    & $compiler /nologo /target:winexe /platform:x64 /out:"$out\Probe.exe" "$PSScriptRoot\tests\Probe.cs"
    if($LASTEXITCODE -ne 0){throw 'Probe compilation failed.'}
}
