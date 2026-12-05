param([string]$Name,[switch]$Elevated,[switch]$NoRestart)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not $Elevated -and -not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    # Ask for the name here, then restart the sync task with administrator rights.
    if(-not $Name){$Name=Read-Host '新电脑的名字（只用于区分配对文件，例如 StudyPC）'}
    $p=Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Name',('"'+$Name+'"'),'-Elevated')
    $file=Join-Path $env:LOCALAPPDATA ('FamilyUsageSync\'+($Name -replace '[^A-Za-z0-9_-]','')+'-pairing.json')
    if($p.ExitCode -eq 0 -and (Test-Path -LiteralPath $file)){
        Write-Host ('已添加 '+$Name+'。配对文件：'+$file)
        Write-Host '请用 U 盘把这个文件复制到新电脑。它是访问家庭记录的凭据：不要放进共享文件夹，不要发给别人；新电脑装好后可以从 U 盘删除。'
        Start-Process explorer.exe ('/select,"'+$file+'"')
    }else{Write-Host '没有完成添加，请看管理员窗口中的提示后再运行一次。' -ForegroundColor Red}
    exit $p.ExitCode
}
# Run on the record host. Adds one more computer to the host's allowed peers and writes a
# pairing file for it. Existing computers keep their pairing; nothing else changes.
try{
    $root=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync'
    $configFile=Join-Path $root 'config.json'
    if(-not(Test-Path -LiteralPath $configFile)){throw '这台电脑还没有安装记录主机，请先运行 安装陪伴时光.cmd。'}
    $config=Get-Content -LiteralPath $configFile -Raw|ConvertFrom-Json
    if($config.Role -ne 'server'){throw '这不是记录主机。请在记录主机上运行本程序。'}
    if(-not $Name){$Name=Read-Host '新电脑的名字（只用于区分配对文件，例如 StudyPC）'}
    $Name=($Name -replace '[^A-Za-z0-9_-]','').Trim()
    if($Name.Length -lt 1 -or $Name.Length -gt 40){throw '名字只能用英文字母、数字、- 或 _，1 到 40 个字符。'}
    $peers=@($config.Peers)
    if($peers | Where-Object {$_.Name -eq $Name}){throw ('已经有一台叫 '+$Name+' 的电脑。如需重新配对，请换一个名字。')}
    $bytes=New-Object byte[] 32;$rng=[Security.Cryptography.RandomNumberGenerator]::Create();try{$rng.GetBytes($bytes)}finally{$rng.Dispose()}
    $peer=[pscustomobject][ordered]@{Id=[guid]::NewGuid().ToString();Token=[Convert]::ToBase64String($bytes);Name=$Name}
    Copy-Item -LiteralPath $configFile -Destination ($configFile+'.previous') -Force
    $config.Peers=@($peers+$peer)
    [IO.File]::WriteAllText($configFile,($config|ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))
    $pairingFile=Join-Path $root ($Name+'-pairing.json')
    $pairing=[ordered]@{Role='client';Host=$config.Host;Addresses=$config.Addresses;Port=$config.Port;Pin=$config.Pin;Id=$peer.Id;Token=$peer.Token}
    [IO.File]::WriteAllText($pairingFile,($pairing|ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))
    # The sync program reads the allowed computers at start; restart it so the new one can connect.
    $task='FamilyUsageSync-'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if($NoRestart){}elseif(Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue){
        Stop-ScheduledTask -TaskName $task
        Get-Process -Name FamilySync -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq (Join-Path $env:ProgramFiles 'FamilyUsageSync\FamilySync.exe')} | Stop-Process -Force
        Start-Sleep -Seconds 1
        Start-ScheduledTask -TaskName $task
    }else{Write-Host '没有找到同步任务；请运行 安装陪伴时光.cmd 让新电脑生效。' -ForegroundColor Yellow}
    Write-Host ('已添加 '+$Name+'：'+$pairingFile)
    exit 0
}catch{
    Write-Host ('失败：'+$_.Exception.Message) -ForegroundColor Red
    try{Read-Host '按回车关闭' | Out-Null}catch{}
    exit 1
}
