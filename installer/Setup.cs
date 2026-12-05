using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;
using System.Drawing;
using System.ComponentModel;

class Setup : Form {
    RadioButton host=new RadioButton(),client=new RadioButton();
    CheckBox consent=new CheckBox();
    Button install=new Button();
    TextBox status=new TextBox();
    string folder;
    [STAThread] static void Main(string[] args){
        Application.EnableVisualStyles();
        var identity=WindowsIdentity.GetCurrent();
        if(args.Length==2&&args[0]=="--elevated"&&args[1]!=identity.User.Value){
            MessageBox.Show("此内测版须由同一个 Windows 管理员账户安装和使用，不能切换其他管理员身份。","安装未开始");
            return;
        }
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)){
            try{
                Process.Start(new ProcessStartInfo(
                    Application.ExecutablePath,
                    "--elevated "+identity.User.Value
                    ){UseShellExecute=true,Verb="runas"});
            }catch{
                MessageBox.Show("安装已取消，未作更改。");
            }
            return;
        }
        Application.Run(new Setup());
    }
    Setup(){
        Text="陪伴时光 · 内测安装 "+SetupVersion.Value;
        ClientSize=new Size(650,480);
        StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        var title=new Label{
            Text="安装陪伴时光",
            Location=new Point(24,20),
            AutoSize=true,
            Font=new Font(Font.FontFamily,18,FontStyle.Bold)
        };
        var desc=new Label{
            Text="记录 Roblox 和 YouTube 使用时间，支持家庭局域网同步。\n内测版：仅当前 Windows 账户；不是防绕过的电脑级安全产品。",
            Location=new Point(24,68),
            Size=new Size(602,55)
        };
        host.Text="第一台 / 唯一电脑（记录主机，需要专用家庭网络）";
        host.SetBounds(24,135,600,30);
        host.Checked=true;
        client.Text="加入家里已有的记录主机（在主机的“陪伴时光”里点“添加一台电脑”拿配对码）";
        client.SetBounds(24,175,600,30);
        consent.Text="我已获授权管理本设备，理解会记录使用时间、视频标题及填写的游戏账号。";
        consent.SetBounds(24,220,602,50);
        var note=new Label{
            Text="安装前退出 Roblox。扩展需手动加载，未安装时只能估算前台页面停留。\n数据保存在本机，并按配对设置同步到家庭主机；不上传厂商云端。",
            Location=new Point(24,278),
            Size=new Size(602,54)
        };
        install.Text="安装";
        install.SetBounds(490,343,135,36);
        install.Click+=Install;
        status.Multiline=true;
        status.ReadOnly=true;
        status.ScrollBars=ScrollBars.Vertical;
        status.SetBounds(24,392,602,65);
        Controls.AddRange(new Control[]{title,desc,host,client,consent,note,install,status});
        FormClosing+=(s,e)=>{
            if(!install.Enabled)e.Cancel=true;
        };
    }
    void Install(object sender,EventArgs e){
        if(!consent.Checked){
            MessageBox.Show("请先确认设备管理授权和记录范围。");
            return;
        }
        // A joining computer gets the "加入家庭" window (host discovery + pairing code) from
        // FamilySync\Setup.ps1. On a computer that is already set up, Setup.ps1 upgrades or
        // finishes the install and keeps its role, records and password.
        string pair="";
        bool existing=File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FamilyUsageSync",
            "config.json"
        ));
        string mode=existing?"Auto":host.Checked?"Host":"Client";
        install.Enabled=false;
        host.Enabled=client.Enabled=consent.Enabled=false;
        status.Text=existing?"这台电脑已经装过：正在升级，记录、配对和家长密码都保留。请勿关闭安装窗口。":client.Checked?"正在安装；接着会打开“加入家庭”窗口（输入主机上的配对码），然后设置家长密码。请勿关闭安装窗口。":"正在安装；随后会弹出家长密码设置。请勿关闭安装窗口。";
        var worker=new BackgroundWorker();
        worker.DoWork+=(s,a)=>{
            folder=Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyUsageInstaller",
                SetupVersion.Value+"-"+Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(folder);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))using(var archive=new ZipArchive(
                stream,
                ZipArchiveMode.Read
            )){
                foreach(var entry in archive.Entries){
                    string target=Path.GetFullPath(Path.Combine(folder,entry.FullName));
                    if(!target.StartsWith(
                        folder+Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase
                    ))throw new IOException("Invalid package path");
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if(!String.IsNullOrEmpty(entry.Name))entry.ExtractToFile(target);
                }
            }
            var info=new ProcessStartInfo(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "System32",
                    "WindowsPowerShell",
                    "v1.0",
                    "powershell.exe"
                ),
                "-NoProfile -ExecutionPolicy Bypass -File \""+Path.Combine(
                    folder,
                    "Install-Package.ps1"
                )+"\" -Mode "+mode+(pair.Length>0?" -PairingFile \""+pair+"\"":"")
            ){UseShellExecute=false,CreateNoWindow=true};
            using(var process=Process.Start(info)){
                process.WaitForExit();
                if(process.ExitCode!=0)throw new IOException("安装未完成，可能已有部分组件安装。日志："+Path.Combine(folder,"install.log"));
            }
        };
        worker.RunWorkerCompleted+=(s,a)=>{
            install.Enabled=true;
            host.Enabled=client.Enabled=consent.Enabled=true;
            if(a.Error!=null){
                status.Text=a.Error.Message;
                MessageBox.Show(a.Error.Message,"安装未完成");
                return;
            }
            status.Text="安装完成。桌面上的“陪伴时光”是以后唯一的入口。下一步：按说明加载浏览器扩展。";
            Process.Start(new ProcessStartInfo(Path.Combine(folder,"开始使用.txt")){UseShellExecute=true});
            install.Enabled=false;
            FormClosing-=(o,args)=>{};
            install.Text="已完成";
            install.Enabled=true;
            install.Click-=Install;
            install.Click+=(o,args)=>Close();
        };
        worker.RunWorkerAsync();
    }
}
