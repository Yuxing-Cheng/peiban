using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class Session
{
    public string Id, Account, AccountSource, StartUtc, EndUtc, LastSeenUtc, Status, Computer;
    public int Pid;
    public double Seconds;
}
class Guard : Form
{
    static readonly string Base = AppDomain.CurrentDomain.BaseDirectory;
    // One parent password for the whole program, in %ProgramFiles%\FamilyUsageSync. Installs from
    // before 2.5 kept it in %ProgramFiles%\RobloxGuardV2; that copy is still read until setup moves it.
    internal static readonly string NewPasswordFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "FamilyUsageSync",
        "password.txt"
    );
    internal static readonly string OldPasswordFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "RobloxGuardV2",
        "password.txt"
    );
    internal static string PasswordFile {
        get {
            return File.Exists(NewPasswordFile) || !File.Exists(OldPasswordFile) ? NewPasswordFile : OldPasswordFile;
        }
    }
    static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RobloxGuardV2"
    );
    static readonly string State = Path.Combine(Data, "sessions.json");
    internal static string SessionsFile {
        get {
            return State;
        }
    }
    internal const string MutexName = "Local\\RobloxGuardV2";
    // Written when a parent exits the monitor with the password; FamilySync's agent then leaves it off.
    internal static readonly string StopMarker = Path.Combine(Data, "stopped-by-parent.txt");
    // Why a supervised monitor stopped: shown in the 陪伴时光 window instead of a dialog per restart.
    internal static readonly string ErrorFile = Path.Combine(Data, "monitor-error.txt");
    internal static bool PasswordReady {
        get {
            return File.Exists(PasswordFile);
        }
    }
    // The Roblox accounts a parent can pick from come from family.json (FamilySync.Family); with
    // none listed, the box takes any name.
    static object[] FamilyAccounts {
        get {
            return FamilySync.Family().accountOrder.Cast<object>().ToArray();
        }
    }
    readonly object sync = new object();
    List<Session> sessions = new List<Session>();
    Dictionary<int, Process> live = new Dictionary<int, Process>();
    System.Threading.Timer poll;
    NotifyIcon tray;
    int scanning, prompting;
    DateTime saved = DateTime.MinValue;
    DateTime lastWarning = DateTime.MinValue;
    // A new Roblox process while an approved one runs, or just after it ended, continues the
    // same play: Roblox restarts its player when it updates or moves between experiences.
    internal const double ContinueSeconds = 15;
    DateTime lastApprovedEnd = DateTime.MinValue;
    string lastApprovedAccount = "";
    internal static bool Continues(int approvedRunning, DateTime lastEnd, DateTime now)
    {
        return approvedRunning > 0 || (now - lastEnd).TotalSeconds <= ContinueSeconds;
    }
    // Roblox's tray mode (--launch-to-tray, started at logon and when a game window closes) is a
    // background copy of the player that can reopen Roblox. Close it quietly: no password, no session.
    internal static bool IsTrayMode(string command)
    {
        return command != null && command.IndexOf("--launch-to-tray", StringComparison.OrdinalIgnoreCase) >= 0;
    }
    int lastTrayPid;
    bool stopping;

    [STAThread]
    internal static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        bool supervised = args.Length == 1 && args[0] == "--supervised";
        try
        {
            if (args.Length == 1 && args[0] == "--setup") return Setup();
            if (args.Length == 2 && args[0] == "--test") return Tests(args[1]);
            if (args.Length == 1 && args[0] == "--report") {
                ShowSavedReport();
                return 0;
            }
            bool created;
            using (Mutex single = new Mutex(true, MutexName, out created))
            {
                if (!created) {
                    if (!supervised) MessageBox.Show("监控已经运行。请查看右下角的“陪伴时光”图标。", "陪伴时光 · Roblox 监控");
                    return 0;
                }
                try {
                    File.Delete(StopMarker);
                    File.Delete(ErrorFile);
                } catch { }
                if (!File.Exists(PasswordFile)) throw new Exception("尚未设置家长密码。请运行安装程序。");
                using (Guard guard = new Guard()) Application.Run(guard);
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length == 2 && args[0] == "--test") File.WriteAllText(args[1], "FAIL: " + ex);
            else if (args.Contains("--supervised")) {
                try {
                    File.WriteAllText(ErrorFile, DateTime.Now.ToString("M月d日 HH:mm") + " " + ex.Message, Encoding.UTF8);
                } catch { }
            }
            else MessageBox.Show(
                "监控未能继续运行，密码限制可能已停止。\n" + ex.Message,
                "陪伴时光 · Roblox 监控",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error
            );
            return 2;
        }
    }

    Guard()
    {
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Opacity = 0;
        Directory.CreateDirectory(Data);
        if (File.Exists(State)) sessions = new JavaScriptSerializer().Deserialize<List<Session>>(File.ReadAllText(State));
        string eventsFile=Path.Combine(Data,"events-by-computer.csv");
        string[] history=File.Exists(eventsFile)?File.ReadAllLines(eventsFile):new string[0];
        bool repaired=false;
        foreach(Session s in sessions)repaired=RepairLegacy(s,history)||repaired;
        if(repaired && File.Exists(State) && !File.Exists(State+".before-time-repair"))File.Copy(
            State,
            State+".before-time-repair"
        );
        foreach (Session s in sessions.Where(x => x.Status == "running")) s.Status = "interrupted_end_unknown";
        Save();
        ContextMenuStrip menu = new ContextMenuStrip();
        var open = menu.Items.Add("打开陪伴时光", null, delegate {
            OpenPanel();
        });
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("查看Roblox使用记录", null, delegate {
            lock (sync) {
                Save();
                OpenReport();
            }
        });
        menu.Items.Add("查看 YouTube 使用记录", null, delegate {
            if(TryFamilyReport())return;
            string chrome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Google\\Chrome\\Application\\chrome.exe"
            );
            try {
                Process.Start(chrome, "chrome-extension://"+FamilySync.ExtensionIds[0]+"/report.html");
            }
            catch (Exception ex) {
                MessageBox.Show("请先在 Chrome 中加载“陪伴时光”扩展。\n" + ex.Message, "陪伴时光");
            }
        });
        menu.Items.Add("退出监控（家长密码）", null, delegate {
            if (Authenticate(false) == null) return;
            try {
                File.WriteAllText(StopMarker, DateTime.UtcNow.ToString("o"));
            } catch { }
            Close();
        });
        tray = new NotifyIcon {
            Icon = FamilySync.AppIcon(SystemInformation.SmallIconSize.Width),
            Text = "陪伴时光",
            Visible = true,
            ContextMenuStrip = menu
        };
        // A left click opens the 陪伴时光 window (the same as the desktop icon); the right-click
        // menu keeps the reports and stopping the monitor.
        tray.MouseClick += (s, e) => {
            if (e.Button == MouseButtons.Left) OpenPanel();
        };
        Shown += delegate {
            Hide();
            Event("monitor_started", "", "");
            poll = new System.Threading.Timer(Scan, null, 0, 300);
        };
        FormClosing += delegate {
            stopping = true;
            if (poll != null) poll.Dispose();
            lock (sync)
            {
                foreach (Session s in sessions.Where(x => x.Status == "running")) s.Status = "monitor_stopped_end_unknown";
                Save();
                Event("monitor_stopped", "", "");
                foreach (Process p in live.Values) p.Dispose();
                live.Clear();
            }
            tray.Visible = false;
            tray.Dispose();
        };
    }

    void Scan(object unused)
    {
        if (stopping || Interlocked.Exchange(ref scanning, 1) != 0) return;
        try
        {
            lock (sync)
            {
                foreach (int id in live.Keys.ToArray())
                {
                    Process p = live[id];
                    Session s = sessions.Last(x => x.Pid == id && x.Status == "running");
                    if (p.HasExited)
                    {
                        DateTime end;
                        try {
                            end = p.ExitTime.ToUniversalTime();
                        } catch {
                            end = DateTime.MinValue;
                        }
                        FinishSession(s,end,DateTime.UtcNow);
                        Event("session_ended", s.Id, "");
                        lastApprovedEnd = DateTime.UtcNow;
                        lastApprovedAccount = s.Account ?? "";
                        p.Dispose();
                        live.Remove(id);
                        Save();
                    }
                    else {
                        s.LastSeenUtc = DateTime.UtcNow.ToString("o");
                        s.Seconds = Math.Max(
                            0,
                            (DateTime.UtcNow - DateTime.Parse(s.StartUtc).ToUniversalTime()).TotalSeconds
                        );
                    }
                }
                foreach (Process p in Process.GetProcessesByName("RobloxPlayerBeta"))
                {
                    using (p)
                    {
                        if (p.SessionId != Process.GetCurrentProcess().SessionId || live.ContainsKey(p.Id)) continue;
                        string exe = null, command = null;
                        try {
                            exe = p.MainModule.FileName;
                        } catch { }
                        // Read launch arguments only in memory. Never save Roblox tickets or tokens.
                        try
                        {
                            using (ManagementObject mo = new ManagementObject("Win32_Process.Handle='" + p.Id + "'"))
                            {
                                mo.Get();
                                command = mo["CommandLine"] as string;
                            }
                        } catch { }
                        if (IsTrayMode(command))
                        {
                            try {
                                p.Kill();
                            } catch { }
                            if (p.Id != lastTrayPid)
                            {
                                lastTrayPid = p.Id;
                                Event("tray_closed", "", "");
                            }
                            continue;
                        }
                        if (Continues(live.Count, lastApprovedEnd, DateTime.UtcNow) && Adopt(
                            p.Id,
                            live.Count > 0 ? (sessions.LastOrDefault(x => x.Status == "running" && live.ContainsKey(x.Pid)) ?? new Session()).Account ?? "" : lastApprovedAccount
                        )) continue;
                        if (!TryBlock(delegate {
                            p.Kill();
                            p.WaitForExit(2000);
                            }, delegate(Exception ex) {
                                if (!Exited(p)) Warn(
                                    "block_failed",
                                    ex,
                                    "暂时无法关闭未授权的 Roblox，监控仍在重试。请退出该游戏，并确认未以管理员身份运行。"
                                );
                        })) continue;
                        Event("launch_blocked", "", "");
                        if (exe != null && Interlocked.CompareExchange(ref prompting, 1, 0) == 0)
                        {
                            string launchExe = exe, launchCommand = String.IsNullOrWhiteSpace(command) ? Quote(exe) : command;
                            BeginInvoke((Action)(() => {
                                try
                                {
                                    string account = Authenticate(true);
                                    if (account == null) {
                                        lock (sync) Event("launch_cancelled", "", "");
                                        return;
                                    }
                                    lock (sync) StartApproved(launchExe, launchCommand, account);
                                }
                                catch (Exception ex) {
                                    MessageBox.Show("本次启动未完成：\n" + ex.Message, "陪伴时光 · Roblox 监控");
                                }
                                finally {
                                    Interlocked.Exchange(ref prompting, 0);
                                }
                            }));
                        }
                    }
                }
                if ((DateTime.UtcNow - saved).TotalSeconds >= 5) Save();
            }
        }
        catch (Exception ex)
        {
            Warn("scan_failed", ex, "监控遇到临时错误，正在重试。请检查使用记录；如提示持续出现，请联系家长。");
        }
        finally {
            Interlocked.Exchange(ref scanning, 0);
        }
    }

    static bool Exited(Process p)
    {
        try {
            return p.HasExited;
        } catch {
            return false;
        }
    }

    static bool TryBlock(Action block, Action<Exception> failed)
    {
        try {
            block();
            return true;
        }
        catch (InvalidOperationException) {
            return false;
        } // Process already exited.
        catch (Exception ex) {
            failed(ex);
            return false;
        }
    }

    static DateTime Utc(string text) {
        DateTime value;
        return DateTime.TryParse(text,out value)?value.ToUniversalTime():DateTime.MinValue;
    }
    static void FinishSession(Session s,DateTime reported,DateTime now)
    {
        DateTime start=Utc(s.StartUtc),last=Utc(s.LastSeenUtc);
        bool valid=reported>=start && reported>=last && reported<=now.AddSeconds(2);
        DateTime end=valid?reported:(last>=start && last<=now?last:start);
        // Never replace a previously confirmed duration with an invalid exit timestamp.
        s.Seconds=Math.Max(s.Seconds,Math.Max(0,(end-start).TotalSeconds));
        s.LastSeenUtc=end.ToString("o");
        s.EndUtc=valid?end.ToString("o"):null;
        s.Status=valid?"ended":"ended_last_confirmed";
    }
    static bool RepairLegacy(Session s,IEnumerable<string> events)
    {
        DateTime start=Utc(s.StartUtc),end=Utc(s.EndUtc);
        if(start==DateTime.MinValue || String.IsNullOrEmpty(s.EndUtc) || end>=start)return false;
        foreach(string line in events) {
            string[] fields=line.Split(',');
            if(fields.Length>=3 && fields[1]=="session_ended" && fields[2]==s.Id) {
                DateTime exit=Utc(fields[0]);
                if(exit<start || exit>DateTime.UtcNow.AddMinutes(1))continue;
                s.EndUtc=exit.ToString("o");
                s.LastSeenUtc=s.EndUtc;
                s.Seconds=(exit-start).TotalSeconds;
                s.Status="recovered_from_event";
                return true;
            }
        }
        DateTime last=Utc(s.LastSeenUtc);
        s.EndUtc=null;
        if(last>=start){
            s.Seconds=Math.Max(s.Seconds,(last-start).TotalSeconds);
            s.Status="ended_last_confirmed";
        }
        else{
            s.LastSeenUtc=null;
            s.Status="timing_invalid";
        }
        return true;
    }

    void Warn(string kind, Exception error, string message)
    {
        if ((DateTime.UtcNow-lastWarning).TotalSeconds < 30) return;
        lastWarning=DateTime.UtcNow;
        // Record error type/code only: launch arguments can contain login tickets.
        try {
            Event(kind+"_"+error.GetType().Name+"_"+error.HResult.ToString("X8"), "", "");
        } catch { }
        try {
            BeginInvoke((Action)(() => {
                if(!stopping && tray!=null)tray.ShowBalloonTip(8000,"陪伴时光",message,ToolTipIcon.Warning);
            }));
        } catch { }
    }

    // Records a Roblox process that continues an approved game, like StartApproved but already running.
    bool Adopt(int pid, string account)
    {
        Process p = null;
        try
        {
            p = Process.GetProcessById(pid);
            IntPtr retained = p.Handle;
            DateTime start = p.StartTime.ToUniversalTime();
            var s = new Session {
                Id = Guid.NewGuid().ToString("N"),
                Computer = Environment.MachineName,
                Pid = p.Id,
                Account = account,
                AccountSource = "parent_entered_not_verified",
                StartUtc = start.ToString("o"),
                LastSeenUtc = start.ToString("o"),
                EndUtc = "",
                Seconds = 0,
                Status = "running"
            };
            sessions.Add(s);
            live.Add(p.Id, p);
            Event("launch_continued", s.Id, account);
            Event("session_started", s.Id, account);
            Save();
            return true;
        }
        catch
        {
            if (p != null) p.Dispose();
            return false;
        }
    }

    void StartApproved(string exe, string command, string account)
    {
        if (!String.Equals(
            Path.GetFileName(exe),
            "RobloxPlayerBeta.exe",
            StringComparison.OrdinalIgnoreCase
        )) throw new Exception("启动目标不是 Roblox Player。");
        Event("password_approved", "", account);
        PI pi = CreateSuspended(exe, command);
        Process p = null;
        Session s = null;
        try
        {
            p = Process.GetProcessById((int)pi.pid);
            // Retain a process handle so ExitTime remains available after exit.
            IntPtr retained = p.Handle;
            DateTime start = p.StartTime.ToUniversalTime();
            s = new Session {
                Id = Guid.NewGuid().ToString("N"),
                Computer = Environment.MachineName,
                Pid = p.Id,
                Account = account,
                AccountSource = "parent_entered_not_verified",
                StartUtc = start.ToString("o"),
                LastSeenUtc = start.ToString("o"),
                EndUtc = "",
                Seconds = 0,
                Status = "running"
            };
            sessions.Add(s);
            live.Add(p.Id, p);
            Save();
            if (ResumeThread(pi.thread) == UInt32.MaxValue) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Event("session_started", s.Id, account);
        }
        catch
        {
            TerminateProcess(pi.process, 1);
            if (p != null) {
                live.Remove(p.Id);
                p.Dispose();
            }
            if (s != null) {
                s.Status = "launch_failed";
                s.EndUtc = DateTime.UtcNow.ToString("o");
                Save();
            }
            throw;
        }
        finally {
            CloseHandle(pi.thread);
            CloseHandle(pi.process);
        }
    }

    string Authenticate(bool needAccount)
    {
        using (Form f = Dialog(needAccount ? "启动 Roblox — 家长许可" : "退出监控", needAccount ? 330 : 260))
        {
            f.Controls.Add(new Label {
                Left=22,
                Top=18,
                Width=450,
                Height=45,
                Text=needAccount ? "输入家长密码后重新启动 Roblox。\n选择本次使用的账号。" : "退出后将停止密码限制和使用记录。请输入家长密码。"
            });
            TextBox password = new TextBox { Left=22, Top=85, Width=440, UseSystemPasswordChar=true, MaxLength=256 };
            // Without preset accounts (release builds) the parent types the Roblox username.
            ComboBox account = new ComboBox {
                Left=22,
                Top=157,
                Width=440,
                DropDownStyle=FamilyAccounts.Length > 0 ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown
            };
            account.Items.AddRange(FamilyAccounts);
            account.SelectedIndex=-1;
            Label status = new Label { Left=22, Top=needAccount ? 200 : 128, Width=440, Height=42 };
            Button yes = new Button {
                Left=228,
                Top=needAccount ? 270 : 200,
                Width=115,
                Text=needAccount ? "授权并启动" : "退出监控"
            };
            Button no = new Button { Left=352, Top=yes.Top, Width=110, Text="取消", DialogResult=DialogResult.Cancel };
            f.Controls.Add(new Label { Left=22, Top=62, Width=440, Text="家长密码" });
            f.Controls.AddRange(new Control[] {password, status, yes, no});
            if (needAccount)
            {
                f.Controls.Add(new Label { Left=22, Top=132, Width=440, Text="Roblox 用户名（不是显示昵称）" });
                f.Controls.Add(account);
            }
            string approved = null;
            int failures = 0;
            yes.Click += async delegate {
                if (needAccount && !Regex.IsMatch(account.Text.Trim(), "^[A-Za-z0-9_]{3,20}$")) {
                    status.Text="请选择本次使用的 Roblox 用户名。";
                    return;
                }
                yes.Enabled=false;
                string candidate=password.Text;
                password.Clear();
                try
                {
                    bool ok = await Task.Run(() => Verify(candidate));
                    candidate=null;
                    if (f.IsDisposed) return;
                    if (ok) {
                        approved=needAccount ? account.Text.Trim() : "parent";
                        f.DialogResult=DialogResult.OK;
                        f.Close();
                        return;
                    }
                    lock(sync) Event("wrong_password", "", "");
                    failures++;
                    status.Text="密码错误，请稍候再试。";
                    await Task.Delay(Math.Min(30, 1 << Math.Min(5, failures))*1000);
                    if (!f.IsDisposed) {
                        status.Text="请重新输入密码。";
                        yes.Enabled=true;
                    }
                }
                catch(Exception ex) {
                    if (!f.IsDisposed) {
                        MessageBox.Show(ex.Message);
                        f.Close();
                    }
                }
            };
            f.AcceptButton=yes;
            f.CancelButton=no;
            f.ShowDialog();
            return approved;
        }
    }

    static Form Dialog(string text, int height) {
        return new Form {
            Text=text,
            Icon=FamilySync.AppIcon(0),
            ClientSize=new Size(485,height),
            Font=new Font("Microsoft YaHei UI",10),
            StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,
            MinimizeBox=false,
            TopMost=true
        };
    }
    static byte[] Hash(string password, byte[] salt) {
        using(var d=new Rfc2898DeriveBytes(password,salt,600000)) return d.GetBytes(32);
    }
    static bool Equal(byte[] a, byte[] b) {
        int diff=a.Length^b.Length;
        for(int i=0;i<Math.Min(a.Length,b.Length);i++) diff|=a[i]^b[i];
        return diff==0;
    }
    static bool Verify(string password) {
        string[] lines=File.ReadAllLines(PasswordFile);
        if(lines.Length!=3 || lines[0]!="1") throw new Exception("密码配置损坏，请重新安装。");
        return Equal(Hash(password,Convert.FromBase64String(lines[1])),Convert.FromBase64String(lines[2]));
    }
    static int Setup()
    {
        if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) throw new Exception("请通过安装程序设置密码。");
        using(Form f=Dialog("设置家长密码",260))
        {
            f.Controls.Add(new Label {
                Left=22,
                Top=20,
                Width=440,
                Height=42,
                Text="设置至少 10 位的家长密码，并再次输入确认。\n不要使用 Roblox 登录密码。"
            });
            TextBox a=new TextBox {Left=22,Top=80,Width=440,UseSystemPasswordChar=true,MaxLength=256};
            TextBox b=new TextBox {Left=22,Top=123,Width=440,UseSystemPasswordChar=true,MaxLength=256};
            Button save=new Button {Left=240,Top=193,Width=105,Text="保存"};
            Button cancel=new Button {Left=355,Top=193,Width=105,Text="取消",DialogResult=DialogResult.Cancel};
            save.Click+=delegate {
                if(a.Text.Length<10 || a.Text!=b.Text) {
                    MessageBox.Show("密码至少 10 位，且两次输入必须相同。");
                    return;
                }
                byte[] salt=new byte[32];
                using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(salt);
                Atomic(
                    PasswordFile,
                    String.Join(
                        "\r\n",
                        new[]{"1",Convert.ToBase64String(salt),Convert.ToBase64String(Hash(a.Text,salt))}
                    )
                );
                f.DialogResult=DialogResult.OK;
                f.Close();
            };
            f.Controls.AddRange(new Control[]{a,b,save,cancel});
            f.AcceptButton=save;
            f.CancelButton=cancel;
            return f.ShowDialog()==DialogResult.OK ? 0 : 1;
        }
    }

    void Event(string kind,string session,string account)
    {
        string path=Path.Combine(Data,"events-by-computer.csv");
        if(!File.Exists(path)) File.WriteAllText(
            path,
            "utc_time,event,session_id,account,computer\r\n",
            new UTF8Encoding(true)
        );
        File.AppendAllText(
            path,
            DateTime.UtcNow.ToString("o")+","+kind+","+session+","+Csv(account)+","+Csv(Environment.MachineName)+"\r\n",
            Encoding.UTF8
        );
    }
    static string Csv(string x) {
        return "\""+(x??"").Replace("\"","\"\"")+"\"";
    }
    static void Atomic(string path,string text)
    {
        string temp=path+".tmp";
        File.WriteAllText(temp,text,new UTF8Encoding(true));
        if(File.Exists(path)) File.Replace(temp,path,null);
        else File.Move(temp,path);
    }
    void Save()
    {
        Atomic(State,new JavaScriptSerializer().Serialize(sessions));
        StringBuilder csv=new StringBuilder("session_id,account,account_source,start_local,end_local,start_utc,end_utc,duration_seconds,status,last_seen_utc,computer\r\n");
        foreach(Session s in sessions) csv.AppendLine(String.Join(
            ",",
            new[]{
                Csv(s.Id),
                Csv(s.Account),
                Csv(s.AccountSource),
                Csv(Local(s.StartUtc)),
                Csv(Local(s.EndUtc)),
                Csv(s.StartUtc),
                Csv(s.EndUtc),
                s.Seconds.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture),
                Csv(s.Status),
                Csv(s.LastSeenUtc),
                Csv(s.Computer??"旧记录（电脑未标记）")
            }
        ));
        Atomic(Path.Combine(Data,"sessions.csv"),csv.ToString());
        saved=DateTime.UtcNow;
    }
    static string Local(string utc) {
        return String.IsNullOrEmpty(utc) ? "—" : DateTime.Parse(utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
    }
    static string Html(string x) {
        return System.Net.WebUtility.HtmlEncode(x??"");
    }
    static void ShowSavedReport()
    {
        if(TryFamilyReport())return;
        Directory.CreateDirectory(Data);
        List<Session> list=File.Exists(State) ? new JavaScriptSerializer().Deserialize<List<Session>>(File.ReadAllText(State)) : new List<Session>();
        WriteReport(list);
        OpenReport();
    }
    static void OpenPanel() {
        try {
            Process.Start(new ProcessStartInfo(
                Process.GetCurrentProcess().MainModule.FileName,
                "--panel"
                ) { UseShellExecute = false });
        } catch { }
    }
    static void OpenReport() {
        ShowReportFile();
    }
    static void ShowReportFile()
    {
        if(TryFamilyReport())return;
        List<Session> list=File.Exists(State) ? new JavaScriptSerializer().Deserialize<List<Session>>(File.ReadAllText(State)) : new List<Session>();
        WriteReport(list);
        Process.Start(new ProcessStartInfo(Path.Combine(Data,"使用记录.html")){UseShellExecute=true});
    }
    static bool TryFamilyReport()
    {
        string exe=Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "FamilyUsageSync",
            "FamilySync.exe"
        );
        if(!File.Exists(exe))return false;
        Process.Start(new ProcessStartInfo(exe,"--report"){UseShellExecute=false,CreateNoWindow=true});
        return true;
    }
    static void WriteReport(List<Session> list)
    {
        StringBuilder h=new StringBuilder("<!doctype html><meta charset='utf-8'><title>Roblox 使用记录</title><style>body{font:16px 'Segoe UI','Microsoft YaHei',sans-serif;background:#f3f6fa;color:#172b45;margin:40px}h1{font-size:28px}p{line-height:1.7}table{border-collapse:collapse;width:100%;background:white}th,td{text-align:left;padding:13px;border-bottom:1px solid #dce3ec}th{background:#dfebf5}small{color:#52647a}.notice{background:#fff4ce;padding:16px;border-radius:8px}</style><h1>Roblox 使用记录</h1>");
        h.Append("<p>报告生成时间："+Html(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"))+"。这是静态快照；重新打开“查看使用记录”可更新。</p><p class='notice'>时间表示 Roblox 进程运行时长，包含首页与挂机，不等于实际游戏操作时间。用户名由家长填写，未核验；游戏内切换账号不会自动识别。结束未知的记录只显示最后确认的时长。</p><table><tr><th>电脑</th><th>账号</th><th>开始时间</th><th>退出时间</th><th>时长</th><th>状态</th></tr>");
        foreach(Session s in list.OrderByDescending(x=>x.StartUtc))
        {
            string status=s.Status=="ended" ? "已退出" : s.Status=="running" ? "运行中或尚未确认结束" : s.Status=="launch_failed" ? "启动失败" : "记录中断，退出时间未知";
            if(s.Status=="timing_invalid")status="时间异常，待日志恢复";
            if(s.Status=="recovered_from_event")status="按退出事件日志恢复（近似）";
            if(s.Status=="ended_last_confirmed")status="已结束，仅计最后确认时长";
            h.Append("<tr><td>"+Html(s.Computer??"旧记录（电脑未标记）")+"</td><td>"+Html(s.Account)+"<br><small>未自动核验</small></td><td>"+Html(Local(s.StartUtc))+"</td><td>"+Html(Local(s.EndUtc??s.LastSeenUtc))+"</td><td>"+(s.Status=="timing_invalid"?"未知":Html(TimeSpan.FromSeconds(s.Seconds).ToString(@"hh\:mm\:ss")))+"</td><td>"+status+"</td></tr>");
        }
        h.Append("</table><p>共 "+list.Count+" 个 session。并行 session 的时长可能重叠。日期时间使用本机时区，CSV 同时保留 UTC。</p><p>完整表格：sessions.csv；授权、拦截和密码错误：events-by-computer.csv；旧日志保留在 events.csv。关闭监控或 Windows 异常退出可能导致记录不完整。旧版记录保留在 RobloxGate 文件夹。</p>");
        Atomic(Path.Combine(Data,"使用记录.html"),h.ToString());
    }

    // Standard Windows launch, suspended only long enough to register the approved PID.
    // NO debugger flags, IFEO changes, code injection, or game-memory inspection.
    static PI CreateSuspended(string exe,string command)
    {
        SI si=new SI();
        si.cb=Marshal.SizeOf(si);
        PI pi;
        if(!CreateProcess(
            exe,
            new StringBuilder(command),
            IntPtr.Zero,
            IntPtr.Zero,
            false,
            4,
            IntPtr.Zero,
            Path.GetDirectoryName(exe),
            ref si,
            out pi
        )) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return pi;
    }
    static string Quote(string s) {
        return "\""+s+"\"";
    }
    static int Tests(string report)
    {
        var t0=new DateTime(2026,12,2,12,49,56,DateTimeKind.Utc);
        if(!IsTrayMode("RobloxPlayerBeta.exe --launch-to-tray") || IsTrayMode(null) || IsTrayMode("RobloxPlayerBeta.exe roblox-player:1+launchmode:play"))throw new Exception("Tray mode detection wrong");
        if(!Continues(1,DateTime.MinValue,t0) || !Continues(
            0,
            t0.AddSeconds(-6),
            t0
            ) || Continues(
                0,
                t0.AddSeconds(-16),
                t0
            ) || Continues(0,DateTime.MinValue,t0))throw new Exception("Continuation rule wrong");
        var timing=new Session{
            Id="test",
            StartUtc="2026-09-20T19:00:00Z",
            LastSeenUtc="2026-09-20T19:30:00Z",
            Seconds=1800
        };
        FinishSession(
            timing,
            new DateTime(1601,1,1,0,0,0,DateTimeKind.Utc),
            new DateTime(2026,9,20,19,30,1,DateTimeKind.Utc)
        );
        if(timing.Seconds!=1800 || timing.EndUtc!=null || timing.Status!="ended_last_confirmed")throw new Exception("Invalid exit lost confirmed duration");
        timing.EndUtc="1601-01-01T00:00:00Z";
        timing.LastSeenUtc=timing.EndUtc;
        timing.Seconds=0;
        if(!RepairLegacy(
            timing,
            new[]{"2026-09-20T19:30:02Z,session_ended,test,,PC"}
            )
                || timing.Seconds!=1802
                || timing.Status!="recovered_from_event")throw new Exception("Event-log recovery failed");
        timing.EndUtc="1601-01-01T00:00:00Z";
        timing.LastSeenUtc=timing.EndUtc;
        timing.Seconds=0;
        RepairLegacy(timing,new string[0]);
        if(timing.Status!="timing_invalid" || timing.EndUtc!=null)throw new Exception("Unknown time misrepresented");
        int errors=0;
        if(TryBlock(delegate {
            throw new System.ComponentModel.Win32Exception(5);
            },delegate(Exception e){
                errors++;
            }) || errors!=1)throw new Exception("Block failure not contained.");
        if(TryBlock(delegate {
            throw new InvalidOperationException();
            },delegate(Exception e){
                errors++;
            }) || errors!=1)throw new Exception("Exited process not ignored.");
        if(!TryBlock(delegate {},delegate(Exception e){
            errors++;
        }))throw new Exception("Monitoring cannot continue after failure.");
        string probe=Path.Combine(Base,"Probe.exe"), result=report+".probe";
        PI pi=CreateSuspended(probe,Quote(probe)+" "+Quote(result));
        try
        {
            Thread.Sleep(200);
            if(File.Exists(result)) throw new Exception("Probe ran before resume.");
            if(ResumeThread(pi.thread)==UInt32.MaxValue) throw new Exception("Resume failed.");
            if(WaitForSingleObject(pi.process,10000)!=0) {
                TerminateProcess(pi.process,1);
                throw new Exception("Probe timed out.");
            }
            if(File.ReadAllText(result)!="normal-no-debugger") throw new Exception("Probe detected debugger or failed.");
            File.Delete(result);
            byte[] salt=new byte[32];
            if(!Equal(
                Hash("good password",salt),
                Hash("good password",salt)
                ) || Equal(
                    Hash("good password",salt),
                    Hash("bad password",salt)
            )) throw new Exception("Password verification failed.");
            Session test=new Session {
                Id="test",
                Account="parent_entered",
                AccountSource="parent_entered_not_verified",
                StartUtc="2026-09-20T00:00:00Z",
                EndUtc="2026-09-20T00:01:30Z",
                LastSeenUtc="2026-09-20T00:01:30Z",
                Seconds=90,
                Status="ended"
            };
            var json=new JavaScriptSerializer();
            if(json.Deserialize<Session>(json.Serialize(test)).Seconds!=90) throw new Exception("Session persistence failed.");
            File.WriteAllText(
                report,
                "PASS: Roblox restarting itself during an approved game continues it (15 s), its tray mode is closed without a password, invalid exit preserves confirmed duration, event-log recovery, missing evidence marked unknown, access-denied containment, exited-process race, successful retry, standard suspended launch, no debugger, resume, exit, password derivation, serialization.\r\nLive Roblox integration still needs interactive testing.\r\n"
            );
        }
        finally {
            CloseHandle(pi.thread);
            CloseHandle(pi.process);
        }
        return 0;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct SI {
        public int cb;
        public string reserved,desktop,title;
        public int x,y,xsize,ysize,xc,yc,fill,flags;
        public short show,reserved2;
        public IntPtr reserved3,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct PI {
        public IntPtr process,thread;
        public uint pid,tid;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(
        string app,
        StringBuilder command,
        IntPtr pa,
        IntPtr ta,
        bool inherit,
        uint flags,
        IntPtr env,
        string cwd,
        ref SI si,
        out PI pi
    );
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle,uint code);
}
