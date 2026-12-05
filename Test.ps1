param([switch]$Browser,[switch]$NoBuild)
$ErrorActionPreference='Stop'
# Every automated test with one command: builds, then runs the format check, the program's own
# tests (sync, pairing, updates, recorder, limit, Roblox monitor) and the JavaScript tests.
# -Browser adds the headless Edge tests, which need this computer's own records and Playwright.
# Real Roblox, real YouTube pages and a second computer are not covered: see the acceptance
# checklist in docs.
Set-Location -LiteralPath $PSScriptRoot
if(-not $NoBuild){& (Join-Path $PSScriptRoot 'Build.ps1')}
$exe=Join-Path $PSScriptRoot 'build\FamilySync.exe'
$failed=New-Object System.Collections.Generic.List[string]
function Step([string]$name,[scriptblock]$run){
    Write-Host ('== '+$name) -ForegroundColor Cyan
    $global:LASTEXITCODE=0
    try{
        & $run
        if($LASTEXITCODE -ne 0){throw ('exit code '+$LASTEXITCODE)}
    }catch{
        $failed.Add($name)
        Write-Host ('FAILED: '+$_.Exception.Message) -ForegroundColor Red
    }
}

Step 'C# formatting' {
    $sources=@(Get-ChildItem -Path 'src\*.cs','installer\*.cs','tests\*.cs' | ForEach-Object FullName)
    & node tools\csfmt.cjs --check @sources
}
Step 'sync, pairing, updates (--self-test) and Roblox monitor (--guard --test)' {
    $root=Join-Path $env:LOCALAPPDATA ('FamilyUsageSync-Tests\'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    $secret=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
    $cert=New-SelfSignedCertificate -DnsName 'localhost' -CertStoreLocation 'Cert:\CurrentUser\My' -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable -NotAfter (Get-Date).AddDays(2)
    $pfx=Join-Path $root 'test.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $secret -AsPlainText -Force) | Out-Null
    $sha=[Security.Cryptography.SHA256]::Create();try{$pin=[BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','')}finally{$sha.Dispose()}
    $config=@{Role='server';Host='localhost';Addresses=@('127.0.0.1');Port=48765;Pin=$pin;Id=[guid]::NewGuid().ToString();CertFile=$pfx;CertPassword=$secret;Peers=@(@{Id=[guid]::NewGuid().ToString();Token=[guid]::NewGuid().ToString('N');Name='fixture'})}
    [IO.File]::WriteAllText((Join-Path $root 'config.json'),($config|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    & $exe --self-test $root
    if($LASTEXITCODE -ne 0){Get-Content -LiteralPath (Join-Path $root 'status.json') -ErrorAction SilentlyContinue;throw 'Sync tests failed.'}
    Get-Content -LiteralPath (Join-Path $root 'test-results.txt')
    $guardResult=Join-Path $root 'guard-results.txt'
    & $exe --guard --test $guardResult
    if($LASTEXITCODE -ne 0 -or -not((Get-Content -LiteralPath $guardResult -Raw) -like 'PASS*')){Get-Content -LiteralPath $guardResult -ErrorAction SilentlyContinue;throw 'Roblox monitor tests failed.'}
    Get-Content -LiteralPath $guardResult
}
Step 'recorder, coverage, limit and password (--browser-test)' {
    $result=Join-Path $env:TEMP ('peiban-browser-test-'+[guid]::NewGuid().ToString('N')+'.txt')
    try{
        & $exe --browser-test $result
        if(Test-Path -LiteralPath $result){Get-Content -LiteralPath $result -Encoding UTF8}
    }finally{Remove-Item -LiteralPath $result -ErrorAction SilentlyContinue}
}
foreach($test in @(Get-ChildItem -Path 'tests\report\*.mjs','tests\extension\*.mjs' | Sort-Object FullName)){
    Step ('node '+$test.Directory.Name+'\'+$test.Name) {& node $test.FullName}
}
if($Browser){Step 'headless Edge (tests\Test-Browser.ps1)' {& (Join-Path $PSScriptRoot 'tests\Test-Browser.ps1')}}

Write-Host ''
if($failed.Count){
    Write-Host ('FAILED: '+($failed -join '; ')) -ForegroundColor Red
    exit 1
}
Write-Host 'All automated tests passed. Real Roblox, real YouTube and a second computer still need the checks in docs.' -ForegroundColor Green
exit 0
