using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

// Per-computer daily YouTube allowance. The desktop recorder owns the clock;
// the browser extension only enforces the state reported here.
class LimitSettings {
    public bool enabled;
    public int weekdayMinutes=60, weekendMinutes=90;
}
class LimitStatus {
    public bool enabled, blocked;
    public string day, state;
    public double usedMs, limitMs, extraMs, remainingMs, at;
}
static class UsageLimit {
    public const int WarnMinutes=10, FinalWarnMinutes=2;
    static JavaScriptSerializer Json(){
        return new JavaScriptSerializer();
    }
    static double Now(){
        return (DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds;
    }
    static string SettingsFile(string root){
        return Path.Combine(root,"youtube-limit.json");
    }
    static string GrantsFile(string root){
        return Path.Combine(root,"youtube-limit-grants.json");
    }
    static string StatusFile(string root){
        return Path.Combine(root,"youtube-limit-status.json");
    }
    static string FailuresFile(string root){
        return Path.Combine(root,"youtube-limit-failures.json");
    }
    // Tests point this at a fixture; otherwise the Roblox monitor's password file is used.
    internal static string PasswordOverride;
    static string PasswordFile {
        get {
            return PasswordOverride??Guard.PasswordFile;
        }
    }

    static void Atomic(string file,string text) {
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,text,new UTF8Encoding(false));
            for(int attempt=0;;attempt++) {
                try{
                    if(File.Exists(file))File.Replace(temp,file,null);
                    else File.Move(temp,file);
                    break;
                }
                catch(IOException){
                    if(attempt>=7)throw;
                    Thread.Sleep(50);
                }
            }
        } finally {
            try{
                if(File.Exists(temp))File.Delete(temp);
            }catch(IOException){}
        }
    }
    static T Read<T>(string file) where T:class {
        try{
            return File.Exists(file)?Json().Deserialize<T>(File.ReadAllText(file)):null;
        }catch{
            return null;
        }
    }

    public static LimitSettings LoadSettings(string root){
        return Read<LimitSettings>(SettingsFile(root))??new LimitSettings();
    }
    public static void SaveSettings(string root,LimitSettings s) {
        s.weekdayMinutes=Math.Max(0,Math.Min(1440,s.weekdayMinutes));
        s.weekendMinutes=Math.Max(0,Math.Min(1440,s.weekendMinutes));
        Atomic(SettingsFile(root),Json().Serialize(s));
    }
    // Extra minutes granted by a parent, keyed by local day. Only today's entry matters.
    public static Dictionary<string,int> LoadGrants(string root){
        return Read<Dictionary<string,int>>(GrantsFile(root))??new Dictionary<string,int>();
    }
    public static void Grant(string root,string day,int minutes) {
        var grants=LoadGrants(root);
        foreach(var old in grants.Keys.Where(k=>String.CompareOrdinal(k,day)<0).ToList())grants.Remove(old);
        int current;
        grants.TryGetValue(day,out current);
        grants[day]=Math.Min(24*60,current+minutes);
        Atomic(GrantsFile(root),Json().Serialize(grants));
    }

    internal static int AllowanceMinutes(LimitSettings s,DateTime localDay) {
        bool weekend=localDay.DayOfWeek==DayOfWeek.Saturday||localDay.DayOfWeek==DayOfWeek.Sunday;
        return weekend?s.weekendMinutes:s.weekdayMinutes;
    }
    internal static LimitStatus Compute(LimitSettings s,int extraMinutes,double usedMs,DateTime localNow) {
        var status=new LimitStatus{
            enabled=s.enabled,
            day=localNow.ToString("yyyy-MM-dd"),
            usedMs=Math.Max(0,usedMs),
            at=Now(),
            state="off"
        };
        if(!s.enabled)return status;
        status.limitMs=AllowanceMinutes(s,localNow)*60000.0;
        status.extraMs=Math.Max(0,extraMinutes)*60000.0;
        status.remainingMs=Math.Max(0,status.limitMs+status.extraMs-status.usedMs);
        status.blocked=status.remainingMs<=0;
        status.state=status.blocked?"blocked":status.remainingMs<=WarnMinutes*60000?"warn":"ok";
        return status;
    }
    // Called by the desktop recorder after each save with today's recorded milliseconds.
    public static LimitStatus Publish(string root,double usedTodayMs) {
        DateTime now=DateTime.Now;
        int extra;
        LoadGrants(root).TryGetValue(now.ToString("yyyy-MM-dd"),out extra);
        var status=Compute(LoadSettings(root),extra,usedTodayMs,now);
        Atomic(StatusFile(root),Json().Serialize(status));
        return status;
    }
    // Native-host view: recompute from the recorder's last published usage so a fresh grant
    // or settings change applies immediately. A stale recorder fails open (no blocking).
    public static LimitStatus Current(string root) {
        DateTime now=DateTime.Now;
        var last=Read<LimitStatus>(StatusFile(root));
        if(last==null||last.day!=now.ToString("yyyy-MM-dd")||Now()-last.at>30000)return new LimitStatus{
            enabled=LoadSettings(root).enabled,
            day=now.ToString("yyyy-MM-dd"),
            state="unknown",
            at=Now()
        };
        int extra;
        LoadGrants(root).TryGetValue(last.day,out extra);
        return Compute(LoadSettings(root),extra,last.usedMs,now);
    }

    static bool Equal(byte[] a,byte[] b){
        int diff=a.Length^b.Length;
        for(int i=0;i<Math.Min(a.Length,b.Length);i++)diff|=a[i]^b[i];
        return diff==0;
    }
    // Same format and KDF as RobloxGuardV2: "1", base64 salt, base64 PBKDF2(600000) hash.
    internal static bool VerifyPassword(string passwordFile,string password) {
        if(String.IsNullOrEmpty(password)||password.Length>256||!File.Exists(passwordFile))return false;
        string[] lines=File.ReadAllLines(passwordFile);
        if(lines.Length!=3||lines[0]!="1")return false;
        using(var d=new Rfc2898DeriveBytes(password,Convert.FromBase64String(lines[1]),600000))return Equal(
            d.GetBytes(32),
            Convert.FromBase64String(lines[2])
        );
    }
    class Failures {
        public int count;
        public double lockedUntil;
    }
    // Returns null on success, otherwise a message for the unlock page.
    public static string CheckPassword(string root,string password) {
        var f=Read<Failures>(FailuresFile(root))??new Failures();
        double now=Now();
        if(f.lockedUntil>now)return "密码错误次数过多，请 "+Math.Ceiling((f.lockedUntil-now)/60000)+" 分钟后再试";
        if(!File.Exists(PasswordFile))return "未找到家长密码，请在这台电脑上重新运行一次安装";
        if(VerifyPassword(PasswordFile,password)){
            if(f.count>0)Atomic(FailuresFile(root),Json().Serialize(new Failures()));
            return null;
        }
        f.count++;
        if(f.count>=5){
            f.count=0;
            f.lockedUntil=now+5*60000;
        }
        Atomic(FailuresFile(root),Json().Serialize(f));
        return f.lockedUntil>now?"密码连续错误 5 次，已锁定 5 分钟":"家长密码不正确";
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]static extern bool FreeConsole();
    public static int Configure(string root) {
        FreeConsole(); // launched from a shortcut: show only the dialog, not a console window
        System.Windows.Forms.Application.EnableVisualStyles();
        var font=new System.Drawing.Font("Microsoft YaHei UI",10);
        using(var ask=new System.Windows.Forms.Form{
            Text="YouTube 每日时长 · 家长验证",
            ClientSize=new System.Drawing.Size(420,150),
            Font=font,
            StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen,
            FormBorderStyle=System.Windows.Forms.FormBorderStyle.FixedDialog,
            MaximizeBox=false,
            MinimizeBox=false,
            TopMost=true
        }) {
            var label=new System.Windows.Forms.Label{Left=18,Top=16,Width=384,Height=24,Text="请输入家长密码（与 Roblox 监控相同）"};
            var box=new System.Windows.Forms.TextBox{Left=18,Top=48,Width=384,UseSystemPasswordChar=true,MaxLength=256};
            var ok=new System.Windows.Forms.Button{Left=196,Top=100,Width=100,Text="确定"};
            var cancel=new System.Windows.Forms.Button{
                Left=302,
                Top=100,
                Width=100,
                Text="取消",
                DialogResult=System.Windows.Forms.DialogResult.Cancel
            };
            ok.Click+=delegate{
                ask.Cursor=System.Windows.Forms.Cursors.WaitCursor;
                string error=CheckPassword(root,box.Text);
                ask.Cursor=System.Windows.Forms.Cursors.Default;
                if(error!=null){
                    System.Windows.Forms.MessageBox.Show(ask,error,"家长验证");
                    box.SelectAll();
                    return;
                }
                ask.DialogResult=System.Windows.Forms.DialogResult.OK;
                ask.Close();
            };
            ask.Controls.AddRange(new System.Windows.Forms.Control[]{label,box,ok,cancel});
            ask.AcceptButton=ok;
            ask.CancelButton=cancel;
            if(ask.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return 1;
        }
        var s=LoadSettings(root);
        using(var f=new System.Windows.Forms.Form{
            Text="YouTube 每日时长（本机："+Environment.MachineName+"）",
            ClientSize=new System.Drawing.Size(460,300),
            Font=font,
            StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen,
            FormBorderStyle=System.Windows.Forms.FormBorderStyle.FixedDialog,
            MaximizeBox=false,
            MinimizeBox=false,
            TopMost=true
        }) {
            var enabled=new System.Windows.Forms.CheckBox{
                Left=18,
                Top=16,
                Width=420,
                Text="启用本机 YouTube 每日限额",
                Checked=s.enabled
            };
            var info=new System.Windows.Forms.Label{
                Left=18,
                Top=46,
                Width=424,
                Height=62,
                Text="限额按本机计算（两台电脑各自独立）。剩余 10 分钟和 2 分钟时提醒；用完后视频暂停，需家长密码才能追加时间。"
            };
            var l1=new System.Windows.Forms.Label{Left=18,Top=118,Width=200,Text="周一至周五（分钟）"};
            var weekday=new System.Windows.Forms.NumericUpDown{
                Left=240,
                Top=115,
                Width=110,
                Minimum=0,
                Maximum=1440,
                Increment=5,
                Value=Math.Max(0,Math.Min(1440,s.weekdayMinutes))
            };
            var l2=new System.Windows.Forms.Label{Left=18,Top=156,Width=200,Text="周六、周日（分钟）"};
            var weekend=new System.Windows.Forms.NumericUpDown{
                Left=240,
                Top=153,
                Width=110,
                Minimum=0,
                Maximum=1440,
                Increment=5,
                Value=Math.Max(0,Math.Min(1440,s.weekendMinutes))
            };
            var l3=new System.Windows.Forms.Label{Left=18,Top=194,Width=200,Text="今天额外增加（分钟）"};
            var extra=new System.Windows.Forms.NumericUpDown{
                Left=240,
                Top=191,
                Width=110,
                Minimum=0,
                Maximum=240,
                Increment=15,
                Value=0
            };
            var save=new System.Windows.Forms.Button{Left=236,Top=248,Width=100,Text="保存"};
            var cancel=new System.Windows.Forms.Button{
                Left=342,
                Top=248,
                Width=100,
                Text="取消",
                DialogResult=System.Windows.Forms.DialogResult.Cancel
            };
            save.Click+=delegate{
                SaveSettings(
                    root,
                    new LimitSettings{
                        enabled=enabled.Checked,
                        weekdayMinutes=(int)weekday.Value,
                        weekendMinutes=(int)weekend.Value
                    }
                );
                if(extra.Value>0)Grant(root,DateTime.Now.ToString("yyyy-MM-dd"),(int)extra.Value);
                f.DialogResult=System.Windows.Forms.DialogResult.OK;
                f.Close();
            };
            f.Controls.AddRange(new System.Windows.Forms.Control[]{
                enabled,
                info,
                l1,
                weekday,
                l2,
                weekend,
                l3,
                extra,
                save,
                cancel
            });
            f.AcceptButton=save;
            f.CancelButton=cancel;
            return f.ShowDialog()==System.Windows.Forms.DialogResult.OK?0:1;
        }
    }

    public static void Tests(string root) {
        Action<bool,string> check=(ok,label)=>{
            if(!ok)throw new Exception("Limit test failed: "+label);
        };
        var s=new LimitSettings{enabled=true,weekdayMinutes=60,weekendMinutes=90};
        DateTime friday=new DateTime(2026,10,2,15,0,0),saturday=new DateTime(2026,10,3,15,0,0);
        check(
            Compute(
                new LimitSettings(),
                0,
                999999999,
                friday
            ).state=="off"&&!Compute(new LimitSettings(),0,999999999,friday).blocked,
            "disabled never blocks"
        );
        check(
            Compute(s,0,0,friday).limitMs==3600000&&Compute(s,0,0,saturday).limitMs==5400000,
            "weekday/weekend allowance"
        );
        check(
            Compute(s,0,49*60000,friday).state=="ok"&&Compute(s,0,50*60000,friday).state=="warn",
            "warning at 10 minutes left"
        );
        check(Compute(s,0,3600000,friday).blocked&&Compute(s,0,3600000,friday).remainingMs==0,"blocked at limit");
        check(
            !Compute(s,15,3600000,friday).blocked&&Compute(s,15,3600000,friday).remainingMs==900000,
            "grant extends today"
        );
        Directory.CreateDirectory(root);
        Grant(root,"2026-10-01",30);
        Grant(root,"2026-10-02",15);
        Grant(root,"2026-10-02",15);
        var grants=LoadGrants(root);
        check(
            grants["2026-10-02"]==30&&!grants.ContainsKey("2026-10-01"),
            "grants accumulate per day and old days pruned"
        );
        string pw=Path.Combine(root,"password-test.txt");
        byte[] salt=new byte[32];
        new Random(1).NextBytes(salt);
        using(var d=new Rfc2898DeriveBytes("correct horse",salt,600000))File.WriteAllLines(
            pw,
            new[]{"1",Convert.ToBase64String(salt),Convert.ToBase64String(d.GetBytes(32))}
        );
        check(
            VerifyPassword(pw,"correct horse")&&!VerifyPassword(pw,"wrong")&&!VerifyPassword(pw,"")&&!VerifyPassword(
                Path.Combine(root,"missing.txt"),
                "correct horse"
            ),
            "parent password verification matches RobloxGuard format"
        );
        PasswordOverride=pw;
        try {
            for(int i=0;i<4;i++)check(CheckPassword(root,"wrong")=="家长密码不正确","wrong password reported");
            check(CheckPassword(root,"wrong").Contains("锁定"),"fifth failure locks");
            check(CheckPassword(root,"correct horse").Contains("过多"),"lockout applies to correct password too");
        } finally {
            PasswordOverride=null;
        }
    }
}
