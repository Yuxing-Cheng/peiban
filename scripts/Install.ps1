$ErrorActionPreference='Stop'
# The one click file, 安装陪伴时光.cmd, runs this. It works out what this computer needs:
#   record host                -> Setup.ps1 from this folder (first install, upgrade or repair)
#   a computer that has joined -> Update-SecondPC.ps1 (copy to C:\FamilyUsage, upgrade from there)
#   a new computer             -> asks: the first computer (record host), or join a family
# Messages are windows, not console text: an English Windows console shows Chinese as boxes.
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
function Show-Message([string]$text){
    [void][Windows.Forms.MessageBox]::Show($text,'陪伴时光 · 安装',[Windows.Forms.MessageBoxButtons]::OK,[Windows.Forms.MessageBoxIcon]::Warning)
}
# Returns 'server', 'client' or $null (window closed).
function Read-Role{
    $font=New-Object Drawing.Font('Microsoft YaHei UI',10)
    $form=New-Object Windows.Forms.Form -Property @{Text='陪伴时光 · 安装';Font=$font;StartPosition='CenterScreen';FormBorderStyle='FixedDialog';MaximizeBox=$false;MinimizeBox=$false;AutoSize=$true;AutoSizeMode='GrowAndShrink';Padding=(New-Object Windows.Forms.Padding 20)}
    $column=New-Object Windows.Forms.FlowLayoutPanel -Property @{FlowDirection='TopDown';AutoSize=$true;WrapContents=$false;Dock='Fill'}
    $label=New-Object Windows.Forms.Label -Property @{Text='这台电脑要怎么用？';AutoSize=$true;Margin=(New-Object Windows.Forms.Padding 0,0,0,12);Font=(New-Object Drawing.Font('Microsoft YaHei UI',12,[Drawing.FontStyle]::Bold))}
    $choice=@{}
    $first=New-Object Windows.Forms.Button -Property @{Text="这是家里第一台电脑`n使用记录保存在这台，其他电脑以后加入它";AutoSize=$true;MinimumSize=(New-Object Drawing.Size 380,64);TextAlign='MiddleLeft';Padding=(New-Object Windows.Forms.Padding 10,6,10,6);Margin=(New-Object Windows.Forms.Padding 0,0,0,8)}
    $join=New-Object Windows.Forms.Button -Property @{Text=('加入已经装好的家庭'+"`n"+'需要记录主机“陪伴时光”里“添加一台电脑”的配对码');AutoSize=$true;MinimumSize=(New-Object Drawing.Size 380,64);TextAlign='MiddleLeft';Padding=(New-Object Windows.Forms.Padding 10,6,10,6)}
    $first.Add_Click({$choice.Role='server';$form.Close()})
    $join.Add_Click({$choice.Role='client';$form.Close()})
    $column.Controls.AddRange(@($label,$first,$join))
    $form.Controls.Add($column)
    [void]$form.ShowDialog()
    $choice.Role
}
try{
    $config=Join-Path $env:LOCALAPPDATA 'FamilyUsageSync\config.json'
    $role=$null
    if(Test-Path -LiteralPath $config){$role=(Get-Content -LiteralPath $config -Raw|ConvertFrom-Json).Role}
    if(-not $role){
        # A folder opened over the network is never the first computer.
        if($PSScriptRoot.StartsWith('\\')){$role='client'}else{$role=Read-Role}
        if(-not $role){exit 1}
    }
    if($role -eq 'server'){& (Join-Path $PSScriptRoot 'Setup.ps1') -Mode Host}
    else{& (Join-Path $PSScriptRoot 'Update-SecondPC.ps1')}
    exit $LASTEXITCODE
}catch{
    Show-Message ('没有完成：'+$_.Exception.Message)
    exit 1
}
