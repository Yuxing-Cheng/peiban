param(
    [ValidateSet('Install','Uninstall','Remove')][string]$Action='Install',
    [ValidateSet('Auto','Host','Client')][string]$Mode='Auto',
    [string]$PairingFile,
    [switch]$Unattended,
    [switch]$NoPause,
    [switch]$DeleteData,
    [switch]$Elevated
)
$ErrorActionPreference='Stop'
# The one install script for 陪伴时光. Installing, upgrading and repairing are the same action:
# every run checks what this computer should have and fixes only what is missing or out of date,
# so running it again after a cancelled or failed run finishes the job.
#   安装陪伴时光.cmd -> Install.ps1 picks the mode: -Mode Host on the record host (first time,
#     upgrade or repair); other computers go through Update-SecondPC.ps1, which runs -Mode Client
#   (Auto)             mode taken from the configuration
#   -Action Uninstall  the 停用 link in the 陪伴时光 window: stop and remove tasks; records and password stay
#   -Action Remove     the 卸载 entry in Windows' list of apps: Uninstall, then the program folder too and,
#                      if the parent chooses (or -DeleteData), the records
#   Apply-Update.ps1 / Repair-Monitors.ps1  -Unattended: host-pushed update, no prompts, no pause
#   Release\Install-Package.ps1  -NoPause: the release installer (its window is hidden)
# One program (FamilySync.exe) and one logon task (FamilyUsageSync-<SID>): the agent records
# YouTube, syncs, and keeps the Roblox monitor (FamilySync.exe --guard) running. Installs from
# before 2.5 had a separate RobloxGuard.exe and task; this script moves them over, keeps the
# parent password and the records, and puts the old monitor back if the new one does not start.

$said=New-Object System.Collections.Generic.List[string]
# The console font of an English Windows has no Chinese glyphs (every character shows as a box),
# so an interactive run ends with the same lines in a window, which falls back to a Chinese font.
function Show-Result([string]$text,[bool]$ok){
    try{
        Add-Type -AssemblyName System.Windows.Forms
        $icon=[Windows.Forms.MessageBoxIcon]::Information;if(-not $ok){$icon=[Windows.Forms.MessageBoxIcon]::Warning}
        [void][Windows.Forms.MessageBox]::Show($text,'陪伴时光 · 安装',[Windows.Forms.MessageBoxButtons]::OK,$icon)
    }catch{Read-Host '按回车键关闭这个窗口' | Out-Null}
}
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+$PSCommandPath+'"'),'-Action',$Action,'-Mode',$Mode,'-Elevated')
    if($PairingFile){$arguments+=@('-PairingFile',('"'+$PairingFile+'"'))}
    if($Unattended){$arguments+='-Unattended'}
    if($NoPause){$arguments+='-NoPause'}
    if($DeleteData){$arguments+='-DeleteData'}
    $style='Normal';if($Unattended){$style='Hidden'}
    try{
        $p=Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -WindowStyle $style -ArgumentList $arguments -Wait -PassThru
    }catch{
        Write-Host '没有得到管理员许可，什么也没有改动。' -ForegroundColor Yellow
        if(-not $Unattended -and -not $NoPause){Show-Result '没有得到管理员许可，什么也没有改动。' $false}
        exit 1
    }
    exit $p.ExitCode
}

$sid=$identity.User.Value
$session=(Get-Process -Id $PID).SessionId
$root=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync'
$install=Join-Path $env:ProgramFiles 'FamilyUsageSync'
$exe=Join-Path $install 'FamilySync.exe'
$source=Join-Path $PSScriptRoot 'FamilySync.exe'
$configFile=Join-Path $root 'config.json'
$password=Join-Path $install 'password.txt'
$oldPassword=Join-Path $env:ProgramFiles 'RobloxGuardV2\password.txt'
$syncTask='FamilyUsageSync-'+$sid
$oldGuardTask='RobloxGuardV2-'+$sid
$updateTask='FamilyUsageUpdate-'+$sid
$desktop=[Environment]::GetFolderPath('Desktop')

