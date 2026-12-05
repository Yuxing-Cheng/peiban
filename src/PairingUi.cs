using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Runtime.InteropServices;

// The two pairing windows: "添加一台电脑" on the record host and "加入家庭" on a new computer.
partial class FamilySync {
    [DllImport("kernel32.dll")]
    static extern bool FreeConsole();
    static Font UiFont(float size,FontStyle style){
        return new Font("Microsoft YaHei UI",size,style);
    }
    // The app icon (app.ico, embedded). 0 gives every size, for windows; the tray asks for its own.
    internal static Icon AppIcon(int size){
        try{
            using(var s=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))return size>0?new Icon(
                s,
                size,
                size
            ):new Icon(s);
        }catch{
            return SystemIcons.Application;
        }
    }
    static Label UiLabel(string text,float size,FontStyle style){
        return new Label{
            Text=text,
            Font=UiFont(size,style),
            AutoSize=true,
            MaximumSize=new Size(460,0),
            Margin=new Padding(0,0,0,10)
        };
    }
    static Form UiForm(string title){
        return new Form{Text=title,Icon=AppIcon(0),Font=UiFont(
            10,
            FontStyle.Regular
            ),StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(20),TopMost=true};
    }
    static FlowLayoutPanel UiColumn(){
        return new FlowLayoutPanel{
            FlowDirection=FlowDirection.TopDown,
            AutoSize=true,
            WrapContents=false,
            Dock=DockStyle.Fill
        };
    }
    static int PeerCount(){
        try{
            var doc=Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"config.json"))));
            return doc.ContainsKey("Peers")?Items(doc["Peers"]).Count():0;
        }catch{
            return -1;
        }
    }
    static Dictionary<string,object> LastPeer(){
        try{
            var doc=Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"config.json"))));
            var peers=Items(doc.ContainsKey("Peers")?doc["Peers"]:null).ToList();
            return peers.Count>0?Map(peers[peers.Count-1]):null;
        }catch{
            return null;
        }
    }
    // False once the code was used up, cancelled by five wrong tries, or expired.
    static bool CodeOpen(string code){
        using(PairGuard()){
            return LoadCodes().Codes.Any(c=>c.Expires>NowMs()&&Equal(CodeHash(c.Salt,NormalizeCode(code)),c.Hash));
        }
    }
    static List<string> PeerNames(){
        var names=new List<string>();
        try{
            var doc=Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"config.json"))));
            foreach(var p in Items(doc.ContainsKey("Peers")?doc["Peers"]:null))names.Add(Str(Map(p),"Name"));
        }catch{}
        return names;
    }

    // Host: show a one-time code and wait for the new computer.
    static int AddComputerDialog(){
        if(C.Role!="server"){
            MessageBox.Show("这台电脑不是记录主机。请在记录主机上点“添加电脑”。","添加一台电脑",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return 1;
        }
        FreeConsole();
        Application.EnableVisualStyles();
        string code=NewPairingCode("新电脑");
        int before=PeerCount();
        var started=DateTime.UtcNow;
        var form=UiForm("添加一台电脑");
        var col=UiColumn();
        col.Controls.Add(UiLabel("在新电脑上开始安装，出现“加入家庭”窗口时，输入这个配对码：",10,FontStyle.Regular));
        col.Controls.Add(UiLabel(code.Substring(0,4)+" "+code.Substring(4),30,FontStyle.Bold));
        col.Controls.Add(UiLabel("新电脑会显示一个核对数字，和这里的一样才继续：",10,FontStyle.Regular));
        col.Controls.Add(UiLabel(CheckNumber(code,C.Pin),20,FontStyle.Bold));
        var status=UiLabel("",10,FontStyle.Regular);
        col.Controls.Add(status);
        var close=new Button{Text="关闭",AutoSize=true,DialogResult=DialogResult.Cancel};
        col.Controls.Add(close);
        form.Controls.Add(col);
        form.CancelButton=close;
        bool joined=false;
        string newId=null;
        var timer=new System.Windows.Forms.Timer{Interval=1000};
        timer.Tick+=(s,e)=>{
            if(newId==null&&before>=0&&PeerCount()>before){
                var peer=LastPeer();
                newId=peer==null?"":Str(peer,"Id");
                joined=true;
            }
            if(newId!=null){
                // The host has handed out a configuration; "joined" only once the new
                // computer has really synced (the reply could have been lost on the way).
                Guid g;
                if(Guid.TryParse(newId,out g)&&File.Exists(Path.Combine(Root,"devices",g.ToString("N")+".json"))){
                    var peer=LastPeer();
                    status.Text="已加入："+(peer==null?"新电脑":Str(peer,"Name"))+"，第一次同步已完成。可以关闭这个窗口。";
                    timer.Stop();
                }else status.Text="主机已把配置发给新电脑，正在等它第一次同步（约 15 秒）……如果新电脑显示“连不上主机”，关闭这个窗口再点一次“添加电脑”。";
                return;
            }
            if(!CodeOpen(code)){
                status.Text="这个配对码已作废（输错太多次或已过期）。关闭后再点一次“添加电脑”。";
                timer.Stop();
                return;
            }
            var left=TimeSpan.FromMinutes(CodeMinutes)-(DateTime.UtcNow-started);
            if(left<TimeSpan.Zero)left=TimeSpan.Zero;
            status.Text="等待新电脑加入……配对码 "+((int)left.TotalMinutes)+":"+left.Seconds.ToString("D2")+" 后失效，只能用一次。";
        };
        timer.Start();
        form.ShowDialog();
        timer.Stop();
        if(!joined)CancelPairingCode(code);
        return joined?0:1;
    }

    // New computer: find the host, check the number, send the code, write the client
    // configuration to output (the same shape as a pairing file, read by Setup.ps1).
    static int JoinDialog(string output){
        FreeConsole();
        Application.EnableVisualStyles();
        var form=UiForm("加入家庭");
        var col=UiColumn();
        var intro=UiLabel("正在家庭网络里寻找记录主机……",10,FontStyle.Regular);
        var hosts=new ComboBox{
            DropDownStyle=ComboBoxStyle.DropDownList,
            Width=300,
            Margin=new Padding(0,0,0,10),
            Visible=false
        };
        var codeLabel=UiLabel("在记录主机上点“添加电脑”，输入主机屏幕上的 8 位配对码：",10,FontStyle.Regular);
        var codeBox=new TextBox{Width=200,Font=UiFont(18,FontStyle.Bold),MaxLength=9,Margin=new Padding(0,0,0,10)};
        var check=UiLabel("",10,FontStyle.Regular);
        var buttons=new FlowLayoutPanel{FlowDirection=FlowDirection.LeftToRight,AutoSize=true};
        var next=new Button{Text="下一步",AutoSize=true,Enabled=false};
        var again=new Button{Text="再找一次",AutoSize=true,Visible=false};
        var file=new Button{Text="改用配对文件…",AutoSize=true};
        var cancel=new Button{Text="取消",AutoSize=true,DialogResult=DialogResult.Cancel};
        buttons.Controls.AddRange(new Control[]{next,again,file,cancel});
        col.Controls.AddRange(new Control[]{intro,hosts,codeLabel,codeBox,check,buttons});
        form.Controls.Add(col);
        form.CancelButton=cancel;
        form.AcceptButton=next;
        List<FoundHost> found=new List<FoundHost>();
        // checkedCode is the code the shown check number was made from; only it is sent.
        string pin=null,checkedCode=null;
        int result=1;
        Action<bool> busy=b=>{
            codeBox.ReadOnly=b;
            hosts.Enabled=!b;
        };
        Action<Action> ui=a=>{
            if(form.IsHandleCreated&&!form.IsDisposed)form.BeginInvoke(a);
        };
        Action refresh=()=>{
            next.Enabled=hosts.SelectedIndex>=0&&NormalizeCode(codeBox.Text).Length==8;
        };
        Action search=()=>{
            intro.Text="正在家庭网络里寻找记录主机……";
            again.Visible=false;
            hosts.Visible=false;
            new Thread(()=>{
                List<FoundHost> list;
                try{
                    list=Discover(2500);
                }catch{
                    list=new List<FoundHost>();
                }
                ui(()=>{
                    found=list;
                    hosts.Items.Clear();
                    foreach(var h in list)hosts.Items.Add(h.Name+"（"+h.Address+"）");
                    if(list.Count>0){
                        hosts.SelectedIndex=0;
                        hosts.Visible=true;
                        intro.Text=list.Count==1?"找到记录主机：":"找到 "+list.Count+" 台记录主机，选你家的那一台：";
                    }else{
                        intro.Text="没有找到记录主机。请确认主机已开机并登录 Windows、两台电脑连在同一个家庭网络，然后点“再找一次”。";
                        again.Visible=true;
                    }
                    refresh();
                });
            }){IsBackground=true}.Start();
        };
        codeBox.TextChanged+=(s,e)=>{
            pin=null;
            check.Text="";
            next.Text="下一步";
            refresh();
        };
        hosts.SelectedIndexChanged+=(s,e)=>{
            pin=null;
            check.Text="";
            next.Text="下一步";
            refresh();
        };
        again.Click+=(s,e)=>search();
        file.Click+=(s,e)=>{
            using(var dialog=new OpenFileDialog{Title="选择主机生成的配对文件",Filter="配对文件 (*.json)|*.json"}){
                if(dialog.ShowDialog(form)!=DialogResult.OK)return;
                File.Copy(dialog.FileName,output,true);
                result=0;
                form.Close();
            }
        };
        next.Click+=(s,e)=>{
            var host=found[hosts.SelectedIndex];
            string code=NormalizeCode(codeBox.Text);
            next.Enabled=false;
            if(pin==null){
                check.Text="正在连接主机……";
                busy(true);
                new Thread(()=>{
                    string got=null,error=null;
                    try{
                        got=ProbePin(host.Address,host.Port);
                    }catch(Exception ex){
                        error=ex.Message;
                    }
                    ui(()=>{
                        busy(false);
                        if(got==null){
                            check.Text="连不上主机："+error;
                            refresh();
                            return;
                        }
                        pin=got;
                        checkedCode=code;
                        check.Text="核对数字："+CheckNumber(code,pin)+"\n和主机屏幕上的核对数字一样吗？一样才点“一样，加入”。不一样请点取消，告诉家长。";
                        check.Font=UiFont(11,FontStyle.Bold);
                        next.Text="一样，加入";
                        next.Enabled=true;
                    });
                }){IsBackground=true}.Start();
                return;
            }
            check.Text="正在加入……";
            string confirmed=pin,sent=checkedCode;
            busy(true);
            new Thread(()=>{
                JoinResult joined;
                try{
                    joined=Join(host.Address,host.Port,confirmed,sent);
                }catch(Exception ex){
                    joined=new JoinResult{Ok=false,Message="连不上主机："+ex.Message};
                }
                ui(()=>{
                    busy(false);
                    if(!joined.Ok){
                        check.Font=UiFont(10,FontStyle.Regular);
                        check.Text=joined.Message;
                        pin=null;
                        next.Text="下一步";
                        refresh();
                        return;
                    }
                    Atomic(output,Json().Serialize(joined.Config));
                    result=0;
                    form.Close();
                });
            }){IsBackground=true}.Start();
        };
        form.Shown+=(s,e)=>search();
        form.ShowDialog();
        return result;
    }
}
