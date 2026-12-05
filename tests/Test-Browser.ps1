$ErrorActionPreference='Stop'
# Renders the report from this computer's real records into a temporary folder and runs the
# headless Edge tests against it. Nothing is written next to the source files.
$exe=Join-Path (Split-Path $PSScriptRoot -Parent) 'build\FamilySync.exe'
$dir=Join-Path $env:TEMP ('FamilyUsage-report-preview-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir -Force | Out-Null
try{
    & $exe --preview $dir
    if(-not(Test-Path -LiteralPath (Join-Path $dir 'report-data.js'))){throw 'Preview was not generated; check that this computer has FamilySync configured.'}
    $env:REPORT_DIR=$dir
    # Two computer names from the report: this one and the first other one it knows.
    if(-not $env:REPORT_HOST){$env:REPORT_HOST=$env:COMPUTERNAME}
    if(-not $env:REPORT_PEER){
        $names=@([regex]::Matches([IO.File]::ReadAllText((Join-Path $dir 'report-data.js')),'"computer":"([^"]+)"') | ForEach-Object {$_.Groups[1].Value} | Where-Object {$_ -ne $env:COMPUTERNAME} | Select-Object -Unique)
        if($names.Count){$env:REPORT_PEER=$names[0]}
    }
    $failed=0
    # node writes failures to stderr; with Stop that would abort before the summary.
    $ErrorActionPreference='Continue'
    $tests=@(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'report') -Filter 'test-*.cjs')+@(Get-Item -LiteralPath (Join-Path $PSScriptRoot 'extension\test-heartbeat.cjs'))
    foreach($test in $tests){
        Write-Host ('== '+$test.Name)
        & node $test.FullName
        if($LASTEXITCODE -ne 0){$failed++}
    }
    if($failed){throw "$failed browser test file(s) failed."}
}finally{
    Remove-Item Env:REPORT_DIR -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
}