function Say($text,$color){
    if($color){Write-Host $text -ForegroundColor $color}else{Write-Host $text}
    $said.Add([string]$text)
    # Host-pushed updates run hidden and the release installer's elevated window closes at once,
    # so both keep what they said in a log the parent (or Install-Package.ps1) can read.
    $log=$null
    if($Unattended){$log='update-log.txt'}elseif($NoPause){$log='setup-log.txt'}
    if($log){try{Add-Content -LiteralPath (Join-Path $root $log) -Value ((Get-Date -Format s)+' setup: '+$text) -Encoding UTF8}catch{}}
}
function Save-Json($Path,$Value){[IO.File]::WriteAllText($Path,($Value|ConvertTo-Json -Depth 20),[Text.UTF8Encoding]::new($false))}
function Random-Secret{$bytes=New-Object byte[] 32;$rng=[Security.Cryptography.RandomNumberGenerator]::Create();try{$rng.GetBytes($bytes)}finally{$rng.Dispose()};[Convert]::ToBase64String($bytes)}
function Test-Mutex($name){$m=$null;if([Threading.Mutex]::TryOpenExisting($name,[ref]$m)){$m.Dispose();return $true};return $false}
function Wait-Until([scriptblock]$test,[int]$seconds){for($i=0;$i -lt $seconds*2;$i++){if(& $test){return $true};Start-Sleep -Milliseconds 500};return $false}
# Only this Windows session's processes: another account's monitors are left alone.
function Get-Ours($name,$path){@(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object {$_.SessionId -eq $session -and (-not $path -or $_.Path -eq $path)})}
function Stop-Agent{
    if(Get-ScheduledTask -TaskName $syncTask -ErrorAction SilentlyContinue){Stop-ScheduledTask -TaskName $syncTask}
    Get-Ours 'FamilySync' $exe | Stop-Process -Force
    [void](Wait-Until {(Get-Ours 'FamilySync' $exe).Count -eq 0} 10)
}
function Stop-OldGuard{
    if(Get-ScheduledTask -TaskName $oldGuardTask -ErrorAction SilentlyContinue){
        Stop-ScheduledTask -TaskName $oldGuardTask
        Disable-ScheduledTask -TaskName $oldGuardTask | Out-Null
    }
    Get-Ours 'RobloxGuard' $null | Stop-Process -Force
    [void](Wait-Until {-not(Test-Mutex 'Local\RobloxGuardV2')} 10)
}
function Restore-OldGuard{
    if(Get-ScheduledTask -TaskName $oldGuardTask -ErrorAction SilentlyContinue){
        Enable-ScheduledTask -TaskName $oldGuardTask | Out-Null
        Start-ScheduledTask -TaskName $oldGuardTask
        Say '已恢复原来的 Roblox 监控。' 'Yellow'
    }
}
function Remove-NativeHost{
    foreach($path in @('HKCU:\Software\Google\Chrome\NativeMessagingHosts\com.family_usage.sync','HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\com.family_usage.sync')){
        if((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path).GetValue('') -eq (Join-Path $install 'native-host.json')){Remove-Item -LiteralPath $path}
    }
}

