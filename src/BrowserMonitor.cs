using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Web.Script.Serialization;

class BrowserVideo {
    public string key,title;
    public double firstSeen,lastSeen;
}
class BrowserSession {
    public string id,deviceId,deviceName,browser,context,status,mode,endReason;
    public double start,last,ms;
    public double? end;
    public List<BrowserVideo> videos=new List<BrowserVideo>();
}
class BrowserState {
    public List<BrowserSession> sessions=new List<BrowserSession>();
    public Dictionary<string,double> daily=new Dictionary<string,double>();
    public BrowserSession active;
}
// Written every few seconds: what changed since the last full write of BrowserState.
class ActiveFile {
    public double at;
    public Dictionary<string,double> daily;
    public BrowserSession active;
    public List<BrowserSession> pending;
}
class BrowserObservation {
    public bool youtube;
    public string browser,context,title,video,status,mode;
    public double at;
    public List<BrowserVideo> extra;
}
class ExtensionObservation {
    public string windowTitle;
    public long hwnd;
    public BrowserObservation observation;
}
static class BrowserMonitor {
    static readonly object ObserveLock=new object();
    static BrowserObservation latest;
    static string root,device;
    static BrowserState state;
    static ExtensionObservation fallbackCache;
    // The address-bar read walks the browser's UI Automation tree (~40 ms). The recorder asks
    // twice a second, so reuse the answer while the same window keeps the same title.
    static ChromeRead chromeCache;
    internal class ChromeRead {
        public long hwnd;
        public string title,address;
        public double at;
    }
    internal const double ChromeReadMs=5000;
    internal static bool ReuseChromeRead(ChromeRead c,long hwnd,string title,double at){
        return c!=null&&c.hwnd==hwnd&&c.title==title&&at>=c.at&&at-c.at<ChromeReadMs;
    }
    static JavaScriptSerializer Json(){
        return new JavaScriptSerializer{MaxJsonLength=32*1024*1024};
    }
    static double Now(){
        return (DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds;
    }
    static DateTime Local(double ms){
        return new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
    }
    static void Atomic(string file,string text){
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,text,new UTF8Encoding(false));
            for(int attempt=0;;attempt++){
                try{
                    if(File.Exists(file))File.Replace(temp,file,null);
                    else File.Move(temp,file);
                    break;
                }catch(IOException){
                    if(attempt>=7)throw;
                    Thread.Sleep(50);
                }
            }
        }finally{
            try{
                if(File.Exists(temp))File.Delete(temp);
            }catch(IOException){}
        }
    }
    static string ReadState(string file){
        for(int attempt=0;;attempt++){
            try{
                return File.ReadAllText(file);
            }catch(IOException){
                if(attempt>=19)throw;
                Thread.Sleep(100);
            }
        }
    }
    public static void Start(string directory,string id) {
        root=directory;
        device=id;
        var thread=new Thread(Run){IsBackground=true,Name="Browser usage recorder"};
        thread.Start();
    }
    static void Run() {
        try {
            string stateFile=Path.Combine(root,"desktop-browser-state.json");
            state=File.Exists(stateFile)?Json().Deserialize<BrowserState>(ReadState(stateFile)):new BrowserState();
            MergeActive(state,ReadActive(root));
            if(state.active!=null)Close(state,state.active.last,"interrupted");
            // One-time transition: freeze known extension history, then reject newer
            // extension snapshots. This avoids counting the same foreground time twice.
            using(var mutex=new Mutex(false,"Local\\FamilyUsageYouTubeSource")) {
                bool held=false;
                try {
                    try{
                        held=mutex.WaitOne(10000);
                    }catch(AbandonedMutexException){
                        held=true;
                    }
                    if(!held)throw new IOException("Source switch busy");
                    string marker=Path.Combine(root,"desktop-browser-mode.json");
                    if(!File.Exists(marker)) {
                        string history=Path.Combine(root,"youtube-history");
                        Directory.CreateDirectory(history);
                        string old=Path.Combine(root,"youtube");
                        if(Directory.Exists(old))foreach(string file in Directory.GetFiles(old,"*.json"))File.Copy(
                            file,
                            Path.Combine(history,Path.GetFileName(file)),
                            true
                        );
                        Atomic(marker,Json().Serialize(new{enabledAt=Now(),mode="desktop_foreground"}));
                    }
                }finally{
                    if(held)mutex.ReleaseMutex();
                }
            }
            var probe=new Thread(ProbeLoop){IsBackground=true,Name="Browser accessibility reader"};
            probe.SetApartmentState(ApartmentState.MTA);
            probe.Start();
            double saved=0,full=-1;
            string archivedDay=null;
            while(true) {
                string day=DateTime.Now.ToString("yyyy-MM-dd");
                if(day!=archivedDay){
                    archivedDay=day;
                    try{
                        // Moved sessions leave the full files, so rewrite them now; until that
                        // succeeds the small file carries every session (persisted=0).
                        if(Archive(root,state,DateTime.Today)>0){
                            persisted=0;
                            full=-1;
                        }
                    }catch(Exception){}
                }
                BrowserObservation observation;
                lock(ObserveLock){
                    observation=latest;
                }
                double now=Now();
                if(observation==null || now-observation.at>5000) {
                    if(state.active!=null)Close(state,state.active.last,"interrupted");
                    observation=new BrowserObservation{at=now,status="地址检测暂不可用，当前时段未计入"};
                }else if(state.active==null || observation.at>state.active.last)Advance(
                    state,
                    observation,
                    device,
                    Environment.MachineName
                );
                if(now-saved>=3000 || now<saved){
                    try{
                        bool durable=full<0||now<full||(state.sessions.Count>persisted&&now-full>=FullSaveMs);
                        Save(observation,durable);
                        if(durable)full=now;
                    }catch(IOException ex){
                        try{
                            Atomic(
                                Path.Combine(root,"browser-status.json"),
                                Json().Serialize(new{ok=false,at=now,message="记录可能不完整：记录文件暂被占用，正在自动重试；"+ex.Message})
                            );
                        }catch(IOException){}
                    }
                    saved=now;
                }
                Thread.Sleep(500);
            }
        }catch(Exception ex){
            try{
                Atomic(
                    Path.Combine(root,"browser-status.json"),
                    Json().Serialize(new{ok=false,at=Now(),message="浏览器监控已停止："+ex.Message})
                );
            }catch{}
        }
    }
    static string lastStatus;
    static double statusSince;
    // Track how long the current status has persisted so one-off warnings are not reported.
    internal static double StatusSince(string message,double at){
        if(message!=lastStatus||statusSince>at){
            lastStatus=message;
            statusSince=at;
        }
        return statusSince;
    }
    // Finished sessions only change when a session ends, so the two large files (all history)
    // are rewritten then, at most every 30 s. Every 3 s a small file records the running
    // session, sessions finished since the last full write and the daily totals, so a crash
    // loses no more than before.
    const double FullSaveMs=30000;
    static int persisted;
    static void Save(BrowserObservation observation,bool durable) {
        if(durable){
            WriteFull(root,state,device);
            persisted=state.sessions.Count;
        }
        WriteActive(root,state,persisted);
        double today;
        state.daily.TryGetValue(DateTime.Now.ToString("yyyy-MM-dd"),out today);
        try{
            UsageLimit.Publish(root,today);
        }catch(IOException){}
        Atomic(
            Path.Combine(root,"browser-status.json"),
            Json().Serialize(new{
                ok=true,
                version=FamilySync.AppVersion,
                at=observation.at,
                since=StatusSince(observation.status,observation.at),
                message=observation.status,
                browser=observation.browser,
                recording=observation.youtube
            })
        );
    }
    // Sessions that ended before the report window (FamilySync.ReportDays) move to monthly
    // youtube-archive-YYYY-MM.json files in the same private folder: kept, not deleted, and no
    // longer rewritten or synced. Archive files are merged by session id, so a retry after a
    // crash never duplicates. Sessions inside the window are first copied back from recent
    // archive files, so a clock that was wrong (e.g. jumped ahead) heals once it is corrected;
    // they stay in the archive file too, which is harmless since merges go by id.
    // Returns how many sessions moved either way.
    internal static int Archive(string dir,BrowserState s,DateTime today){
        double cutoff=(today.AddDays(1-FamilySync.ReportDays).ToUniversalTime()-new DateTime(
            1970,
            1,
            1,
            0,
            0,
            0,
            DateTimeKind.Utc
        )).TotalMilliseconds;
        int restored=0;
        string firstMonth=Local(cutoff).AddMonths(-1).ToString("yyyy-MM");
        var known=new HashSet<string>(s.sessions.Select(x=>x.id));
        foreach(string file in Directory.GetFiles(dir,"youtube-archive-*.json")){
            string month=Path.GetFileNameWithoutExtension(file).Substring("youtube-archive-".Length);
            if(String.CompareOrdinal(month,firstMonth)<0)continue;
            foreach(var x in Json().Deserialize<List<BrowserSession>>(ReadState(file)).Where(x=>x.last>=cutoff))if(known.Add(x.id)){
                s.sessions.Add(x);
                restored++;
            }
        }
        var old=s.sessions.Where(x=>x.last<cutoff).ToList();
        if(old.Count==0)return restored;
        foreach(var month in old.GroupBy(x=>Local(x.start).ToString("yyyy-MM"))){
            string file=Path.Combine(dir,"youtube-archive-"+month.Key+".json");
            var kept=File.Exists(file)?Json().Deserialize<List<BrowserSession>>(ReadState(file)):new List<BrowserSession>();
            var ids=new HashSet<string>(kept.Select(x=>x.id));
            kept.AddRange(month.Where(x=>ids.Add(x.id)));
            Atomic(file,Json().Serialize(kept));
        }
        var moved=new HashSet<BrowserSession>(old);
        s.sessions.RemoveAll(moved.Contains);
        return restored+old.Count;
    }
    internal static void WriteFull(string dir,BrowserState s,string id){
        Atomic(Path.Combine(dir,"desktop-browser-state.json"),Json().Serialize(s));
        // Finished sessions only; Snapshot() adds the live part from the small file.
        Atomic(
            Path.Combine(dir,"desktop-youtube.json"),
            Json().Serialize(new{
                format="youtube-usage-device-v1",
                source="desktop_foreground",
                exportedAt=Now(),
                device=new{id=id,name=Environment.MachineName},
                sessions=s.sessions,
                daily=s.daily
            })
        );
    }
    internal static void WriteActive(string dir,BrowserState s,int persistedCount){
        Atomic(
            Path.Combine(dir,"desktop-browser-active.json"),
            Json().Serialize(new ActiveFile{
                at=Now(),
                daily=s.daily,
                active=s.active,
                pending=s.sessions.Skip(persistedCount).ToList()
            })
        );
    }
    internal static ActiveFile ReadActive(string dir){
        string file=Path.Combine(dir,"desktop-browser-active.json");
        if(!File.Exists(file))return null;
        try{
            return Json().Deserialize<ActiveFile>(ReadState(file));
        }catch(ArgumentException){
            return null;
        }catch(InvalidOperationException){
            return null;
        }
    }
    // Brings a full state file up to date with the small file written after it.
    internal static void MergeActive(BrowserState s,ActiveFile live){
        if(live==null)return;
        var known=new HashSet<string>(s.sessions.Select(x=>x.id));
        if(live.pending!=null)foreach(var p in live.pending)if(known.Add(p.id))s.sessions.Add(p);
        if(live.daily!=null)foreach(var d in live.daily){
            double v;
            if(!s.daily.TryGetValue(d.Key,out v)||d.Value>v)s.daily[d.Key]=d.Value;
        }
        var running=new[]{
            s.active,
            live.active
        }.Where(a=>a!=null&&!known.Contains(a.id)).OrderByDescending(a=>a.last).FirstOrDefault();
        s.active=running;
    }
    static string exportStamp;
    static Dictionary<string,object> exportCache;
    static readonly object ExportLock=new object();
    // The device snapshot peers and the report expect (youtube-usage-device-v1): finished
    // sessions from desktop-youtube.json, parsed only when that file changes, plus the
    // sessions finished since then and the running one from the small file.
    internal static Dictionary<string,object> Snapshot(string dir){
        string file=Path.Combine(dir,"desktop-youtube.json");
        if(!File.Exists(file))return null;
        // Read the small file first: the recorder writes it after the full files, so a session
        // that ends between the two reads is then in the full file rather than in neither.
        var live=ReadActive(dir);
        Dictionary<string,object> export;
        lock(ExportLock){
            var info=new FileInfo(file);
            string stamp=info.FullName+"|"+info.LastWriteTimeUtc.Ticks+"|"+info.Length;
            if(stamp!=exportStamp||exportCache==null){
                exportCache=(Dictionary<string,object>)Json().DeserializeObject(ReadState(file));
                exportStamp=stamp;
            }
            export=exportCache;
        }
        var result=new Dictionary<string,object>(export);
        var sessions=export.ContainsKey("sessions")
            &&export["sessions"] is System.Collections.IEnumerable?((System.Collections.IEnumerable)export["sessions"]).Cast<object>().ToList():new List<object>();
        if(live!=null){
            var known=new HashSet<string>();
            foreach(var x in sessions){
                var map=x as Dictionary<string,object>;
                object id;
                if(map!=null&&map.TryGetValue("id",out id))known.Add(Convert.ToString(id));
            }
            if(live.pending!=null)foreach(var p in live.pending)if(known.Add(p.id))sessions.Add(ToMap(p));
            if(live.active!=null&&!known.Contains(live.active.id)){
                var copy=ToMap(live.active);
                copy["end"]=live.active.last;
                copy["status"]="snapshot";
                sessions.Add(copy);
            }
            if(live.daily!=null)result["daily"]=live.daily;
            result["exportedAt"]=live.at;
        }
        result["sessions"]=sessions.ToArray();
        return result;
    }
    static Dictionary<string,object> ToMap(BrowserSession s){
        return (Dictionary<string,object>)Json().DeserializeObject(Json().Serialize(s));
    }
    static void Close(BrowserState s,double at,string reason){
        if(s.active==null)return;
        s.active.end=at;
        s.active.status=reason;
        s.sessions.Add(s.active);
        s.active=null;
    }
    internal static void Advance(BrowserState s,BrowserObservation o,string id,string computer) {
        if(s.active!=null) {
            double gap=o.at-s.active.last;
            if(gap<0 || gap>5000)Close(s,s.active.last,"interrupted");
            else {
                double from=s.active.last,to=o.at;
                while(from<to) {
                    DateTime d=Local(from);
                    double boundary=(d.Date.AddDays(1).ToUniversalTime()-new DateTime(
                        1970,
                        1,
                        1,
                        0,
                        0,
                        0,
                        DateTimeKind.Utc
                    )).TotalMilliseconds;
                    double end=Math.Min(to,boundary);
                    string key=d.ToString("yyyy-MM-dd");
                    if(!s.daily.ContainsKey(key))s.daily[key]=0;
                    s.daily[key]+=end-from;
                    from=end;
                }
                s.active.ms+=gap;
                s.active.last=o.at;
                if(!o.youtube || CanonicalContext(s.active.context)!=CanonicalContext(o.context) || s.active.browser!=o.browser || s.active.mode!=(o.mode??"visible_playback")){
                    s.active.endReason=o.youtube?"视频、窗口或计时方式切换":o.status;
                    Close(s,o.at,"ended");
                }
            }
        }
        if(o.youtube && s.active==null)s.active=new BrowserSession{
            id=Guid.NewGuid().ToString("N"),
            deviceId=id,
            deviceName=computer,
            browser=o.browser,
            context=o.context,
            start=o.at,
            last=o.at,
            ms=0,
            status="running",
            mode=o.mode??"visible_playback"
        };
        if(s.active!=null && !String.IsNullOrEmpty(o.video) && !String.IsNullOrEmpty(o.title)) {
            var previous=s.active.videos.FirstOrDefault(v=>v.key==o.video);
            if(previous==null)s.active.videos.Add(new BrowserVideo{
                key=o.video,
                title=o.title,
                firstSeen=o.at,
                lastSeen=o.at
            });
            else{
                previous.title=o.title;
                previous.lastSeen=o.at;
            }
        }
        if(s.active!=null&&o.extra!=null)foreach(var video in o.extra){
            var previous=s.active.videos.FirstOrDefault(v=>v.key==video.key);
            if(previous==null)s.active.videos.Add(video);
            else{
                previous.title=video.title;
                previous.lastSeen=o.at;
            }
        }
    }
    static void ProbeLoop(){
        while(true){
            BrowserObservation o;
            try{
                o=Probe();
            }catch{
                o=new BrowserObservation{at=Now(),status="无法确认当前地址，未计时"};
            }
            lock(ObserveLock){
                latest=o;
            }
            Thread.Sleep(1000);
        }
    }
    internal static Uri YouTubeAddress(string value) {
        if(String.IsNullOrWhiteSpace(value))return null;
        value=value.Trim();
        if(!value.Contains("://"))value="https://"+value;
        Uri uri;
        if(!Uri.TryCreate(value,UriKind.Absolute,out uri))return null;
        if(uri.Scheme!="https" && uri.Scheme!="http")return null;
        string host=uri.Host.ToLowerInvariant();
        return host=="youtube.com"||host.EndsWith(".youtube.com")?uri:null;
    }
    internal static BrowserObservation FromPage(
        string browser,
        string identity,
        string address,
        string windowTitle,
        double at
    ) {
        var o=new BrowserObservation{at=at,browser=browser,status="当前不是 YouTube 前台页面"};
        Uri uri=YouTubeAddress(address);
        if(uri==null)return o;
        string video="";
        if(uri.AbsolutePath=="/watch") {
            var m=Regex.Match(uri.Query,@"(?:^\?|&)v=([A-Za-z0-9_-]{1,64})(?:&|$)");
            if(m.Success)video=m.Groups[1].Value;
        }
        else {
            var m=Regex.Match(uri.AbsolutePath,@"^/(?:shorts|live)/([A-Za-z0-9_-]{1,64})(?:/|$)");
            if(m.Success)video=m.Groups[1].Value;
        }
        string title=CleanTitle(windowTitle);
        o.youtube=true;
        o.video=video;
        o.title=String.IsNullOrEmpty(video)?"":title;
        // Do not persist search queries or full URLs. Window/process identity plus
        // page/video identity separates observation segments without collecting accounts.
        o.context=CanonicalContext(identity+"|"+uri.Host+"|"+(String.IsNullOrEmpty(video)?uri.AbsolutePath:video));
        o.status="正在记录 "+browser+" 的 YouTube 前台时间";
        return o;
    }
    internal static string CanonicalContext(string context) {
        if(String.IsNullOrEmpty(context))return context;
        string[] parts=context.Split('|');
        if(parts.Length==3 && parts[1]=="www.youtube.com")parts[1]="youtube.com";
        return String.Join("|",parts);
    }
    internal static string CleanTitle(string value) {
        string title=Regex.Replace(value??"",@"\p{Cf}","");
        title=Regex.Replace(title,@"\s*[-–—]\s*(?:Google Chrome|Microsoft Edge).*$","",RegexOptions.IgnoreCase);
        title=Regex.Replace(title,@"\s*[-–—]\s*YouTube(?:\s*[-–—].*)?$","",RegexOptions.IgnoreCase).Trim();
        if(title=="YouTube"||Regex.IsMatch(title,@"^YouTube\s*[-–—]"))title="";
        return title.Length>500?title.Substring(0,500):title;
    }
    static bool DesktopAvailable() {
        IntPtr desktop=OpenInputDesktop(0,false,1);
        if(desktop==IntPtr.Zero)return false;
        try{
            StringBuilder name=new StringBuilder(256);
            uint needed;
            return GetUserObjectInformation(desktop,2,name,512,out needed)&&name.ToString()=="Default";
        }finally{
            CloseDesktop(desktop);
        }
    }
    // Native hosts may be launched through cmd.exe. Resolve the actual browser ancestor.
    internal static int CallingBrowser() {
        IntPtr snap=CreateToolhelp32Snapshot(2,0);
        if(snap==new IntPtr(-1))return 0;
        try {
            var parents=new Dictionary<int,int>();
            var entry=new ProcessEntry();
            entry.size=(uint)Marshal.SizeOf(entry);
            if(Process32First(snap,ref entry))do{
                parents[(int)entry.pid]=(int)entry.parent;
            }while(Process32Next(snap,ref entry));
            int pid=Process.GetCurrentProcess().Id;
            for(int i=0;i<8 && parents.ContainsKey(pid);i++) {
                pid=parents[pid];
                using(var p=Process.GetProcessById(pid))if(p.ProcessName=="chrome"||p.ProcessName=="msedge")return pid;
            }
        }catch{}finally{
            CloseHandle(snap);
        }
        return 0;
    }
    internal static bool AcceptExtension(
        string directory,
        int browserPid,
        string client,
        bool active,
        string url,
        string tabTitle
    ) {
        Guid id;
        if(!Guid.TryParse(client,out id)||browserPid==0)throw new IOException("Invalid browser connection");
        string folder=Path.Combine(directory,"extension-observations");
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,id.ToString("N")+".json");
        if(!active){
            Atomic(file,Json().Serialize(new ExtensionObservation()));
            return false;
        }
        if(!DesktopAvailable())return false;
        IntPtr hwnd=GetForegroundWindow();
        uint pid;
        GetWindowThreadProcessId(hwnd,out pid);
        if(pid!=browserPid || IsIconic(hwnd))return false;
        string browser;
        using(var p=Process.GetProcessById(browserPid))browser=p.ProcessName=="msedge"?"Edge":"Chrome";
        var title=new StringBuilder(1024);
        GetWindowText(hwnd,title,title.Capacity);
        // Edge can append the profile name before its browser suffix.
        if(!MatchesTabTitle(title.ToString(),tabTitle))return false;
        var actual=FromPage(browser,pid+":"+hwnd.ToInt64(),url,tabTitle,Now());
        if(!actual.youtube)return false;
        actual.status="正在记录 "+browser+" 的 YouTube 前台时间（扩展已连接，支持全屏）";
        Atomic(
            file,
            Json().Serialize(new ExtensionObservation{
                hwnd=hwnd.ToInt64(),
                windowTitle=title.ToString(),
                observation=actual
            })
        );
        return true;
    }
    internal static bool FreshExtension(ExtensionObservation e,long hwnd,string title,double at) {
        return e!=null
            && e.observation!=null
            && e.observation.youtube
            && e.hwnd==hwnd
            && e.windowTitle==title
            && at>=e.observation.at
            && at-e.observation.at<=3500;
    }
    internal static bool MatchesTabTitle(string windowTitle,string tabTitle) {
        if(String.IsNullOrEmpty(tabTitle)||!windowTitle.StartsWith(tabTitle,StringComparison.Ordinal))return false;
        string suffix=windowTitle.Substring(tabTitle.Length);
        return suffix.Length==0||Regex.IsMatch(suffix,@"^\s+[-–—]\s+");
    }
    static BrowserObservation ExtensionPage(IntPtr hwnd,string title,double at) {
        string folder=Path.Combine(root,"extension-observations");
        if(!Directory.Exists(folder))return null;
        foreach(string file in Directory.GetFiles(folder,"*.json"))try {
            var e=Json().Deserialize<ExtensionObservation>(File.ReadAllText(file));
            if(FreshExtension(e,hwnd.ToInt64(),title,at)){
                e.observation.at=at;
                return e.observation;
            }
        }catch{}
        return null;
    }
    static BrowserObservation Probe() {
        double at=Now();
        var off=new BrowserObservation{at=at,status="当前前台没有 Chrome 或 Edge 的 YouTube 页面"};
        if(!DesktopAvailable()){
            fallbackCache=null;
            off.status="锁屏或安全桌面，暂停计时";
            return off;
        }
        var confirmed=VisiblePlayback.Probe(root);
        if(confirmed.youtube)return confirmed;
        IntPtr hwnd=GetForegroundWindow();
        uint pid;
        GetWindowThreadProcessId(hwnd,out pid);
        string browser;
        using(var p=Process.GetProcessById((int)pid)){
            if(p.ProcessName!="chrome"&&p.ProcessName!="msedge"){
                fallbackCache=null;
                return confirmed;
            }
            browser=p.ProcessName=="chrome"?"Chrome":"Edge";
        }
        if(IsIconic(hwnd)){
            fallbackCache=null;
            return confirmed;
        }
        var text=new StringBuilder(1024);
        GetWindowText(hwnd,text,text.Capacity);
        string title=text.ToString();
        // An extension that reports pause/occlusion must never be overridden by estimates.
        if(VisiblePlayback.Covered(root,hwnd.ToInt64(),title,at)){
            fallbackCache=null;
            return confirmed;
        }
        string actual;
        if(ReuseChromeRead(chromeCache,hwnd.ToInt64(),title,at))actual=chromeCache.address;
        else{
            string address=null,documentAddress=null;
            int remaining=400;
            ReadBrowserChrome(AutomationElement.FromHandle(hwnd),0,ref remaining,ref address,ref documentAddress);
            actual=address??documentAddress;
            chromeCache=new ChromeRead{hwnd=hwnd.ToInt64(),title=title,address=actual,at=at};
        }
        BrowserObservation estimate=null;
        if(!String.IsNullOrWhiteSpace(actual)){
            estimate=FromPage(browser,pid+":"+hwnd.ToInt64(),actual,title,at);
            if(!estimate.youtube){
                fallbackCache=null;
                return confirmed;
            }
            fallbackCache=new ExtensionObservation{
                hwnd=hwnd.ToInt64(),
                windowTitle=title,
                observation=Json().Deserialize<BrowserObservation>(Json().Serialize(estimate))
            };
        }else if(FreshFallback(fallbackCache,hwnd.ToInt64(),title,at)){
            estimate=Json().Deserialize<BrowserObservation>(Json().Serialize(fallbackCache.observation));
            estimate.at=at;
        }
        if(estimate==null){
            int promptBudget=250;
            if(ExtensionPrompt(AutomationElement.FromHandle(hwnd),0,ref promptBudget)){
                fallbackCache=null;
                off.status="等待浏览器扩展提示关闭；当前页面尚未确认，暂未计时";
                return off;
            }
            if(IsBlankBrowserPage(title,actual)){
                fallbackCache=null;
                off.status="当前为新标签页或空白页，未使用 YouTube";
                return off;
            }
            off.status="记录可能不完整：当前页面地址无法确认，且没有对应页面的扩展信号";
            return off;
        }
        estimate.mode="estimated_page";
        estimate.status="正在估算 YouTube 前台页面停留时间；扩展未连接，播放状态未确认，记录可能不完整";
        return estimate;
    }
    internal static bool FreshFallback(ExtensionObservation e,long hwnd,string title,double at){
        return e!=null
            &&e.observation!=null
            &&e.observation.youtube
            &&e.hwnd==hwnd
            &&e.windowTitle==title
            &&at>=e.observation.at
            &&at-e.observation.at<=120000;
    }
    internal static bool IsExtensionPromptText(string text){
        return Regex.IsMatch(
            Regex.Replace(text??"",@"\s+"," ").Trim(),
            @"^(?:Turn off extensions in developer mode|Disable developer mode extensions|关闭开发人员模式下的扩展|关闭开发者模式下的扩展|停用開發人員模式中的擴充功能)[.!。]?$",
            RegexOptions.IgnoreCase
        );
    }
    static bool ExtensionPrompt(AutomationElement node,int depth,ref int remaining){
        if(node==null||depth>14||remaining--<=0)return false;
        var info=node.Current;
        // Inspect browser controls only. Never inspect page text, forms or password fields.
        if(info.ControlType==ControlType.Document||info.ControlType==ControlType.Edit||info.IsPassword||info.IsOffscreen)return false;
        if(IsExtensionPromptText(info.Name))return true;
        var walker=TreeWalker.ControlViewWalker;
        for(var child=walker.GetFirstChild(node);child!=null&&remaining>0;child=walker.GetNextSibling(child))if(ExtensionPrompt(
            child,
            depth+1,
            ref remaining
        ))return true;
        return false;
    }
    internal static bool IsBlankBrowserPage(string title,string address){
        if(!String.IsNullOrWhiteSpace(address))return false;
        string clean=Regex.Replace(title??"",@"\p{Cf}","").Trim();
        return Regex.IsMatch(
            clean,
            @"^(?:New tab|New Tab|新建标签页|新标签页|新分頁|新增索引標籤|空白页|空白頁|about:blank)(?:\s+[-–—]\s+.*)?$",
            RegexOptions.IgnoreCase
        );
    }
    static void ReadBrowserChrome(
        AutomationElement node,
        int depth,
        ref int remaining,
        ref string address,
        ref string documentAddress
    ) {
        if(node==null||depth>14||remaining--<=0||address!=null)return;
        var info=node.Current;
        if(info.ControlType==ControlType.Document) {
            object pattern;
            if(!info.IsOffscreen && node.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)) {
                string value=((ValuePattern)pattern).Current.Value;
                Uri url;
                if(Uri.TryCreate(
                    value,
                    UriKind.Absolute,
                    out url
                    )&&(url.Scheme=="https"||url.Scheme=="http"))documentAddress=value;
            }
            return; // Never descend into page content, forms, passwords or search fields.
        }
        if(info.ControlType==ControlType.Edit && !info.IsPassword && !info.HasKeyboardFocus && Regex.IsMatch(
            info.Name??"",
            @"Address and search bar|Search or enter web address|地址和搜索栏|地址与搜索栏|地址栏|搜索或输入.*地址",
            RegexOptions.IgnoreCase
        )) {
            object value;
            if(node.TryGetCurrentPattern(ValuePattern.Pattern,out value))address=((ValuePattern)value).Current.Value;
            return;
        }
        var walker=TreeWalker.ControlViewWalker;
        for(var child=walker.GetFirstChild(node);child!=null&&remaining>0&&address==null;child=walker.GetNextSibling(child))ReadBrowserChrome(
            child,
            depth+1,
            ref remaining,
            ref address,
            ref documentAddress
        );
    }
    public static void Tests(string file) {
        Action<bool,string> check=(ok,label)=>{
            if(!ok)throw new Exception(label);
        };
        check(
            IsExtensionPromptText("Turn off extensions in developer\r\nmode")&&IsExtensionPromptText("关闭开发人员模式下的扩展"),
            "specific browser extension prompt recognized"
        );
        check(
            !IsExtensionPromptText("Not now")&&!IsExtensionPromptText("YouTube")&&!IsExtensionPromptText(""),
            "generic controls cannot suppress detection warning"
        );
        check(
            IsBlankBrowserPage(
                "New tab - Personal - Microsoft Edge",
                null
            )&&IsBlankBrowserPage("新建标签页 - Microsoft Edge",""),
            "blank new-tab is not a monitoring failure"
        );
        check(
            !IsBlankBrowserPage(
                "Video - YouTube - Microsoft Edge",
                null
            )&&!IsBlankBrowserPage(
                "New tab - Microsoft Edge",
                "https://youtube.com/watch?v=a"
            )&&!IsBlankBrowserPage("",null),
            "unknown or YouTube pages are not suppressed"
        );
        check(!VisiblePlayback.WarnMissingHeartbeat(false,false,90000),"background browser does not warn");
        check(!VisiblePlayback.WarnMissingHeartbeat(true,false,29999),"browser startup grace");
        check(VisiblePlayback.WarnMissingHeartbeat(true,false,30000),"visible browser missing extension warns");
        check(!VisiblePlayback.WarnMissingHeartbeat(true,true,90000),"healthy extension clears warning");
        var read=new ChromeRead{hwnd=7,title="Video - YouTube",address="https://www.youtube.com/watch?v=a",at=1000};
        check(
            ReuseChromeRead(read,7,"Video - YouTube",1000+ChromeReadMs-1),
            "address read reused for the same window and title"
        );
        check(
            !ReuseChromeRead(
                read,
                7,
                "Other - YouTube",
                2000
            )&&!ReuseChromeRead(read,8,"Video - YouTube",2000)&&!ReuseChromeRead(
                read,
                7,
                "Video - YouTube",
                1000+ChromeReadMs
            )&&!ReuseChromeRead(read,7,"Video - YouTube",999)&&!ReuseChromeRead(null,7,"Video - YouTube",2000),
            "address re-read after a title, window or clock change"
        );
        string shareDir=Path.Combine(Path.GetTempPath(),"FamilyUsage-share-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(shareDir,"playback-observations"));
        try{
            string locked=Path.Combine(shareDir,"status.json");
            File.WriteAllText(locked,"{\"ok\":true}");
            var holder=new FileStream(locked,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            ThreadPool.QueueUserWorkItem(_=>{
                Thread.Sleep(60);
                holder.Dispose();
            });
            check(
                FamilySync.ReadShared(locked)=="{\"ok\":true}",
                "status read retries while the recorder swaps the file"
            );
            string stale=Path.Combine(
                shareDir,
                "playback-observations",
                "old.json"
            ),current=Path.Combine(shareDir,"playback-observations","new.json");
            File.WriteAllText(stale,"{}");
            File.WriteAllText(current,"{}");
            File.SetLastWriteTimeUtc(stale,DateTime.UtcNow.AddDays(-2));
            VisiblePlayback.Health(shareDir);
            check(
                !File.Exists(stale)&&File.Exists(current),
                "playback snapshots left by closed browsers are removed after a day"
            );
        }finally{
            try{
                Directory.Delete(shareDir,true);
            }catch{}
        }
        string archiveDir=Path.Combine(Path.GetTempPath(),"FamilyUsage-archive-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(archiveDir);
        try{
            var today=new DateTime(2026,12,1);
            Func<DateTime,double> ms=d=>(d.ToUniversalTime()-new DateTime(
                1970,
                1,
                1,
                0,
                0,
                0,
                DateTimeKind.Utc
            )).TotalMilliseconds;
            var ar=new BrowserState();
            ar.sessions.Add(new BrowserSession{
                id="aug",
                start=ms(new DateTime(2026,8,20,10,0,0)),
                last=ms(new DateTime(2026,8,20,11,0,0)),
                status="ended"
            });
            ar.sessions.Add(new BrowserSession{
                id="edge",
                start=ms(today.AddDays(-89).AddMinutes(-5)),
                last=ms(today.AddDays(-89).AddMinutes(5)),
                status="ended"
            });
            ar.sessions.Add(new BrowserSession{
                id="nov",
                start=ms(new DateTime(2026,11,20,10,0,0)),
                last=ms(new DateTime(2026,11,20,11,0,0)),
                status="ended"
            });
            check(
                Archive(archiveDir,ar,today)==1&&ar.sessions.Select(x=>x.id).SequenceEqual(new[]{"edge","nov"}),
                "archive moves only sessions that ended before the 90-day window"
            );
            ar.sessions.Insert(
                0,
                new BrowserSession{
                    id="aug",
                    start=ms(new DateTime(2026,8,20,10,0,0)),
                    last=ms(new DateTime(2026,8,20,11,0,0)),
                    status="ended"
                }
            );
            check(Archive(archiveDir,ar,today)==1&&Archive(archiveDir,ar,today)==0,"archive is idempotent");
            var kept=Json().Deserialize<List<BrowserSession>>(File.ReadAllText(Path.Combine(
                archiveDir,
                "youtube-archive-2026-08.json"
            )));
            check(kept.Count==1&&kept[0].id=="aug","archive merges by id without duplicates");
            check(
                Archive(archiveDir,ar,today.AddDays(120))==2&&ar.sessions.Count==0,
                "a clock far ahead archives recent sessions"
            );
            check(
                Archive(
                    archiveDir,
                    ar,
                    today
                )==2&&ar.sessions.Select(x=>x.id).OrderBy(x=>x).SequenceEqual(new[]{"edge","nov"})&&Archive(
                    archiveDir,
                    ar,
                    today
                )==0,
                "a corrected clock brings them back once"
            );
        }finally{
            Directory.Delete(archiveDir,true);
        }
        string persistDir=Path.Combine(Path.GetTempPath(),"FamilyUsage-persist-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(persistDir);
        try{
            var ps=new BrowserState();
            ps.sessions.Add(new BrowserSession{id="a",start=1000,last=2000,end=2000,ms=1000,status="ended"});
            ps.daily["2026-09-20"]=1000;
            WriteFull(persistDir,ps,"dev");
            ps.sessions.Add(new BrowserSession{id="b",start=3000,last=4000,end=4000,ms=1000,status="ended"});
            ps.active=new BrowserSession{id="c",start=5000,last=7000,ms=2000,status="running"};
            ps.daily["2026-09-20"]=4000;
            WriteActive(persistDir,ps,1);
            var snap=Snapshot(persistDir);
            var maps=((object[])snap["sessions"]).Cast<Dictionary<string,object>>().ToList();
            check(
                maps.Select(m=>(string)m["id"]).SequenceEqual(new[]{
                    "a",
                    "b",
                    "c"
                })
                    &&(string)maps[2]["status"]=="snapshot"
                    &&Convert.ToDouble(maps[2]["end"])==7000
                    &&((Dictionary<string,double>)snap["daily"])["2026-09-20"]==4000,
                "snapshot adds sessions finished since the full write and the running one"
            );
            Func<BrowserState> reload=()=>{
                var loaded=Json().Deserialize<BrowserState>(File.ReadAllText(Path.Combine(
                    persistDir,
                    "desktop-browser-state.json"
                )));
                MergeActive(loaded,ReadActive(persistDir));
                return loaded;
            };
            var back=reload();
            check(
                back.sessions.Select(x=>x.id).SequenceEqual(new[]{
                    "a",
                    "b"
                })&&back.active!=null&&back.active.id=="c"&&back.active.ms==2000&&back.daily["2026-09-20"]==4000,
                "restart recovers finished and running sessions from the small file"
            );
            ps.active.last=9000;
            ps.active.ms=4000;
            ps.sessions.Add(ps.active);
            ps.active=null;
            WriteFull(persistDir,ps,"dev");
            back=reload();
            check(
                back.sessions.Select(x=>x.id).SequenceEqual(new[]{"a","b","c"})&&back.active==null,
                "a full write the small file has not caught up with gives no duplicates"
            );
            snap=Snapshot(persistDir);
            check(((object[])snap["sessions"]).Length==3,"snapshot does not repeat a finished session");
        }finally{
            Directory.Delete(persistDir,true);
        }
        string testFile=Path.Combine(
            Path.GetTempPath(),
            "FamilyUsage-atomic-test-"+Guid.NewGuid().ToString("N")+".json"
        );
        try{
            File.WriteAllText(testFile,"original");
            var held=new FileStream(testFile,FileMode.Open,FileAccess.Read,FileShare.Read);
            var release=new Thread(()=>{
                Thread.Sleep(150);
                held.Dispose();
            });
            release.Start();
            Atomic(testFile,"recovered");
            release.Join();
            check(File.ReadAllText(testFile)=="recovered","transient reader lock retried");
            using(var locked=new FileStream(testFile,FileMode.Open,FileAccess.Read,FileShare.Read)){
                bool failed=false;
                try{
                    Atomic(testFile,"blocked");
                }catch(IOException){
                    failed=true;
                }
                check(failed,"persistent lock reported");
            }
            check(File.ReadAllText(testFile)=="recovered","failed replacement preserves existing data");
            Atomic(testFile,"resumed");
            check(File.ReadAllText(testFile)=="resumed","writes resume after lock released");
        }finally{
            if(File.Exists(testFile))File.Delete(testFile);
        }
        check(VisiblePlayback.CountPlayback(true,false,.8),"small overlapping window still counts");
        check(
            !VisiblePlayback.CountPlayback(
                false,
                false,
                1
            )&&!VisiblePlayback.CountPlayback(true,true,1)&&!VisiblePlayback.CountPlayback(
                true,
                false,
                    .49
            ),
            "pause lock and occlusion stop counting"
        );
        check(YouTubeAddress("www.youtube.com/watch?v=x")!=null,"URL without scheme");
        check(YouTubeAddress("https://youtube.com.evil.test/")==null,"lookalike host");
        check(YouTubeAddress("https://example.com/?youtube.com")==null,"query is not origin");
        var a=FromPage("Chrome","window1","https://www.youtube.com/watch?v=a","Video A - YouTube - Google Chrome",1000);
        var b=FromPage("Edge","window2","https://www.youtube.com/shorts/b","Video B - YouTube - Microsoft Edge",4000);
        check(a.title=="Video A"&&b.title=="Video B","video title cleanup");
        var s=new BrowserState();
        Advance(s,a,"id","PC");
        Advance(s,b,"id","PC");
        Advance(s,new BrowserObservation{at=6000},"id","PC");
        var aliases=new BrowserState();
        Advance(aliases,FromPage("Chrome","same","https://youtube.com/watch?v=a","A",1000),"id","PC");
        Advance(aliases,FromPage("Chrome","same","https://www.youtube.com/watch?v=a","A",2000),"id","PC");
        check(aliases.sessions.Count==0 && aliases.active.ms==1000,"www alias does not split session");
        check(s.sessions.Count==2&&s.sessions[0].ms==3000&&s.sessions[1].ms==2000,"browser switch timing");
        Advance(s,new BrowserObservation{at=9000},"id","PC");
        check(s.sessions.Sum(x=>x.ms)==5000,"background excluded");
        a.at=10000;
        Advance(s,a,"id","PC");
        a.at=90000;
        Advance(s,a,"id","PC");
        check(s.sessions.Last().status=="interrupted"&&s.sessions.Last().ms==0,"sleep excluded");
        var q=FromPage(
            "Chrome",
            "guest-window",
            "https://www.youtube.com/results?search_query=private",
            "private - YouTube - Google Chrome",
            100000
        );
        check(q.youtube&&q.title==""&&!q.context.Contains("private"),"search terms not saved");
        var e=new ExtensionObservation{hwnd=123,windowTitle="video",observation=a};
        a.at=1000;
        check(FreshExtension(e,123,"video",3000),"fullscreen extension accepted without address bar");
        check(!FreshExtension(e,124,"video",3000)&&!FreshExtension(e,123,"other",3000),"other window or tab rejected");
        check(
            !FreshExtension(e,123,"video",5000)&&!FreshExtension(e,123,"video",500),
            "stale or future observation rejected"
        );
        check(MatchesTabTitle("Video - YouTube - Personal - Microsoft Edge","Video - YouTube"),"Edge profile suffix");
        check(
            !MatchesTabTitle("Video extra - YouTube","Video")&&!MatchesTabTitle("anything",""),
            "ambiguous title rejected"
        );
        var single=new BrowserState();
        a.at=1000;
        Advance(single,a,"id","PC");
        a.at=2000;
        Advance(single,a,"id","PC");
        a.at=3000;
        Advance(single,a,"id","PC");
        check(single.active.ms==2000,"one recorder prevents dual-source double counting");
        var fallback=new ExtensionObservation{
            hwnd=123,
            windowTitle="Video A",
            observation=FromPage("Chrome","window1","https://youtube.com/watch?v=a","Video A",1000)
        };
        check(FreshFallback(fallback,123,"Video A",121000),"address cache bounded continuation");
        check(
            !FreshFallback(
                fallback,
                123,
                "Video A",
                121001
            )&&!FreshFallback(fallback,124,"Video A",2000)&&!FreshFallback(fallback,123,"Video B",2000),
            "expired cache or changed window/title cannot count"
        );
        var mixed=new BrowserState();
        var estimate=FromPage("Chrome","same","https://youtube.com/watch?v=a","A",1000);
        estimate.mode="estimated_page";
        Advance(mixed,estimate,"id","PC");
        var precise=FromPage("Chrome","same","https://youtube.com/watch?v=a","A",2000);
        Advance(mixed,precise,"id","PC");
        precise.at=3000;
        Advance(mixed,precise,"id","PC");
        check(
            mixed.sessions.Count==1
                &&mixed.sessions[0].mode=="estimated_page"
                &&mixed.active.mode=="visible_playback"
                &&mixed.sessions[0].ms
                +mixed.active.ms==2000,
            "mode handoff separated without double counting"
        );
        File.WriteAllText(
            file,
            "PASS: origin validation, cached address-bar reads, shared status reads during file swaps, stale playback snapshot cleanup, split recorder persistence (restart recovery, no duplicates), 90-day archive (idempotent, merged by id), Chrome/Edge titles, browser switches, background exclusion, sleep gaps, no search-query persistence, fullscreen observations, wrong-window/title rejection, stale observation expiry, single recorder.\r\nManual browser reload and fullscreen acceptance check still required.\r\n",
            Encoding.UTF8
        );
    }
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Auto)]struct ProcessEntry {
        public uint size,usage,pid;
        public IntPtr heap;
        public uint module,threads,parent;
        public int priority;
        public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string exe;
    }
    [DllImport("kernel32.dll")]static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Auto)]static extern bool Process32First(
        IntPtr snapshot,
        ref ProcessEntry entry
    );
    [DllImport("kernel32.dll",CharSet=CharSet.Auto)]static extern bool Process32Next(
        IntPtr snapshot,
        ref ProcessEntry entry
    );
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(
        IntPtr hwnd,
        StringBuilder text,
        int count
    );
    [DllImport("user32.dll")]static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")]static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetUserObjectInformation(
        IntPtr h,
        int index,
        StringBuilder text,
        uint length,
        out uint needed
    );
}
