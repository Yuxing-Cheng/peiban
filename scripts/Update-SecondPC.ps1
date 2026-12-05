param([string]$Target='C:\FamilyUsage',[switch]$SkipUpgrade)
$ErrorActionPreference='Stop'
# Results are shown in a window: an English Windows console shows Chinese as boxes.
function Show-Note([string]$text,[bool]$ok){
    try{
        Add-Type -AssemblyName System.Windows.Forms
        $icon=[Windows.Forms.MessageBoxIcon]::Information;if(-not $ok){$icon=[Windows.Forms.MessageBoxIcon]::Warning}
        [void][Windows.Forms.MessageBox]::Show($text,'陪伴时光 · 安装',[Windows.Forms.MessageBoxButtons]::OK,$icon)
    }catch{}
}
# Run on another computer from the network share (安装陪伴时光.cmd -> Install.ps1 calls this). Copies only the files the upgrade
# needs to a local folder, so nothing depends on the host computer being on afterwards.
# Existing files in the target are overwritten but never deleted (old pairing files stay).
try{
    $source=Split-Path $PSScriptRoot -Parent
    if(-not $SkipUpgrade){
        $config=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync\config.json'
        if((Test-Path -LiteralPath $config) -and (Get-Content -LiteralPath $config -Raw|ConvertFrom-Json).Role -eq 'server'){throw '这是记录主机，请运行 安装陪伴时光.cmd。'}
        if(Get-Process -Name RobloxPlayerBeta -ErrorAction SilentlyContinue){throw '请先完全退出 Roblox，再运行本程序。'}
    }
    $files=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Update-Files.txt') -Encoding UTF8 | Where-Object {$_.Trim() -and -not $_.StartsWith('#')} | ForEach-Object {$_.Trim()})
    $files+=@(Get-ChildItem -LiteralPath (Join-Path $source 'YouTubeUsage\extension') -File | Where-Object {$_.Name -notlike '*.backup-*'} | ForEach-Object {'YouTubeUsage\extension\'+$_.Name})
    foreach($file in $files){
        $from=Join-Path $source $file;$to=Join-Path $Target $file
        New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
        Copy-Item -LiteralPath $from -Destination $to -Force
        if((Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $to).Hash){throw ('复制不完整：'+$file)}
        Unblock-File -LiteralPath $to
    }
    Write-Host ('已复制 '+$files.Count+' 个文件到 '+$Target)
    if($SkipUpgrade){exit 0}
    # One script installs, finishes a half install, or upgrades (Setup.ps1 checks what is missing).
    # A new computer joins in the window it opens (pairing code from the record host).
    Write-Host '请在 Windows 管理员提示中点“是”，然后看新打开的窗口……'
    & (Join-Path $Target 'FamilySync\Setup.ps1') -Mode Client
    # Setup.ps1 has already shown why in its own window.
    if($LASTEXITCODE -ne 0){exit 1}
    $text=@('已完成。','','如果浏览器扩展还没有加载，在 Edge 和 Chrome 的扩展管理页（edge://extensions / chrome://extensions）：',('· 如果“陪伴时光”（以前叫“使用时间管理”）不是从 '+$Target+'\YouTubeUsage\extension 加载的，先移除，再“加载已解压的扩展”选择这个文件夹（马上会打开）；'),'· 然后点“重新加载”，并刷新所有 YouTube 页面。') -join "`n"
    Write-Host $text
    Show-Note $text $true
    Start-Process explorer.exe (Join-Path $Target 'YouTubeUsage\extension')
    exit 0
}catch{
    Write-Host ('失败：'+$_.Exception.Message) -ForegroundColor Red
    Show-Note ('没有完成：'+$_.Exception.Message) $false
    exit 1
}