function Install-Config{
    $config=$null
    if(Test-Path -LiteralPath $configFile){$config=Get-Content -LiteralPath $configFile -Raw|ConvertFrom-Json}
    if($Mode -eq 'Auto'){
        if(-not $config){throw '这台电脑还没有安装。请运行 安装陪伴时光.cmd。'}
        if($config.Role -eq 'server'){$script:Mode='Host'}else{$script:Mode='Client'}
    }
    if($Mode -eq 'Host'){
        if($config -and $config.Role -ne 'server'){throw '这台电脑已经加入了另一台记录主机，不能再装成记录主机。'}
        if(-not $config){
            if(-not (Get-NetConnectionProfile | Where-Object NetworkCategory -eq Private)){throw '记录主机需要连在“专用”家庭网络上（Windows 设置 → 网络 → 网络配置文件）。没有打开任何防火墙端口。'}
            Say '创建记录主机的配置和加密证书……'
            $secret=Random-Secret
            $cert=New-SelfSignedCertificate -DnsName $env:COMPUTERNAME -CertStoreLocation 'Cert:\CurrentUser\My' -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(5)
            $pfx=Join-Path $root 'server.pfx'
            Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $secret -AsPlainText -Force) | Out-Null
            $sha=[Security.Cryptography.SHA256]::Create();try{$pin=[BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','')}finally{$sha.Dispose()}
            $addresses=@(Get-NetIPAddress -AddressFamily IPv4 | Where-Object {$_.AddressState -eq 'Preferred' -and $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*'} | Select-Object -ExpandProperty IPAddress)
            # Other computers join with a pairing code from the 陪伴时光 window (Pairing.cs).
            Save-Json $configFile ([ordered]@{Role='server';Host=$env:COMPUTERNAME;Addresses=$addresses;Port=48763;Pin=$pin;Id=[guid]::NewGuid().ToString();Token=(Random-Secret);CertFile=$pfx;CertPassword=$secret;Peers=@()})
        }
        if(-not(Get-NetFirewallRule -Name 'FamilyUsageSync-LAN' -ErrorAction SilentlyContinue)){
            New-NetFirewallRule -Name 'FamilyUsageSync-LAN' -DisplayName 'Family usage sync - private LAN only' -Direction Inbound -Action Allow -Profile Private -Protocol TCP -LocalPort 48763 -RemoteAddress LocalSubnet -Program $exe | Out-Null
        }
        if(-not(Get-NetFirewallRule -Name 'FamilyUsageSync-Discovery' -ErrorAction SilentlyContinue)){
            New-NetFirewallRule -Name 'FamilyUsageSync-Discovery' -DisplayName 'Family usage sync - let new computers find the host (private LAN only)' -Direction Inbound -Action Allow -Profile Private -Protocol UDP -LocalPort 48764 -RemoteAddress LocalSubnet -Program $exe | Out-Null
        }
        return
    }
    if($config -and $config.Role -eq 'server'){throw '这是记录主机，请运行 安装陪伴时光.cmd。'}
    if($config -and -not $PairingFile){return}
    # A new computer joins: the 加入家庭 window finds the host on the LAN and takes the one-time code
    # shown there (it can also take a pairing file). The running agent is not touched until this works.
    if($Unattended){throw '这台电脑还没有加入家庭，需要在电脑前运行一次记录主机共享文件夹里的 安装陪伴时光.cmd。'}
    $joined=$null
    if(-not $PairingFile){
        Say '加入家庭：在记录主机上打开“陪伴时光”，点“添加一台电脑”，把主机屏幕上的配对码输进“加入家庭”窗口……'
        $joined=Join-Path $root 'joined-pairing.json'
        Remove-Item -LiteralPath $joined -ErrorAction SilentlyContinue
        & $source --join $joined
        if($LASTEXITCODE -ne 0 -or -not(Test-Path -LiteralPath $joined)){throw '没有加入家庭（窗口被关闭或配对没有完成）。再运行一次就可以继续。'}
        $PairingFile=$joined
    }
    try{
        $pairing=Get-Content -LiteralPath $PairingFile -Raw|ConvertFrom-Json
        if($pairing.Role -ne 'client' -or $pairing.Pin -notmatch '^[A-F0-9]{64}$' -or $pairing.Token.Length -lt 40 -or $pairing.Port -ne 48763){throw '配对文件无效。'}
        if(Test-Path -LiteralPath $configFile){Copy-Item -LiteralPath $configFile -Destination ($configFile+'.previous') -Force}
        Save-Json $configFile $pairing
    }finally{if($joined){Remove-Item -LiteralPath $joined -ErrorAction SilentlyContinue}}
}

function Install-Updates{
    # Record host: offer the files of this folder to the other computers, in
    # %ProgramFiles%\FamilyUsageSync\update with manifest.json (see Updater.cs).
    # Other computers: the elevated task that applies a downloaded update without a prompt. Every
    # Windows account here is an administrator, so this gives nobody more rights than they have.
    if($Mode -eq 'Host'){
        $list=Join-Path $PSScriptRoot 'Update-Files.txt'
        if(-not(Test-Path -LiteralPath $list)){Say '这份安装没有文件清单，不向其他电脑推送更新。';return}
        $from=Split-Path $PSScriptRoot -Parent
        $names=@(Get-Content -LiteralPath $list -Encoding UTF8 | Where-Object {$_.Trim() -and -not $_.StartsWith('#')} | ForEach-Object {$_.Trim()})
        $names+=@(Get-ChildItem -LiteralPath (Join-Path $from 'YouTubeUsage\extension') -File | Where-Object {$_.Name -notlike '*.backup-*'} | ForEach-Object {'YouTubeUsage\extension\'+$_.Name})
        $missing=@($names|Where-Object {-not(Test-Path -LiteralPath (Join-Path $from $_))})
        if($missing.Count){Say ('不向其他电脑推送更新，这里缺少：'+($missing -join ', ')) 'Yellow';return}
        $bundle=Join-Path $install 'update'
        $staging=$bundle+'.new'
        if(Test-Path -LiteralPath $staging){Remove-Item -LiteralPath $staging -Recurse -Force}
        $files=@()
        foreach($name in $names){
            $to=Join-Path $staging $name
            New-Item -ItemType Directory -Path (Split-Path $to) -Force | Out-Null
            Copy-Item -LiteralPath (Join-Path $from $name) -Destination $to -Force
            $files+=[ordered]@{path=$name;sha256=(Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash;size=(Get-Item -LiteralPath $to).Length}
        }
        $text=($files|ForEach-Object {$_.path+':'+$_.sha256}) -join "`n"
        $sha=[Security.Cryptography.SHA256]::Create();try{$id=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','')}finally{$sha.Dispose()}
        [IO.File]::WriteAllText((Join-Path $staging 'manifest.json'),([ordered]@{id=$id;created=(Get-Date -Format o);files=$files}|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
        # A computer may be downloading the old bundle right now; retry the swap a few times.
        for($try=1;;$try++){
            try{
                if(Test-Path -LiteralPath $bundle){Remove-Item -LiteralPath $bundle -Recurse -Force}
                Move-Item -LiteralPath $staging -Destination $bundle
                break
            }catch{
                if($try -ge 5){throw}
                Start-Sleep -Seconds 2
            }
        }
        Say ('已准备好给其他电脑的更新 '+$id.Substring(0,12)+'（'+$files.Count+' 个文件）。')
    }else{
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Apply-Update.ps1') -Destination (Join-Path $install 'Apply-Update.ps1') -Force
        # Never re-register while it runs: Apply-Update.ps1 runs this script.
        if(-not(Get-ScheduledTask -TaskName $updateTask -ErrorAction SilentlyContinue)){
            $action=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "'+(Join-Path $install 'Apply-Update.ps1')+'"')
            $principal=New-ScheduledTaskPrincipal -UserId $identity.Name -LogonType Interactive -RunLevel Highest
            $settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10) -MultipleInstances IgnoreNew
            Register-ScheduledTask -TaskName $updateTask -Action $action -Principal $principal -Settings $settings -Force | Out-Null
        }
        Say '记录主机的新版本会自动装到这台电脑。'
    }
}

function Install-All{
    if(Get-Process -Name RobloxPlayerBeta -ErrorAction SilentlyContinue){throw '请先完全退出 Roblox，再运行。'}
    if(-not(Test-Path -LiteralPath $source)){throw ('找不到 '+$source)}
    if((Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\RobloxPlayerBeta.exe' -ErrorAction SilentlyContinue).Debugger){throw '还装着很早以前的 Roblox 启动拦截（IFEO），请先移除。'}
    New-Item -ItemType Directory -Path $root,$install -Force | Out-Null
    # Records and the pairing secret: this account, SYSTEM and Administrators only.
    $acl=New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    foreach($id in @($sid,'S-1-5-18','S-1-5-32-544')){
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.SecurityIdentifier]::new($id),'FullControl','ContainerInherit,ObjectInherit','None','Allow')))
    }
    Set-Acl -LiteralPath $root -AclObject $acl

    $configBefore=$null
    if(Test-Path -LiteralPath $configFile){$configBefore=(Get-FileHash -LiteralPath $configFile).Hash}
    Install-Config
    # The running agent keeps the configuration it started with: a new pairing needs a restart.
    $configChanged=(Test-Path -LiteralPath $configFile) -and (Get-FileHash -LiteralPath $configFile).Hash -ne $configBefore

    # From here until the checks pass, any failure puts the old program and the old monitor
    # back and starts the agent again: the computer is never left with nothing running.
    $replaced=-not(Test-Path -LiteralPath $exe) -or (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $source).Hash
    $hadOldGuard=[bool](Get-ScheduledTask -TaskName $oldGuardTask -ErrorAction SilentlyContinue)
    $oldGuardStopped=$false
    $swapped=$false
    $started=[DateTime]::UtcNow
    try{
    if($replaced -or $configChanged){Stop-Agent}
    if($replaced){
        Say '安装程序文件……'
        # Rename, then copy. A running exe can be renamed but not overwritten, and the browser
        # restarts the native host (this same exe) within a second while YouTube plays.
        if(Test-Path -LiteralPath $exe){
            if(Test-Path -LiteralPath ($exe+'.previous')){
                try{Remove-Item -LiteralPath ($exe+'.previous') -Force}catch{Move-Item -LiteralPath ($exe+'.previous') -Destination ($exe+'.old-'+[DateTime]::UtcNow.Ticks) -Force}
            }
            Move-Item -LiteralPath $exe -Destination ($exe+'.previous') -Force
            $swapped=$true
        }
        Copy-Item -LiteralPath $source -Destination $exe -Force
        if((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $source).Hash){throw '程序文件复制不完整。'}
    }

    # One parent password: keep the one from the old monitor folder, or set one now.
    if(-not(Test-Path -LiteralPath $password) -and (Test-Path -LiteralPath $oldPassword)){
        Copy-Item -LiteralPath $oldPassword -Destination $password
        Say '保留了原来的家长密码。'
    }
    if(-not(Test-Path -LiteralPath $password)){
        if($Unattended){Say '这台电脑还没有家长密码，Roblox 监控不会启动；在电脑前运行一次安装来设置。' 'Yellow'}
        else{
            Say '设置这台电脑的家长密码（至少 10 位，不要用 Roblox 密码）……'
            & $exe --guard --setup
            if($LASTEXITCODE -ne 0 -or -not(Test-Path -LiteralPath $password)){throw '没有设置家长密码，Roblox 监控还没有启用。再运行一次就可以继续。'}
        }
    }

    # Browser bridge (native messaging) for the extension.
    $nativePath=Join-Path $install 'native-host.json'
    # The extension IDs the program answers are listed once, in the program.
    $origins=@(& $exe --extension-origins | Where-Object {$_ -like 'chrome-extension://*/'})
    if(-not $origins.Count){throw '程序没有给出浏览器扩展的 ID 清单。'}
    Save-Json $nativePath ([ordered]@{name='com.family_usage.sync';description='Local family usage records bridge';path=$exe;type='stdio';allowed_origins=$origins})
    $registry=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser,[Microsoft.Win32.RegistryView]::Registry64)
    try{foreach($path in @('Software\Google\Chrome\NativeMessagingHosts\com.family_usage.sync','Software\Microsoft\Edge\NativeMessagingHosts\com.family_usage.sync')){$key=$registry.CreateSubKey($path);try{$key.SetValue('',$nativePath)}finally{$key.Dispose()}}}finally{$registry.Dispose()}

    # The one logon task.
    $runner=Join-Path $install 'Run-hidden.vbs'
    [IO.File]::WriteAllText($runner,('CreateObject("WScript.Shell").Run """'+$exe+'"" --serve", 0, True'),[Text.Encoding]::ASCII)
    $action=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\wscript.exe" -Argument ('"'+$runner+'"')
    $trigger=New-ScheduledTaskTrigger -AtLogOn -User $identity.Name
    $principal=New-ScheduledTaskPrincipal -UserId $identity.Name -LogonType Interactive -RunLevel Limited
    $settings=New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    Register-ScheduledTask -TaskName $syncTask -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description '陪伴时光: YouTube and Roblox records, sync, Roblox parent-password monitor' -Force | Out-Null

    # Start, and check that recording, the report and the Roblox monitor really work. The old
    # separate monitor is only switched off here, and comes back if the new one does not start.
        $oldGuardStopped=$hadOldGuard -or (Get-Ours 'RobloxGuard' $null).Count -gt 0
        Stop-OldGuard
        # Running setup means the parent wants the monitor on.
        Remove-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'RobloxGuardV2\stopped-by-parent.txt') -ErrorAction SilentlyContinue
        if(-not(Test-Mutex 'Local\FamilyUsageSync')){Start-ScheduledTask -TaskName $syncTask}
        if(-not(Wait-Until {Test-Mutex 'Local\FamilyUsageSync'} 20)){throw '同步程序没有启动。'}
        # The recorder rewrites browser-status.json about every second once it runs.
        $status=Join-Path $root 'browser-status.json'
        if(-not(Wait-Until {(Test-Path -LiteralPath $status) -and (Get-Item -LiteralPath $status).LastWriteTimeUtc -gt $started} 20)){throw 'YouTube 计时没有启动（见 browser-status.json）。'}
        if(Test-Path -LiteralPath $password){
            if(-not(Wait-Until {Test-Mutex 'Local\RobloxGuardV2'} 20)){throw 'Roblox 监控没有启动。'}
            if((Get-Ours 'RobloxGuard' $null).Count){throw 'Roblox 监控仍是旧程序。'}
        }
        if($replaced -and -not(Wait-Until {(Test-Path -LiteralPath (Join-Path $root 'report-data.js')) -and (Get-Item -LiteralPath (Join-Path $root 'report-data.js')).LastWriteTimeUtc -gt $started} 40)){throw '使用记录没有更新，请在“陪伴时光”里查看同步状态。'}
    }catch{
        $failure=$_.Exception.Message
        # Each step on its own: one that fails must not keep the others from running.
        # The old monitor first, since it does not depend on the program file.
        if($oldGuardStopped){try{Restore-OldGuard}catch{Say ('原来的 Roblox 监控没能恢复：'+$_.Exception.Message) 'Red'}}
        if($swapped){
            try{Stop-Agent}catch{}
            try{
                # The new file may be held by a native host the browser just started: move it aside.
                if(Test-Path -LiteralPath $exe){Move-Item -LiteralPath $exe -Destination ($exe+'.failed-'+[DateTime]::UtcNow.Ticks) -Force}
                Copy-Item -LiteralPath ($exe+'.previous') -Destination $exe -Force
                Say '新版本没有正常运行，已换回原来的程序。' 'Yellow'
            }catch{Say ('没能换回原来的程序：'+$_.Exception.Message) 'Red'}
        }
        try{if((Get-ScheduledTask -TaskName $syncTask -ErrorAction SilentlyContinue) -and -not(Test-Mutex 'Local\FamilyUsageSync')){Start-ScheduledTask -TaskName $syncTask}}catch{}
        throw $failure
    }
    # Copies moved aside while still in use; nothing holds them after a restart.
    Get-ChildItem -LiteralPath $install -Filter 'FamilySync.exe.*-*' -ErrorAction SilentlyContinue | Where-Object {$_.Name -match '\.(old|failed)-\d+$'} | Remove-Item -Force -ErrorAction SilentlyContinue
    if($hadOldGuard){Unregister-ScheduledTask -TaskName $oldGuardTask -Confirm:$false;Say '原来单独的 Roblox 监控已并入陪伴时光。'}

    try{Register-App}catch{Say ('没有登记到 Windows 的应用列表：'+$_.Exception.Message) 'Yellow'}
    try{Install-Updates}catch{Say ('自动更新没有设置好：'+$_.Exception.Message) 'Yellow'}
    # The 陪伴时光 window's 停用 runs this copy (in Program Files, so only administrators can change it).
    try{if($PSCommandPath -ne (Join-Path $install 'Setup.ps1')){Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $install 'Setup.ps1') -Force}}catch{Say ('停用脚本没有复制好：'+$_.Exception.Message) 'Yellow'}
    try{
        foreach($old in @('家庭使用记录.lnk','YouTube每日时长.lnk','启动家庭监控.lnk','家庭监控.lnk')){Remove-Item -LiteralPath (Join-Path $desktop $old) -ErrorAction SilentlyContinue}
        # WScript.Shell cannot save to a file name outside the system code page (Chinese on an
        # English Windows: "Unable to save shortcut ????.lnk"), so save under an ASCII name and rename.
        $temp=Join-Path $desktop 'FamilyUsage-shortcut.lnk'
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut($temp)
        $link.TargetPath=$exe;$link.Arguments='--panel';$link.Description='使用记录、添加电脑、YouTube 时长、同步和监控状态';$link.Save()
        Move-Item -LiteralPath $temp -Destination (Join-Path $desktop '陪伴时光.lnk') -Force
    }catch{Say ('桌面快捷方式没有建好：'+$_.Exception.Message) 'Yellow'}
    Say ''
    Say ('完成：同步、YouTube 计时和 Roblox 监控都在运行。版本 '+(Get-FileHash -LiteralPath $exe).Hash.Substring(0,12)) 'Green'
    Say '桌面上的“陪伴时光”可以打开使用记录、添加电脑、设置 YouTube 时长。'
    if($Mode -eq 'Host' -and (Test-Path -LiteralPath (Join-Path $install 'update\manifest.json'))){
        Say '其他电脑还不会自动升级：先在这台电脑上确认 Roblox 监控和 YouTube 记录正常，再在“陪伴时光”里点“推送给其他电脑”。' 'Cyan'
    }
    # The release installer copies the extension itself and says where.
    if(-not $Unattended -and -not $NoPause){
        Say '浏览器扩展：在 Edge 和 Chrome 的扩展管理页打开“开发者模式”，“加载已解压的扩展”，选择（已加载过的点“重新加载”）：'
        Say ('  '+(Join-Path (Split-Path $PSScriptRoot -Parent) 'YouTubeUsage\extension'))
    }
}

function Uninstall-All{
    Stop-Agent
    foreach($task in @($syncTask,$updateTask,$oldGuardTask)){
        if(Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue){Stop-ScheduledTask -TaskName $task;Unregister-ScheduledTask -TaskName $task -Confirm:$false}
    }
    Get-Ours 'RobloxGuard' $null | Stop-Process -Force
    foreach($rule in @('FamilyUsageSync-LAN','FamilyUsageSync-Discovery')){if(Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue){Remove-NetFirewallRule -Name $rule}}
    Remove-NativeHost
    $bundle=Join-Path $install 'update';if(Test-Path -LiteralPath $bundle){Remove-Item -LiteralPath $bundle -Recurse -Force}
    Remove-Item -LiteralPath (Join-Path $desktop '陪伴时光.lnk') -ErrorAction SilentlyContinue
    Say '已停用：同步、YouTube 计时和 Roblox 监控不再自动启动。使用记录、配置和家长密码都保留着。' 'Green'
}

$appKey='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Peiban'
# The entry in Windows' Settings > Apps, whose Uninstall runs the installed copy of this script.
function Register-App{
    $installed=Join-Path $install 'Setup.ps1'
    if(-not(Test-Path -LiteralPath $installed)){return}
    New-Item -Path $appKey -Force | Out-Null
    $version=(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
    if($version){$version=($version -split ' ')[0]}
    Set-ItemProperty -Path $appKey -Name DisplayName -Value '陪伴时光'
    Set-ItemProperty -Path $appKey -Name DisplayVersion -Value ([string]$version)
    Set-ItemProperty -Path $appKey -Name DisplayIcon -Value $exe
    Set-ItemProperty -Path $appKey -Name InstallLocation -Value $install
    Set-ItemProperty -Path $appKey -Name UninstallString -Value ('"'+"$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"+'" -NoProfile -ExecutionPolicy Bypass -File "'+$installed+'" -Action Remove')
    Set-ItemProperty -Path $appKey -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $appKey -Name NoRepair -Value 1 -Type DWord
}
# Full removal. Asks for the parent password (when one is set and someone is at the computer),
# then whether the records go too. The password guards against a child's click, nothing more.
function Remove-All{
    $delete=[bool]$DeleteData
    if(-not $Unattended){
        Add-Type -AssemblyName System.Windows.Forms
        if((Test-Path -LiteralPath $password) -and (Test-Path -LiteralPath $exe)){
            & $exe --confirm-parent '卸载陪伴时光' '卸载会停止这台电脑上的记录、同步和 Roblox 监控，并删除程序。下一步可以选择是否同时删除使用记录。' '卸载' | Out-Null
            if($LASTEXITCODE -ne 0){throw '没有输入正确的家长密码，什么也没有改动。'}
        }
        if(-not $delete){
            $answer=[Windows.Forms.MessageBox]::Show(('同时删除这台电脑上的使用记录吗？'+"`n`n"+'是：删除记录（不能恢复）'+"`n"+'否：保留记录，以后重新安装还能看到'+"`n"+'取消：不卸载'),'卸载陪伴时光',[Windows.Forms.MessageBoxButtons]::YesNoCancel,[Windows.Forms.MessageBoxIcon]::Question,[Windows.Forms.MessageBoxDefaultButton]::Button2)
            if($answer -eq [Windows.Forms.DialogResult]::Cancel){throw '已取消，什么也没有改动。'}
            $delete=$answer -eq [Windows.Forms.DialogResult]::Yes
        }
    }
    Uninstall-All
    if(Test-Path -Path $appKey){Remove-Item -Path $appKey -Recurse -Force}
    # The local copy other computers install from, with the extension folder the browsers load.
    foreach($folder in @($install,'C:\FamilyUsage')){
        if(Test-Path -LiteralPath $folder){try{Remove-Item -LiteralPath $folder -Recurse -Force}catch{Say ('没能删除 '+$folder+'：'+$_.Exception.Message) 'Yellow'}}
    }
    if($delete){
        foreach($folder in @($root,(Join-Path $env:LOCALAPPDATA 'RobloxGuardV2'))){
            if(Test-Path -LiteralPath $folder){try{Remove-Item -LiteralPath $folder -Recurse -Force}catch{Say ('没能删除 '+$folder+'：'+$_.Exception.Message) 'Yellow'}}
        }
        Say '已卸载，这台电脑上的使用记录也已删除。' 'Green'
    }else{
        Say ('已卸载。使用记录保留在 '+$root+'。') 'Green'
    }
    Say '请在 Edge 和 Chrome 的扩展管理页移除“陪伴时光”扩展。'
}

$code=1
try{
    if($Action -eq 'Uninstall'){Uninstall-All}elseif($Action -eq 'Remove'){Remove-All}else{Install-All}
    $code=0
}catch{
    Say ('没有完成：'+$_.Exception.Message) 'Red'
}
if(-not $Unattended -and -not $NoPause){Show-Result (($said | Where-Object {$_ -and $_.Trim().Length}) -join "`r`n") ($code -eq 0)}
exit $code
