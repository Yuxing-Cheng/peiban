param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
# Makes the folder to publish as an open-source repository: the files of the current commit
# with a new, single-commit history. This repository's own history is never published: its
# early commits contain one family's computer and account names.
# Before copying, every tracked file is searched for the words in private-words.txt (one per
# line, not in git): put your family's computer names, account names and user name there.
# Nothing is pushed anywhere: create the public repository yourself and push from $Destination.
$root=Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root
if(& git status --porcelain){throw 'Commit or discard your changes first: the export is made from the last commit.'}
$wordsFile=Join-Path $root 'private-words.txt'
if(-not(Test-Path -LiteralPath $wordsFile)){throw 'private-words.txt is missing. List the names that must not be published, one per line.'}
$words=@(Get-Content -LiteralPath $wordsFile -Encoding UTF8 | ForEach-Object {$_.Trim()} | Where-Object {$_ -and -not $_.StartsWith('#')})
if(-not $words.Count){throw 'private-words.txt is empty.'}
$found=@()
foreach($word in $words){
    $hits=@(& git grep -n -i -I -F -e $word)
    if($hits.Count){$found+=$hits | Select-Object -First 5}
}
if($found.Count){
    $found | ForEach-Object {Write-Host $_ -ForegroundColor Red}
    throw 'Private words are in tracked files (shown above). Nothing was exported.'
}
if(Test-Path -LiteralPath $Destination){
    if(@(Get-ChildItem -LiteralPath $Destination -Force).Count){throw ('The destination is not empty: '+$Destination)}
}else{New-Item -ItemType Directory -Path $Destination -Force | Out-Null}
$archive=Join-Path $env:TEMP ('peiban-export-'+[Guid]::NewGuid().ToString('N')+'.zip')
try{
    & git archive --format=zip -o $archive HEAD
    if($LASTEXITCODE -ne 0){throw 'git archive failed.'}
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$Destination)
}finally{Remove-Item -LiteralPath $archive -ErrorAction SilentlyContinue}
$version=(Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
& git -C $Destination init -q
& git -C $Destination add -A
& git -C $Destination -c user.name='Peiban' -c user.email='peiban@users.noreply.github.com' commit -q -m ('Peiban '+$version)
Write-Host ('Exported '+@(& git -C $Destination ls-files).Count+' files to '+$Destination+' as one commit.')
Write-Host 'Review it, set your own author name if you want one, then create the public repository and push.'
