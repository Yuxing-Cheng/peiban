using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Text.RegularExpressions;

// "陪伴时光" (--panel): the one place a parent goes to. Layout borrowed from family/device
// settings screens (Mobbin: YouTube Family Center, Brave/Comet sync, Brick, Render): today's
// numbers first, then one ✓/✕ line per part with its age, the family's computers as rows with
// "本机" marked and "添加一台电脑" as the last row, the update, and the everyday buttons.
// Opening it also starts a monitor that is not running (what the old 启动陪伴时光 launcher did).
partial class FamilySync {
    internal class PanelCheck {
        public bool Ok;
        public string Text,Detail="";
    }
    internal class PanelState {
        public string Role="",YouTube="",Limit="",Roblox="",Update="",PushId;
        public bool SyncOk,MonitorsOk,IsHost,Installed;
        public List<PanelCheck> Checks=new List<PanelCheck>();
        public List<string[]> Devices=new List<string[]>();
    }
    static bool SyncRunning(){
        Mutex m;
        if(!Mutex.TryOpenExisting("Local\\FamilyUsageSync",out m))return false;
        m.Dispose();
        return true;
    }
    static bool GuardRunning(){
        return GuardRunningNow();
    }
    static string Ago(DateTime utc){
        var d=DateTime.UtcNow-utc;
        if(d<TimeSpan.FromMinutes(1))return "刚刚";
        if(d<TimeSpan.FromHours(1))return (int)d.TotalMinutes+" 分钟前";
        if(d<TimeSpan.FromDays(1))return (int)d.TotalHours+" 小时前";
        return utc.ToLocalTime().ToString("M月d日 HH:mm");
    }
    static string PanelDuration(double seconds){
        if(seconds<=0)return "0 分钟";
        if(seconds<60)return "不到 1 分钟";
        int m=(int)(seconds/60);
        return m<60?m+" 分钟":m/60+" 小时"+(m%60>0?" "+m%60+" 分钟":"");
    }
    // The computer name sits near the start of each device file; the rest can be megabytes.
    static string DeviceName(string file){
        try{
            using(var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                var buf=new byte[600];
                int n=s.Read(buf,0,buf.Length);
                var m=Regex.Match(Encoding.UTF8.GetString(buf,0,n),"\"computer\":\"([^\"]{1,80})\"");
                return m.Success?Regex.Unescape(m.Groups[1].Value):null;
            }
        }catch{
            return null;
        }
    }
    // Today's YouTube time as the recorder last published it, and the limit. A missing or
    // stale status is shown as unknown, never as 0, unless the recorder is running.
    static void ReadYouTubeToday(PanelState st,bool recorder){
        LimitStatus s=null;
        try{
            s=Json().Deserialize<LimitStatus>(ReadShared(Path.Combine(Root,"youtube-limit-status.json")));
        }catch{}
        DateTime now=DateTime.Now;
        string today=now.ToString("yyyy-MM-dd");
        bool known=s!=null&&s.day==today;
        double used=known?s.usedMs:0;
        st.YouTube=known||recorder?"YouTube "+PanelDuration(used/1000):"YouTube 时长未知";
        var settings=UsageLimit.LoadSettings(Root);
        if(!settings.enabled){
            st.Limit="没有设每日限额";
            return;
        }
        int extra;
        UsageLimit.LoadGrants(Root).TryGetValue(today,out extra);
        double allowed=(UsageLimit.AllowanceMinutes(settings,now)+Math.Max(0,extra))*60.0;
        st.Limit="每日限额 "+PanelDuration(UsageLimit.AllowanceMinutes(
            settings,
            now
            )*60.0)+(extra>0?"，今天另加 "+extra+" 分钟":"");
        if(known||recorder)st.Limit+=allowed-used/1000>0?" · 还剩 "+PanelDuration(allowed-used/1000):" · 今天已用完";
    }
    // Roblox time today on this computer, from the monitor's approved sessions.
    static string RobloxToday(bool guard){
        List<Session> list;
        try{
            list=File.Exists(Guard.SessionsFile)?Json().Deserialize<List<Session>>(ReadShared(Guard.SessionsFile)):new List<Session>();
        }catch{
            return "Roblox 时长未知";
        }
        DateTime from=DateTime.Today.ToUniversalTime(),now=DateTime.UtcNow;
        double sum=0;
        foreach(var s in list??new List<Session>()){
            if(!String.IsNullOrEmpty(s.Computer)&&!String.Equals(
                s.Computer,
                Environment.MachineName,
                StringComparison.OrdinalIgnoreCase
            ))continue;
            DateTime a=Time(s.StartUtc);
            DateTime b=s.Status=="running"&&guard?now:Time(!String.IsNullOrEmpty(s.EndUtc)?s.EndUtc:s.LastSeenUtc);
            if(a==DateTime.MinValue||b==DateTime.MinValue)continue;
            if(a<from)a=from;
            if(b>a)sum+=(b-a).TotalSeconds;
        }
        return "Roblox "+PanelDuration(sum);
    }
    internal static PanelState ReadPanelState(){
        var st=new PanelState();
        Config config=null;
        try{
            config=ReadConfig();
        }catch{}
        if(config==null){
            st.Role="这台电脑还没有装好同步程序。请运行安装文件夹里的 安装陪伴时光.cmd。";
            return st;
        }
        st.Installed=true;
        st.IsHost=config.Role=="server";
        st.Role=Environment.MachineName+" · "+(st.IsHost?"记录主机":"已加入 "+config.Host);
        bool sync=SyncRunning(),guard=GuardRunning();
        st.MonitorsOk=sync&&guard;
        ReadYouTubeToday(st,sync);
        st.Roblox=RobloxToday(guard);

        var syncCheck=new PanelCheck();
        DateTime syncedAt=DateTime.MinValue;
        try{
            var s=Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"status.json"))));
            syncedAt=Time(Str(s,"checkedAt"));
            bool ok=s.ContainsKey("ok")&&s["ok"] is bool&&(bool)s["ok"];
            bool fresh=DateTime.UtcNow-syncedAt<TimeSpan.FromMinutes(2);
            st.SyncOk=syncCheck.Ok=ok&&fresh;
            syncCheck.Text=(ok?(fresh?"同步正常":"之后没有再同步"):"同步出错")+" · "+Ago(syncedAt);
            if(!ok)syncCheck.Detail=Str(s,"message");
        }catch{
            syncCheck.Text="还没有同步记录";
        }
        st.Checks.Add(syncCheck);
        st.Checks.Add(new PanelCheck{Ok=sync,Text=sync?"YouTube 记录运行中":"YouTube 记录没有运行"});
        var guardCheck=new PanelCheck{Ok=guard,Text=guard?"Roblox 监控运行中":"Roblox 监控没有运行"};
        if(!guard){
            try{
                if(File.Exists(Guard.StopMarker))guardCheck.Text+="（家长已用密码退出）";
                else if(File.Exists(Guard.ErrorFile))guardCheck.Detail="上次出错："+File.ReadAllText(
                    Guard.ErrorFile,
                    Encoding.UTF8
                ).Trim();
            }catch{}
        }
        st.Checks.Add(guardCheck);

        if(st.IsHost){
            st.Devices.Add(new[]{Environment.MachineName+"（本机）","记录主机"});
            foreach(var p in config.Peers??new Peer[0]){
                Guid g;
                string file=Guid.TryParse(p.Id,out g)?Path.Combine(Root,"devices",g.ToString("N")+".json"):null;
                if(file!=null&&File.Exists(file))st.Devices.Add(new[]{
                    DeviceName(file)??p.Name,
                    "上次同步 "+Ago(File.GetLastWriteTimeUtc(file))
                });
                else st.Devices.Add(new[]{p.Name,"还没有同步过"});
            }
            // An open pairing code from the add-computer window: the computer that may join next.
            try{
                if(File.Exists(CodesFile())){
                    var codes=Json().Deserialize<PairingCodes>(ReadShared(CodesFile()));
                    double now=NowMs();
                    foreach(var c in (codes==null||codes.Codes==null?new List<PairingCode>():codes.Codes).Where(c=>c.Expires>now)){
                        st.Devices.Add(new[]{
                            String.IsNullOrEmpty(c.Name)?"新电脑":c.Name,
                            "等待加入 · "+Math.Ceiling((c.Expires-now)/60000)+" 分钟后失效"
                        });
                    }
                }
            }catch{}
            var m=UpdateManifest();
            if(m==null)st.Update="还没有可推送的版本（在这台主机上运行一次 安装陪伴时光.cmd 后才有）。";
            else{
                string id=Str(
                    m,
                    "id"
                ),when=Time(Str(
                    m,
                    "created"
                ))==DateTime.MinValue?"":Time(Str(m,"created")).ToLocalTime().ToString("M月d日 HH:mm")+" 的";
                if(Equal(id,ReleasedId()))st.Update="其他电脑正在使用 "+when+"版本（"+id.Substring(0,8)+"）。";
                else{
                    st.PushId=id;
                    st.Update="这台主机已装好新版本（"+id.Substring(0,8)+"），还没有推送给其他电脑。先在这台电脑上确认 Roblox 监控和 YouTube 记录正常，再推送。";
                }
            }
        }else{
            st.Devices.Add(new[]{
                Environment.MachineName+"（本机）",
                syncedAt==DateTime.MinValue?"还没有同步过":"上次同步 "+Ago(syncedAt)
            });
            st.Devices.Add(new[]{config.Host??"",  "记录主机"});
            string last="";
            try{
                last=File.ReadAllLines(
                    Path.Combine(Root,"update-log.txt"),
                    Encoding.UTF8
                ).LastOrDefault(l=>l.Trim().Length>0)??"";
            }catch{}
            string applied="";
            try{
                var a=Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"update-applied.json"))));
                applied="上次自动更新 "+Ago(Time(Str(a,"at")))+"。";
            }catch{}
            st.Update=(applied.Length>0?applied:"还没有收到过主机推送的更新。")+(last.Length>0?"\n最近记录："+last:"");
        }
        return st;
    }
    // Returns false when the logon task is missing (a half-finished install, or never installed).
    static bool StartMonitors(){
        string sid=System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        bool all=true;
        try{
            var info=new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory,"schtasks.exe"),
                "/run /tn \"FamilyUsageSync-"+sid+"\""
            ){UseShellExecute=false,CreateNoWindow=true};
            using(var p=Process.Start(info)){
                if(!p.WaitForExit(10000)||p.ExitCode!=0)all=false;
            }
        }catch{
            all=false;
        }
        // The parent asked for the monitor: clear an earlier stop and start it here if the
        // agent has not yet (or the old RobloxGuardV2 task is gone).
        try{
            File.Delete(Guard.StopMarker);
            if(!GuardRunningNow()&&Guard.PasswordReady)RunSelf("--guard --supervised");
        }catch{}
        return all;
    }
    // The parent-password question used before stopping or removing: explains what will happen,
    // checks the password (same lockout as the YouTube unlock) and returns whether it was right.
    // A speed bump for children on a shared admin account, not a lock.
    internal static bool ConfirmParent(Form owner,string title,string explanation,string action){
        var form=UiForm(title);
        var col=UiColumn();
        var text=UiLabel(explanation,10,FontStyle.Regular);
        var label=UiLabel("家长密码",10,FontStyle.Bold);
        label.Margin=new Padding(0,6,0,4);
        var box=new TextBox{UseSystemPasswordChar=true,Width=260,Margin=new Padding(0,0,0,6)};
        var error=UiLabel("",9,FontStyle.Regular);
        error.ForeColor=Color.FromArgb(162,57,58);
        var row=new FlowLayoutPanel{FlowDirection=FlowDirection.LeftToRight,AutoSize=true,Margin=new Padding(0,6,0,0)};
        var ok=new Button{
            Text=action,
            AutoSize=true,
            Padding=new Padding(8,4,8,4),
            Margin=new Padding(0,0,8,0),
            ForeColor=Color.FromArgb(162,57,58)
        };
        var cancel=new Button{Text="取消",AutoSize=true,Padding=new Padding(8,4,8,4),DialogResult=DialogResult.Cancel};
        row.Controls.AddRange(new Control[]{ok,cancel});
        col.Controls.AddRange(new Control[]{text,label,box,error,row});
        form.Controls.Add(col);
        form.AcceptButton=ok;
        form.CancelButton=cancel;
        ok.Click+=(s,e)=>{
            string problem=UsageLimit.CheckPassword(Root,box.Text);
            box.Clear();
            if(problem!=null){
                error.Text=problem;
                return;
            }
            form.DialogResult=DialogResult.OK;
        };
        return (owner==null?form.ShowDialog():form.ShowDialog(owner))==DialogResult.OK;
    }
    // --confirm-parent <title> <explanation> <button>: for Setup.ps1 -Action Remove. Exit code 0
    // when the password was right.
    static int ConfirmParentDialog(string title,string explanation,string action){
        FreeConsole();
        Application.EnableVisualStyles();
        return ConfirmParent(null,title,explanation,action)?0:1;
    }
    // Asks for the parent password, then runs the installed Setup.ps1 -Action Uninstall elevated
    // (tasks, firewall rules, browser bridge and shortcut go; records and password stay).
    static void StopThisComputer(Form owner){
        string setup=Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName),"Setup.ps1");
        if(!File.Exists(setup)){
            MessageBox.Show(
                owner,
                "这台电脑上的程序还是旧版本，找不到停用脚本。请先运行一次 安装陪伴时光.cmd 升级，再回来停用。",
                "陪伴时光",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
            return;
        }
        if(!ConfirmParent(
            owner,
            "停用这台电脑",
            "停用后，这台电脑不再记录 YouTube、不再拦截 Roblox，也不再和其他电脑同步。已有的使用记录和家长密码都会保留；以后运行一次 安装陪伴时光.cmd 就能重新启用。\n\n想彻底卸载并选择是否删除记录，请到 Windows 设置的“应用”里卸载“陪伴时光”。",
            "停用"
        ))return;
        try{
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -ExecutionPolicy Bypass -File \""+setup+"\" -Action Uninstall"
                ){UseShellExecute=true,Verb="runas"});
        }catch(Exception ex){
            MessageBox.Show(owner,"没有开始停用："+ex.Message,"陪伴时光",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    // The help page is embedded (help.html); written next to the records and opened in the browser.
    static void OpenHelp(){
        try{
            string file=Path.Combine(Directory.Exists(Root)?Root:Path.GetTempPath(),"陪伴时光-帮助.html");
            using(var from=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("help.html"))using(var to=File.Create(file))from.CopyTo(to);
            Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
        }catch(Exception ex){
            MessageBox.Show("没有打开帮助："+ex.Message,"陪伴时光",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    static void RunSelf(string arguments){
        Process.Start(new ProcessStartInfo(
            Process.GetCurrentProcess().MainModule.FileName,
            arguments
            ){UseShellExecute=false,CreateNoWindow=true});
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr window,int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);
    // One 陪伴时光 window at a time: a second start (desktop icon, tray click) brings the open one
    // to the front instead.
    static void ShowOpenPanel(){
        int me=Process.GetCurrentProcess().Id;
        foreach(var p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName)){
            if(p.Id==me||p.MainWindowHandle==IntPtr.Zero||p.MainWindowTitle!="陪伴时光")continue;
            ShowWindow(p.MainWindowHandle,9);
            SetForegroundWindow(p.MainWindowHandle);
            return;
        }
    }

    static int PanelDialog(){
        FreeConsole();
        bool first;
        var only=new Mutex(true,"Local\\PeibanPanel",out first);
        if(!first){
            ShowOpenPanel();
            return 0;
        }
        try{
            return PanelWindow();
        }finally{
            only.ReleaseMutex();
            only.Dispose();
        }
    }

    static int PanelWindow(){
        Application.EnableVisualStyles();
        var first=ReadPanelState();
        Color green=Color.FromArgb(31,106,88),red=Color.FromArgb(162,57,58),gray=SystemColors.GrayText;
        var form=UiForm("陪伴时光");
        form.TopMost=false;
        form.MinimizeBox=true;
        var col=UiColumn();
        Func<string,Label> section=t=>{
            var l=UiLabel(t,9,FontStyle.Bold);
            l.ForeColor=gray;
            l.Margin=new Padding(0,16,0,6);
            return l;
        };
        Func<string,Button> button=t=>new Button{
            Text=t,
            AutoSize=true,
            Padding=new Padding(8,4,8,4),
            Margin=new Padding(0,0,8,0)
        };
        var title=UiLabel("陪伴时光",15,FontStyle.Bold);
        title.Margin=new Padding(0);
        var role=UiLabel("",9,FontStyle.Regular);
        role.ForeColor=gray;
        role.Margin=new Padding(0,2,0,0);
        // Today's numbers come first: the biggest thing on the window.
        var todayHead=section("这台电脑今天");
        var youtube=UiLabel("",20,FontStyle.Bold);
        youtube.Margin=new Padding(0);
        var limit=UiLabel("",9.5f,FontStyle.Regular);
        limit.ForeColor=gray;
        limit.Margin=new Padding(0,0,0,4);
        var roblox=UiLabel("",12,FontStyle.Regular);
        roblox.Margin=new Padding(0);
        var checks=new FlowLayoutPanel{
            FlowDirection=FlowDirection.TopDown,
            AutoSize=true,
            WrapContents=false,
            Margin=new Padding(0,16,0,0)
        };
        var restart=button("重新启动监控");
        restart.Margin=new Padding(0,6,0,0);
        var devicesHead=section("家里的电脑");
        var devices=new TableLayoutPanel{ColumnCount=2,AutoSize=true,Margin=new Padding(0)};
        var add=new LinkLabel{
            Text="＋ 添加一台电脑",
            AutoSize=true,
            Font=UiFont(10,FontStyle.Regular),
            Margin=new Padding(0,4,0,0)
        };
        var updateHead=section("更新");
        var update=UiLabel("",9.5f,FontStyle.Regular);
        update.Margin=new Padding(0,0,0,6);
        var push=button("推送给其他电脑");
        var actions=new FlowLayoutPanel{
            FlowDirection=FlowDirection.LeftToRight,
            AutoSize=true,
            Margin=new Padding(0,20,0,0)
        };
        var report=button("打开使用记录");
        report.Font=UiFont(10.5f,FontStyle.Bold);
        var limits=button("YouTube 每日时长");
        var close=button("关闭");
        close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange(new Control[]{report,limits,close});
        // The risky action sits apart at the bottom, in red, behind the parent password.
        var stop=new LinkLabel{
            Text="停用这台电脑的记录和监控…",
            AutoSize=true,
            Font=UiFont(9,FontStyle.Regular),
            Margin=new Padding(0),
            LinkColor=red,
            ActiveLinkColor=red,
            VisitedLinkColor=red
        };
        var help=new LinkLabel{Text="帮助",AutoSize=true,Font=UiFont(9,FontStyle.Regular),Margin=new Padding(0,0,18,0)};
        var foot=new FlowLayoutPanel{
            FlowDirection=FlowDirection.LeftToRight,
            AutoSize=true,
            Margin=new Padding(0,18,0,0)
        };
        foot.Controls.AddRange(new Control[]{help,stop});
        var version=UiLabel("版本 "+AppVersion+(AppCommit.Length>0?" · "+AppCommit:""),9,FontStyle.Regular);
        version.ForeColor=gray;
        version.Margin=new Padding(0,6,0,0);
        col.Controls.AddRange(new Control[]{
            title,
            role,
            todayHead,
            youtube,
            limit,
            roblox,
            checks,
            restart,
            devicesHead,
            devices,
            add,
            updateHead,
            update,
            push,
            actions,
            foot,
            version
        });
        form.Controls.Add(col);
        form.CancelButton=close;
        // Rows are rebuilt only when their text changes, so the 3-second refresh does not flicker.
        string checksKey=null,devicesKey=null;
        Action<PanelState> show=st=>{
            role.Text=st.Role;
            role.ForeColor=st.Installed?gray:red;
            foreach(Control c in new Control[]{
                todayHead,
                youtube,
                limit,
                roblox,
                checks,
                devicesHead,
                devices,
                updateHead,
                update
            })c.Visible=st.Installed;
            youtube.Text=st.YouTube;
            limit.Text=st.Limit;
            roblox.Text=st.Roblox;
            string ck=String.Join("\n",st.Checks.Select(c=>c.Ok+c.Text+c.Detail));
            if(ck!=checksKey){
                checksKey=ck;
                checks.SuspendLayout();
                foreach(Control c in checks.Controls.Cast<Control>().ToList())c.Dispose();
                foreach(var c in st.Checks){
                    var l=UiLabel((c.Ok?"✓  ":"✕  ")+c.Text,10.5f,FontStyle.Regular);
                    l.ForeColor=c.Ok?green:red;
                    l.Margin=new Padding(0,0,0,4);
                    checks.Controls.Add(l);
                    if(c.Detail.Length>0){
                        var d=UiLabel(c.Detail,9,FontStyle.Regular);
                        d.ForeColor=gray;
                        d.Margin=new Padding(22,0,0,4);
                        checks.Controls.Add(d);
                    }
                }
                checks.ResumeLayout();
            }
            string dk=String.Join("\n",st.Devices.Select(r=>r[0]+"\t"+r[1]));
            if(dk!=devicesKey){
                devicesKey=dk;
                devices.SuspendLayout();
                foreach(Control c in devices.Controls.Cast<Control>().ToList())c.Dispose();
                devices.RowCount=0;
                foreach(var r in st.Devices){
                    var name=UiLabel(r[0],10.5f,r[0].EndsWith("（本机）")?FontStyle.Bold:FontStyle.Regular);
                    name.Margin=new Padding(0,0,24,6);
                    var detail=UiLabel(r[1],9.5f,FontStyle.Regular);
                    detail.ForeColor=gray;
                    detail.Margin=new Padding(0,2,0,6);
                    devices.Controls.Add(name);
                    devices.Controls.Add(detail);
                }
                devices.ResumeLayout();
            }
            add.Visible=st.IsHost;
            update.Text=st.Update;
            report.Enabled=limits.Enabled=st.Installed;
            stop.Visible=st.Installed;
            restart.Visible=st.Installed&&!st.MonitorsOk;
            push.Visible=st.IsHost&&st.PushId!=null;
            push.Tag=st.PushId;
        };
        show(first);
        report.Click+=(s,e)=>RunSelf("--report");
        add.LinkClicked+=(s,e)=>RunSelf("--add-computer");
        limits.Click+=(s,e)=>RunSelf("--limits");
        stop.LinkClicked+=(s,e)=>StopThisComputer(form);
        help.LinkClicked+=(s,e)=>OpenHelp();
        // schtasks can take seconds; never on the UI thread.
        Action startMonitors=()=>{
            restart.Enabled=false;
            ThreadPool.QueueUserWorkItem(x=>{
                bool ok=StartMonitors();
                try{
                    form.BeginInvoke((Action)(()=>{
                        restart.Enabled=true;
                        if(!ok)MessageBox.Show(
                            form,
                            "监控没有安装完整。请在这台电脑上运行一次 安装陪伴时光.cmd（其他电脑：打开记录主机的共享文件夹运行它）。",
                            "陪伴时光",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning
                        );
                    }));
                }catch{}
            });
        };
        restart.Click+=(s,e)=>startMonitors();
        push.Click+=(s,e)=>{
            var id=push.Tag as string;
            if(id==null)return;
            if(MessageBox.Show(
                form,
                "其他电脑会在下次同步时（约 15 秒内）自动下载并安装这个版本；Roblox 正在运行的电脑会等它退出后再装。\n\n这台主机上的 Roblox 监控和 YouTube 记录都确认正常了吗？",
                "推送给其他电脑",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
                )!=DialogResult.Yes)return;
            try{
                ReleaseUpdate(id);
                push.Visible=false;
            }catch(Exception ex){
                MessageBox.Show(form,"没有推送成功："+ex.Message,"陪伴时光",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        };
        // Opening the window starts a monitor that is not running (the old launcher's job).
        form.Shown+=(s,e)=>{
            if(first.Installed&&!first.MonitorsOk)startMonitors();
        };
        // Reading the state touches only small files; done off the UI thread anyway.
        bool busy=false;
        var timer=new System.Windows.Forms.Timer{Interval=3000};
        timer.Tick+=(s,e)=>{
            if(busy)return;
            busy=true;
            ThreadPool.QueueUserWorkItem(x=>{
                PanelState st=null;
                try{
                    st=ReadPanelState();
                }catch{}
                try{
                    form.BeginInvoke((Action)(()=>{
                        if(st!=null)show(st);
                        busy=false;
                    }));
                }catch{}
            });
        };
        timer.Start();
        form.ShowDialog();
        timer.Stop();
        return 0;
    }
}
