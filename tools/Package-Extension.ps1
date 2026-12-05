$ErrorActionPreference='Stop'
# Makes the zip to upload to the Chrome Web Store or Edge Add-ons: dist\peiban-extension-<version>.zip.
# The store package differs from the folder a family loads unpacked in two ways:
#   - no "key" (a store assigns the ID; a first upload with a key is refused);
#   - name, description and tooltip come from _locales (extension-store\_locales), so the store
#     page can show Chinese and English. The unpacked folder stays flat because the install
#     scripts copy one level of files only.
# Nothing is uploaded: that is done by hand in the developer dashboard (docs: the store guide).
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$root=Split-Path $PSScriptRoot -Parent
$stage=Join-Path $env:TEMP ('peiban-extension-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try{
    Get-ChildItem -LiteralPath (Join-Path $root 'extension') -File | Where-Object {$_.Name -notlike '*.backup-*'} | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination $stage}
    Copy-Item -LiteralPath (Join-Path $root 'extension-store\_locales') -Destination $stage -Recurse
    $manifestPath=Join-Path $stage 'manifest.json'
    $manifest=[IO.File]::ReadAllText($manifestPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
    if($manifest.version -notmatch '^\d+(\.\d+){1,3}$'){throw ('Bad extension version: '+$manifest.version)}
    $manifest.PSObject.Properties.Remove('key')
    $manifest.name='__MSG_name__'
    $manifest.description='__MSG_description__'
    $manifest.action.default_title='__MSG_actionTitle__'
    $manifest | Add-Member -NotePropertyName default_locale -NotePropertyValue 'zh_CN'
    [IO.File]::WriteAllText($manifestPath,($manifest | ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
    foreach($file in $manifest.icons.PSObject.Properties.Value){if(-not(Test-Path -LiteralPath (Join-Path $stage $file))){throw ('Icon missing: '+$file)}}
    if(Get-ChildItem -LiteralPath $stage -Recurse -File | Select-String -Pattern '"key"\s*:' -List){throw 'A key is still in the package.'}
    $output=Join-Path $root 'dist'
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $zip=Join-Path $output ('peiban-extension-'+$manifest.version+'.zip')
    if(Test-Path -LiteralPath $zip){Remove-Item -LiteralPath $zip -Force}
    # Entry names are written with "/" by hand: the .NET Framework's CreateFromDirectory writes
    # "\", and a browser then cannot find _locales.
    $archive=[IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($file in Get-ChildItem -LiteralPath $stage -Recurse -File | Sort-Object FullName){
            $name=$file.FullName.Substring($stage.Length+1).Replace('\','/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$name,[IO.Compression.CompressionLevel]::Optimal)
        }
    }finally{$archive.Dispose()}
    # Store limits: a description of at most 132 characters in every language.
    foreach($messages in Get-ChildItem -LiteralPath (Join-Path $stage '_locales') -Recurse -Filter messages.json){
        $text=([IO.File]::ReadAllText($messages.FullName,[Text.Encoding]::UTF8) | ConvertFrom-Json)
        if($text.description.message.Length -gt 132){throw ('Description over 132 characters in '+$messages.Directory.Name)}
        if($text.name.message.Length -gt 75){throw ('Name over 75 characters in '+$messages.Directory.Name)}
    }
    Write-Host ('Store package: '+$zip+' ('+@(Get-ChildItem -LiteralPath $stage -Recurse -File).Count+' files, version '+$manifest.version+')')
}finally{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue}
