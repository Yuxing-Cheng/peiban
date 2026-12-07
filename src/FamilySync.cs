using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Threading;
using System.Web.Script.Serialization;

class Peer {
    public string Id, Token, Name;
}
class Config {
    public string Role, Host, Pin, Id, Token, CertFile, CertPassword;
    public string[] Addresses;
    public Peer[] Peers;
    public int Port=48763;
}
partial class FamilySync {
    static string Root=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FamilyUsageSync"
    );
    static string RobloxPath=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RobloxGuardV2",
        "sessions.json"
    );
    static ManualResetEvent Listening=new ManualResetEvent(false);
    static Exception ListenError;
    static readonly object Gate=new object();
    static Config C;
    // Browser extension IDs this program answers: the development build (the key in
    // extension\manifest.json), then the Chrome Web Store and the Edge Add-ons IDs. Add a store ID
    // here when a store assigns one (docs\扩展上架.md); Setup.ps1 reads the list with
    // --extension-origins.
    internal static readonly string[] ExtensionIds={
        "gbhkdgliolkamoafmojcdndmompknana",
        "fhpobemliappfheabdofjbjndgaggglk",
        "eebnbmgicbogahhbjmbdejhhfofjmlop"
    };
    static string ExtensionOrigin(string id){
        return "chrome-extension://"+id+"/";
    }
    // What the extension and this program speak. The two are released separately (a store review
    // takes days), so each must keep working with an older or newer other side: raise this only
    // for a change the other side has to know about, and keep answering the old messages.
    internal const int NativeProtocol=1;
    const int Maximum=32*1024*1024;
    static JavaScriptSerializer Json(){
        return new JavaScriptSerializer {MaxJsonLength=Maximum,RecursionLimit=80};
    }
    static Dictionary<string,object> Map(object x){
        var d=x as Dictionary<string,object>;
        if(d==null)throw new Exception("Invalid object");
        return d;
    }
    static string Str(Dictionary<string,object> d,string key){
        return d.ContainsKey(key)?Convert.ToString(d[key]):"";
    }
    static IEnumerable<object> Items(object x){
        var a=x as IEnumerable;
        return a==null || x is string?Enumerable.Empty<object>():a.Cast<object>();
    }
    // A family's own names are never in the program: family.json in the data folder holds the
    // order of its computers and its Roblox account aliases. The record host is where a parent
    // edits it; other computers receive a copy with each sync answer.
    internal class FamilyNames {
        public string[] devices=new string[0];
        public Dictionary<string,string> accounts=new Dictionary<string,string>();
        public string[] accountOrder=new string[0];
    }
    static FamilyNames familyCache;
    static DateTime familyStamp;
    static string FamilyFile(){
        return Path.Combine(Root,"family.json");
    }
    internal static FamilyNames Family(){
        try{
            DateTime stamp=File.Exists(FamilyFile())?File.GetLastWriteTimeUtc(FamilyFile()):DateTime.MinValue;
            if(familyCache==null||stamp!=familyStamp){
                var read=stamp==DateTime.MinValue?null:Json().Deserialize<FamilyNames>(ReadShared(FamilyFile()));
                read=read??new FamilyNames();
                read.devices=read.devices??new string[0];
                read.accounts=read.accounts??new Dictionary<string,string>();
                read.accountOrder=read.accountOrder??new string[0];
                familyCache=read;
                familyStamp=stamp;
            }
        }catch{
            if(familyCache==null)familyCache=new FamilyNames();
        }
        return familyCache;
    }
    // The host sends its family.json with each sync answer; a computer keeps the copy it got.
    static void KeepFamily(object family){
        if(family==null)return;
        string text=Json().Serialize(family),current="";
        try{
            current=File.Exists(FamilyFile())?Json().Serialize(Json().Deserialize<FamilyNames>(ReadShared(FamilyFile()))):"";
        }catch{}
        if(text!=current)Atomic(FamilyFile(),text);
    }
    static string ReportAccount(string value) {
        string name=(value??"").Replace("（家长填写）","").Trim();
        foreach(var pair in Family().accounts)if(String.Equals(
            pair.Key,
            name,
            StringComparison.OrdinalIgnoreCase
        ))return pair.Value;
        return value;
    }
    static double Num(Dictionary<string,object>d,string key){
        try{
            return d.ContainsKey(key)?Convert.ToDouble(d[key]):0;
        }catch{
            return 0;
        }
    }
    static void Atomic(string file,string value) {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,value,new UTF8Encoding(false));
        try {
            if(File.Exists(file))File.Replace(temp,file,null);
            else File.Move(temp,file);
        }finally{
            if(File.Exists(temp))File.Delete(temp);
        }
    }
    static Dictionary<string,object> ReadMap(string file){
        return Map(Json().DeserializeObject(ReadShared(file)));
    }
    // The recorder replaces its status files every few seconds; a read that lands on the swap
    // fails with a sharing error. Retry briefly instead of failing the whole sync cycle.
    internal static string ReadShared(string file){
        for(int attempt=0;;attempt++)try{
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8,true))return reader.ReadToEnd();
        }catch(IOException){
            if(attempt>=4)throw;
            Thread.Sleep(40);
        }
    }
    static Config ReadConfig(){
        return Json().Deserialize<Config>(File.ReadAllText(Path.Combine(Root,"config.json")));
    }
    static bool Equal(string a,string b){
        if(a==null||b==null)return false;
        byte[]x=Encoding.UTF8.GetBytes(a),y=Encoding.UTF8.GetBytes(b);
        int diff=x.Length^y.Length;
        for(int i=0;i<Math.Min(x.Length,y.Length);i++)diff|=x[i]^y[i];
        return diff==0;
    }
    static string Fingerprint(X509Certificate cert){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace(
            "-",
            ""
        );
    }
    static bool VerifyCertificate(X509Certificate cert){
        if(cert==null||!Equal(Fingerprint(cert),C.Pin))return false;
        using(var x=new X509Certificate2(cert))return DateTime.UtcNow>=x.NotBefore.ToUniversalTime()
            &&DateTime.UtcNow<=x.NotAfter.ToUniversalTime();
    }
    static byte[] Exact(Stream s,int n){
        byte[] data=new byte[n];
        int offset=0;
        while(offset<n){
            int got=s.Read(data,offset,n-offset);
            if(got==0)throw new EndOfStreamException();
            offset+=got;
        }
        return data;
    }
    static object Receive(Stream s,int maximum){
        int n=BitConverter.ToInt32(Exact(s,4),0);
        if(n<=0||n>maximum)throw new IOException("Message exceeds limit");
        return Json().DeserializeObject(Encoding.UTF8.GetString(Exact(s,n)));
    }
    static void Send(Stream s,object obj,int max){
        byte[] data=Encoding.UTF8.GetBytes(Json().Serialize(obj));
        if(data.Length>max)throw new IOException("Message exceeds limit");
        byte[]length=BitConverter.GetBytes(data.Length);
        s.Write(length,0,4);
        s.Write(data,0,data.Length);
        s.Flush();
    }

    static int Main(string[] args) {
        try {
            Directory.CreateDirectory(Root);
            if(args.Length==2 && args[0]=="--browser-test"){
                BrowserMonitor.Tests(args[1]);
                ReportMergeTests();
                File.AppendAllText(
                    args[1],
                    "PASS: www canonicalization, contiguous report merging, unchanged duration, distinct video/window/gap boundaries.\r\n"
                );
                CoverageTests();
                HealthTests();
                File.AppendAllText(
                    args[1],
                    "PASS: monitor coverage intervals (extend, gap split, retention), persistent health warning timing.\r\n"
                );
                string limitRoot=Path.Combine(
                    Path.GetTempPath(),
                    "FamilyUsage-limit-test-"+Guid.NewGuid().ToString("N")
                );
                try{
                    UsageLimit.Tests(limitRoot);
                }finally{
                    try{
                        Directory.Delete(limitRoot,true);
                    }catch{}
                }
                File.AppendAllText(
                    args[1],
                    "PASS: YouTube daily limit (off, weekday/weekend, warn, block, grants, parent password, lockout).\r\n"
                );
                return 0;
            }
            if(args.Length==1 && args[0]=="--extension-origins"){
                foreach(string id in ExtensionIds)Console.WriteLine(ExtensionOrigin(id));
                return 0;
            }
            if(args.Length==4 && args[0]=="--confirm-parent")return ConfirmParentDialog(args[1],args[2],args[3]);
            if(args.Length==1 && args[0]=="--limits")return UsageLimit.Configure(Root);
            if(args.Length==2 && args[0]=="--join")return JoinDialog(args[1]);
            if(args.Length==1 && args[0]=="--panel")return PanelDialog();
            if(args.Length>=1 && args[0]=="--guard")return RunGuard(args.Skip(1).ToArray());
            if(args.Length==2 && args[0]=="--self-test")return SelfTest(args[1]);
            if(args.Length>0 && args[0].StartsWith("chrome-extension://"))return Native(args);
            if(args.Length==1 && args[0]=="--report"){
                OpenReport();
                return 0;
            }
            if(args.Length==2 && args[0]=="--preview"){
                WriteReport(args[1]);
                return 0;
            }
            C=ReadConfig();
            if(args.Length==1 && args[0]=="--add-computer")return AddComputerDialog();
            if(args.Length==1 && args[0]=="--once"){
                Cycle();
                return 0;
            }
            if(args.Length==1 && args[0]=="--serve") {
                bool created;
                using(Mutex m=new Mutex(true,"Local\\FamilyUsageSync",out created)) {
                    if(!created)return 0;
                    if(C.Role=="server") {
                        var thread=new Thread(Listen){IsBackground=true};
                        thread.Start();
                        if(!Listening.WaitOne(5000)||ListenError!=null)throw new IOException("主机监听未能启动",ListenError);
                        new Thread(AnswerDiscovery){IsBackground=true}.Start();
                    }
                    BrowserMonitor.Start(Root,C.Id);
                    StartGuardSupervisor();
                    var compacted=Stopwatch.StartNew();
                    while(true){
                        try{
                            Cycle();
                        }catch(Exception ex){
                            Status(false,ex.Message);
                            try{
                                WriteReport();
                            }catch{}
                        }
                        if(compacted.Elapsed>=TimeSpan.FromHours(1)){
                            TrimMemory();
                            compacted.Restart();
                        }
                        Thread.Sleep(15000);
                    }
                }
            }
            return 1;
        }catch(Exception ex){
            try{
                Status(false,ex.Message);
            }catch{}
            return 2;
        }
    }

    static int Native(string[] args) {
        if(!ExtensionIds.Any(id=>Equal(args[0],ExtensionOrigin(id))))return 3;
        int browserPid=BrowserMonitor.CallingBrowser();
        using(Stream input=Console.OpenStandardInput())using(Stream output=Console.OpenStandardOutput()) {
            while(true) {
                try {
                    var req=Map(Receive(input,Maximum));
                    string op=Str(req,"op");
                    if(op=="observePlayback"){
                        VisiblePlayback.Receive(Root,browserPid,Str(req,"client"),Json().Serialize(req["views"]));
                        Send(
                            output,
                            new{
                                ok=true,
                                computer=Environment.MachineName,
                                version=AppVersion,
                                protocol=NativeProtocol,
                                limit=UsageLimit.Current(Root)
                            },
                            1000000
                        );
                        continue;
                    }
                    if(op=="grantExtra") {
                        int minutes=(int)Num(req,"minutes");
                        if(minutes!=15&&minutes!=30&&minutes!=60)throw new Exception("Invalid minutes");
                        string error=UsageLimit.CheckPassword(Root,Str(req,"password"));
                        if(error==null)UsageLimit.Grant(Root,DateTime.Now.ToString("yyyy-MM-dd"),minutes);
                        Send(output,new{ok=error==null,error=error,limit=UsageLimit.Current(Root)},1000000);
                        break;
                    }
                    if(op=="limitStatus"){
                        Send(
                            output,
                            new{
                                ok=true,
                                computer=Environment.MachineName,
                                version=AppVersion,
                                protocol=NativeProtocol,
                                limit=UsageLimit.Current(Root)
                            },
                            1000000
                        );
                        break;
                    }
                    if(op=="observe") {
                        Send(output,new{ok=false,error="请重新加载 2.3.0 扩展以启用可见播放计时"},1000000);
                        continue;
                    }
                    if(op=="publish") {
                        var snapshot=Map(req["snapshot"]);
                        var device=Map(snapshot["device"]);
                        Guid id;
                        if(Str(snapshot,"format")!="youtube-usage-device-v1" || !Guid.TryParse(
                            Str(device,"id"),
                            out id
                            ) || !snapshot.ContainsKey("sessions"))throw new Exception("Invalid snapshot");
                        // The extension only supplies a snapshot. It cannot choose paths or commands.
                        using(var mutex=new Mutex(false,"Local\\FamilyUsageYouTubeSource")) {
                            bool held=false;
                            try {
                                try{
                                    held=mutex.WaitOne(10000);
                                }catch(AbandonedMutexException){
                                    held=true;
                                }
                                if(!held)throw new IOException("Source switch busy");
                                if(!File.Exists(Path.Combine(Root,"desktop-browser-mode.json")))Atomic(
                                    Path.Combine(Root,"youtube",id.ToString("N")+".json"),
                                    Json().Serialize(snapshot)
                                );
                            }finally{
                                if(held)mutex.ReleaseMutex();
                            }
                        }
                        Send(output,new {ok=true,computer=Environment.MachineName,status=LoadStatus()},1000000);
                    }else if(op=="report") {
                        OpenReport();
                        Send(output,new{ok=true},1000000);
                    }
                    else Send(output,new{ok=false,error="Unsupported request"},1000000);
                }catch(EndOfStreamException){
                    break;
                }
                catch(Exception ex){
                    Send(output,new{ok=false,error=ex.Message},1000000);
                }
                break;
            }
        }
        return 0;
    }
    static object LoadStatus(){
        try{
            return ReadMap(Path.Combine(Root,"status.json"));
        }catch{
            return new{ok=false,message="等待同步程序启动"};
        }
    }
    static void Status(bool ok,string message){
        Atomic(
            Path.Combine(Root,"status.json"),
            Json().Serialize(new{ok=ok,message=message,checkedAt=DateTime.UtcNow.ToString("o")})
        );
    }
    // A momentary browser status (e.g. typing in the address bar) is not a monitoring problem.
    const double BrowserWarningGraceMs=30000;
    static double NowMs(){
        return (DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds;
    }
    static Dictionary<string,object> Gather(bool recordCoverage=false) {
        string file=RobloxPath;
        object roblox=File.Exists(file)?Json().DeserializeObject(File.ReadAllText(file)):new object[0];
        bool desktop=File.Exists(Path.Combine(Root,"desktop-browser-mode.json"));
        List<object> youtube=new List<object>();
        string dir=Path.Combine(Root,desktop?"youtube-history":"youtube");
        if(Directory.Exists(dir))foreach(string f in Directory.GetFiles(dir,"*.json"))youtube.Add(ReadMap(f));
        if(desktop){
            var snapshot=BrowserMonitor.Snapshot(Root);
            if(snapshot!=null)youtube.Add(snapshot);
        }
        string browserFile=Path.Combine(Root,"browser-status.json");
        bool robloxOk=File.Exists(RobloxPath)
            &&DateTime.UtcNow-File.GetLastWriteTimeUtc(RobloxPath)<=TimeSpan.FromSeconds(30);
        bool videoOk=File.Exists(browserFile)
            &&DateTime.UtcNow-File.GetLastWriteTimeUtc(browserFile)<=TimeSpan.FromSeconds(15);
        double now=NowMs();
        if(recordCoverage)RecordCoverage(Path.Combine(Root,"coverage.json"),now,robloxOk,videoOk);
        var warnings=VisiblePlayback.Health(Root);
        if(!robloxOk)warnings.Add("Roblox 监控没有近期心跳，可能已停止；记录可能不完整");
        if(!videoOk)warnings.Add("视频监控没有近期心跳；记录可能不完整");
        var since=TrackSince(Path.Combine(Root,"health-since.json"),warnings,now,recordCoverage);
        if(videoOk) {
            var bs=ReadMap(browserFile);
            string message=Str(bs,"message");
            double started=Num(bs,"since"),at=Num(bs,"at");
            if(message.Contains("不完整")&&PersistentBrowserWarning(started,at)){
                warnings.Add(message);
                since[message]=started>0?started:at;
            }
        }
        var details=warnings.Distinct().Select(w=>(object)new Dictionary<string,object>{
            {"message",w},
            {"since",since.ContainsKey(w)?Epoch(since[w]):""}
        }).ToArray();
        object coverage=null;
        try{
            string c=Path.Combine(Root,"coverage.json");
            if(File.Exists(c))coverage=Json().DeserializeObject(File.ReadAllText(c));
        }catch{}
        object limit=null;
        try{
            limit=UsageLimit.Current(Root);
        }catch{}
        return new Dictionary<string,object>{
            {"roblox",roblox},
            {"youtube",youtube.ToArray()},
            {"health",warnings.Distinct().ToArray()},
            {"healthDetails",details},
            {"coverage",coverage},
            {"limit",limit},
            {"browserStatus",File.Exists(browserFile)?ReadMap(browserFile):null}
        };
    }
    // Old monitors did not report "since"; keep their behaviour (warn immediately).
    internal static bool PersistentBrowserWarning(double since,double at){
        return since<=0||at-since>=BrowserWarningGraceMs;
    }
    // Remembers when each warning first appeared; warnings that cleared are forgotten.
    // Only the long-running sync loop persists: one-off report processes see fewer warnings.
    internal static Dictionary<string,double> TrackSince(
        string file,
        List<string> current,
        double now,
        bool persist=true
    ) {
        var known=new Dictionary<string,double>();
        try{
            if(File.Exists(file))foreach(var pair in ReadMap(file))known[pair.Key]=Convert.ToDouble(pair.Value);
        }catch{}
        var result=new Dictionary<string,double>();
        foreach(string w in current.Distinct())result[w]=known.ContainsKey(w)&&known[w]<=now?known[w]:now;
        try{
            if(persist&&(result.Count!=known.Count||result.Any(p=>!known.ContainsKey(p.Key))))Atomic(
                file,
                Json().Serialize(result)
            );
        }catch(IOException){}
        return result;
    }
    class CoverageLog {
        public double since;
        public List<List<double>> roblox=new List<List<double>>(),video=new List<List<double>>();
    }
    const double CoverageJoinMs=45000,CoverageKeepMs=400.0*24*3600000;
    // Monitor-online intervals [start,end] in epoch ms, extended every sync cycle (~15 s).
    internal static void ExtendCoverage(List<List<double>> list,double now,bool ok) {
        list.RemoveAll(i=>i.Count!=2||i[1]<now-CoverageKeepMs);
        if(!ok)return;
        var last=list.LastOrDefault();
        if(last!=null&&now>=last[1]&&now-last[1]<=CoverageJoinMs)last[1]=now;
        else if(last==null||now>last[1])list.Add(new List<double>{now,now});
    }
    static void RecordCoverage(string file,double now,bool robloxOk,bool videoOk) {
        CoverageLog log=null;
        try{
            if(File.Exists(file))log=Json().Deserialize<CoverageLog>(File.ReadAllText(file));
        }catch{}
        if(log==null||log.roblox==null||log.video==null)log=new CoverageLog{since=now};
        ExtendCoverage(log.roblox,now,robloxOk);
        ExtendCoverage(log.video,now,videoOk);
        try{
            Atomic(file,Json().Serialize(log));
        }catch(IOException){}
    }
    static void CoverageTests() {
        var list=new List<List<double>>();
        ExtendCoverage(list,1000,true);
        ExtendCoverage(list,16000,true);
        ExtendCoverage(list,31000,true);
        Check(list.Count==1&&list[0][0]==1000&&list[0][1]==31000,"coverage extends across sync cycles");
        ExtendCoverage(list,46000,false);
        ExtendCoverage(list,200000,true);
        Check(list.Count==2&&list[1][0]==200000&&list[0][1]==31000,"coverage gap starts new interval");
        ExtendCoverage(list,100000,true);
        Check(list.Count==2,"clock moving backwards does not corrupt intervals");
        ExtendCoverage(list,CoverageKeepMs+100000,true);
        Check(list.Count==2&&list[0][0]==200000,"old coverage pruned");
    }
    static void HealthTests() {
        Check(
            !PersistentBrowserWarning(1000,30999)&&PersistentBrowserWarning(1000,31000)&&PersistentBrowserWarning(0,5),
            "browser warning needs 30 s persistence"
        );
        string file=Path.Combine(Path.GetTempPath(),"FamilyUsage-health-"+Guid.NewGuid().ToString("N")+".json");
        try {
            var first=TrackSince(file,new List<string>{"A","B"},1000);
            var later=TrackSince(file,new List<string>{"A"},5000);
            var back=TrackSince(file,new List<string>{"A","B"},9000);
            Check(
                first["A"]==1000&&later["A"]==1000&&!later.ContainsKey("B")&&back["B"]==9000,
                "warning start time kept until it clears"
            );
        } finally {
            if(File.Exists(file))File.Delete(file);
        }
    }
    // Stored device snapshots, keyed by file name. Loaded from disk once per process and then
    // kept current by Store(), so the sync loop does not re-parse every snapshot each cycle.
    static SortedDictionary<string,object> DeviceDocs;
    static readonly object DeviceLock=new object();
    static object[] AllDevices(){
        lock(DeviceLock){
            if(DeviceDocs==null){
                // Only a complete load is kept; if a file cannot be read the cycle fails as
                // before and the next one tries again.
                var docs=new SortedDictionary<string,object>(StringComparer.OrdinalIgnoreCase);
                string dir=Path.Combine(Root,"devices");
                if(Directory.Exists(dir))foreach(string f in Directory.GetFiles(
                    dir,
                    "*.json"
                ))docs[Path.GetFileName(f)]=ReadMap(f);
                DeviceDocs=docs;
            }
            return DeviceDocs.Values.ToArray();
        }
    }
    static void Store(string id,string computer,Dictionary<string,object> payload) {
        Guid parsed;
        if(!Guid.TryParse(id,out parsed))throw new Exception("Invalid device ID");
        if(!payload.ContainsKey("roblox")||!payload.ContainsKey("youtube"))throw new Exception("Missing records");
        var doc=new Dictionary<string,object>{
            {"id",id},
            {"computer",computer},
            {"receivedAt",DateTime.UtcNow.ToString("o")},
            {"payload",payload}
        };
        string name=parsed.ToString("N")+".json";
        lock(DeviceLock){
            AllDevices();
            Atomic(Path.Combine(Root,"devices",name),Json().Serialize(doc));
            DeviceDocs[name]=doc;
        }
    }
    static void Cycle() {
        if(C.Role=="server" && ListenError!=null)throw new IOException("主机监听已停止",ListenError);
        var payload=Gather(true);
        object[] aggregate;
        if(C.Role=="server") {
            lock(Gate){
                Store(C.Id,Environment.MachineName,payload);
                aggregate=AllDevices();
            }
        }
        else {
            var req=new {id=C.Id,token=C.Token,computer=Environment.MachineName,payload=payload};
            var response=Map(Exchange(req));
            if(!response.ContainsKey("ok")||!(bool)response["ok"])throw new Exception("主机拒绝配对，请检查配对文件。");
            aggregate=Items(response["devices"]).ToArray();
            // The client keeps the host's last answer so its report still works while the host is offline.
            Atomic(Path.Combine(Root,"aggregate.json"),Json().Serialize(aggregate));
            try{
                KeepFamily(response.ContainsKey("family")?Json().ConvertToType<FamilyNames>(response["family"]):null);
            }catch{}
            try{
                ConsiderUpdate(response.ContainsKey("update")?response["update"]:null,FetchUpdate,StartUpdateTask);
            }catch(Exception ex){
                UpdateLog("更新出错："+ex.Message);
            }
        }
        Status(true,"同步已完成");
        WriteReport(null,aggregate,payload);
    }
    // The sync loop allocates multi-megabyte strings every cycle. They live on the large
    // object heap, which .NET does not compact by default; over weeks the fragments kept
    // ~6.5 GB committed on a second PC. An hourly compacting collection returns that memory.
    internal static void TrimMemory(){
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
    }
    static object Exchange(object request) {
        Exception last=null;
        var names=new List<string>();
        if(!String.IsNullOrWhiteSpace(C.Host))names.Add(C.Host);
        if(C.Addresses!=null)names.AddRange(C.Addresses);
        foreach(string host in names.Distinct())try {
            using(TcpClient client=new TcpClient()) {
                var wait=client.BeginConnect(host,C.Port,null,null);
                try{
                    if(!wait.AsyncWaitHandle.WaitOne(2500))throw new IOException("连接主机超时");
                    client.EndConnect(wait);
                }finally{
                    wait.AsyncWaitHandle.Close();
                }
                client.ReceiveTimeout=10000;
                client.SendTimeout=10000;
                using(SslStream tls=new SslStream(
                    client.GetStream(),
                    false,
                    (sender,cert,chain,errors)=>VerifyCertificate(cert)
                )) {
                    tls.ReadTimeout=10000;
                    tls.WriteTimeout=10000;
                    tls.AuthenticateAsClient(C.Host,null,SslProtocols.Tls12,false);
                    Send(tls,request,Maximum);
                    return Receive(tls,Maximum);
                }
            }
        }catch(Exception ex){
            last=ex;
        }
        throw new IOException("暂时无法连接记录主机；本地记录会在恢复连接后自动同步。",last);
    }
    static void Listen() {
        try {
            var cert=new X509Certificate2(C.CertFile,C.CertPassword,X509KeyStorageFlags.Exportable);
            var listener=new TcpListener(IPAddress.Any,C.Port);
            listener.Start(8);
            Listening.Set();
            var slots=new Semaphore(8,8);
            while(true) {
                TcpClient client=listener.AcceptTcpClient();
                if(!slots.WaitOne(0)){
                    client.Close();
                    continue;
                }
                ThreadPool.QueueUserWorkItem(unused=>{
                    try{
                        Serve(client,cert);
                    }catch{}finally{
                        client.Close();
                        slots.Release();
                    }
                });
            }
        }catch(Exception ex){
            ListenError=ex;
            Listening.Set();
            Status(false,"主机监听失败："+ex.Message);
        }
    }

    static void Check(bool condition,string message){
        if(!condition)throw new Exception("TEST FAILED: "+message);
    }
    static int SelfTest(string directory) {
        Root=Path.GetFullPath(directory);
        C=ReadConfig();
        RobloxPath=Path.Combine(Root,"test-roblox.json");
        List<string> results=new List<string>();
        using(var m=new MemoryStream()){
            Send(m,new{title="中文标题"},1000);
            m.Position=0;
            Check(Str(Map(Receive(m,1000)),"title")=="中文标题","UTF8 framing");
        }
        results.Add("PASS UTF8 length-prefixed framing");
        var thread=new Thread(Listen){IsBackground=true};
        thread.Start();
        Check(Listening.WaitOne(5000)&&ListenError==null,"TLS listener");
        var peer=C.Peers[0];
        var empty=new Dictionary<string,object>{{"roblox",new object[0]},{"youtube",new object[0]}};
        var rejected=Map(Exchange(new{id=peer.Id,token="wrong",computer="test-peer",payload=empty}));
        Check(!(bool)rejected["ok"],"wrong token rejected");
        Check(AllDevices().Length==0,"rejected request stored nothing");
        results.Add("PASS wrong credentials rejected before storing records");
        string pin=C.Pin;
        C.Pin=new string('0',64);
        bool failed=false;
        try{
            Exchange(new{id=peer.Id,token=peer.Token,computer="test-peer",payload=empty});
        }catch{
            failed=true;
        }finally{
            C.Pin=pin;
        }
        Check(failed,"bad certificate pin rejected");
        results.Add("PASS wrong server certificate rejected");
        var accepted=Map(Exchange(new{id=peer.Id,token=peer.Token,computer="test-peer",payload=empty}));
        Check((bool)accepted["ok"],"valid TLS pairing");
        Exchange(new{id=peer.Id,token=peer.Token,computer="test-peer",payload=empty});
        Check(AllDevices().Length==1,"duplicate sync replaces");
        results.Add("PASS pinned TLS authenticated upload and replacement without duplicates");
        var session=new{
            Id="fixture",
            Computer="test-peer",
            Account="test",
            StartUtc=DateTime.UtcNow.AddSeconds(-30).ToString("o"),
            EndUtc=DateTime.UtcNow.ToString("o"),
            LastSeenUtc=DateTime.UtcNow.ToString("o"),
            Seconds=30,
            Status="ended"
        };
        var newer=new Dictionary<string,object>{{"roblox",new[]{session}},{"youtube",new object[0]}};
        Exchange(new{id=peer.Id,token=peer.Token,computer="test-peer",payload=newer});
        Check(Items(Map(Map(AllDevices()[0])["payload"])["roblox"]).Count()==1,"latest data replaces offline snapshot");
        results.Add("PASS later snapshot includes records collected between exchanges");
        Atomic(RobloxPath,"[]");
        Store(C.Id,"test-host",empty);
        Atomic(Path.Combine(Root,"aggregate.json"),Json().Serialize(AllDevices()));
        Status(true,"test");
        WriteReport();
        Func<Dictionary<string,object>> reportData=()=>{
            string text=File.ReadAllText(Path.Combine(Root,"report-data.js")).Trim();
            int at=text.IndexOf("usageReportUpdate(");
            Check(
                at>0&&text.Contains("usageReportRows")&&text.EndsWith(");"),
                "report data wrapper reloads pages from older versions"
            );
            return Map(Json().DeserializeObject(text.Substring(at+18,text.Length-at-20)));
        };
        Func<string> rowsNow=()=>{
            string text=File.ReadAllText(Path.Combine(Root,"report-rows.js")).Trim();
            Check(text.StartsWith("usageReportRows(")&&text.EndsWith(");"),"report rows wrapper");
            var args=Items(Json().DeserializeObject("["+text.Substring(16,text.Length-18)+"]")).ToArray();
            Check(Convert.ToString(args[0])==Str(reportData(),"rowsKey"),"report data names the current rows");
            return Convert.ToString(args[1]);
        };
        var data=reportData();
        Check(!data.ContainsKey("rows"),"records are not rewritten into the 15-second data file");
        string rowsHtml=rowsNow();
        Check(
            Items(data["devices"]).Count()==2
                &&rowsHtml.Contains("data-computer='test-peer'")
                &&rowsHtml.Contains("data-seconds='30'"),
            "two device totals"
        );
        Check(
            File.ReadAllText(Path.Combine(Root,"家庭使用记录.html")).Contains("<script src='report-data.js'>"),
            "report shell loads data file"
        );
        results.Add("PASS two-device merged report data and shell");
        // Rows are cached per device; a changed record must still reach the report.
        var rowsStamp=File.GetLastWriteTimeUtc(Path.Combine(Root,"report-rows.js"));
        Thread.Sleep(30);
        WriteReport();
        Check(
            rowsNow()==rowsHtml&&File.GetLastWriteTimeUtc(Path.Combine(Root,"report-rows.js"))==rowsStamp,
            "unchanged records give identical rows without rewriting them"
        );
        File.WriteAllText(Path.Combine(Root,"report-rows.js"),"usageReportRows(\"stale\",\"\");");
        WriteReport();
        Check(rowsNow()==rowsHtml,"rows rewritten after another process replaced the file");
        var later=new{
            Id="fixture2",
            Computer="test-peer",
            Account="second",
            StartUtc=DateTime.UtcNow.AddSeconds(-90).ToString("o"),
            EndUtc=DateTime.UtcNow.AddSeconds(-45).ToString("o"),
            LastSeenUtc=DateTime.UtcNow.AddSeconds(-45).ToString("o"),
            Seconds=45.0,
            Status="ended"
        };
        Exchange(new{
            id=peer.Id,
            token=peer.Token,
            computer="test-peer",
            payload=new Dictionary<string,object>{{"roblox",new object[]{session,later}},{"youtube",new object[0]}}
        });
        WriteReport();
        Check(
            rowsNow().Contains("data-seconds='45'")&&File.ReadAllText(Path.Combine(
                Root,
                "all-sessions.csv"
            )).Contains("45.0"),
            "changed records rebuild cached rows and CSV"
        );
        results.Add("PASS cached report rows rebuild when records change");
        // Only the last 90 days are reported; an unreadable start time is never hidden.
        var old=new{
            Id="fixture3",
            Computer="test-peer",
            Account="old",
            StartUtc=DateTime.UtcNow.AddDays(-120).ToString("o"),
            EndUtc=DateTime.UtcNow.AddDays(-120).AddSeconds(77).ToString("o"),
            LastSeenUtc=DateTime.UtcNow.AddDays(-120).AddSeconds(77).ToString("o"),
            Seconds=77.0,
            Status="ended"
        };
        var spanning=new{
            Id="fixture4",
            Computer="test-peer",
            Account="edge",
            StartUtc=DateTime.Today.AddDays(1-ReportDays).AddMinutes(-5).ToUniversalTime().ToString("o"),
            EndUtc=DateTime.Today.AddDays(1-ReportDays).AddMinutes(5).ToUniversalTime().ToString("o"),
            LastSeenUtc="",
            Seconds=600.0,
            Status="ended"
        };
        var broken=new{
            Id="fixture5",
            Computer="test-peer",
            Account="broken",
            StartUtc="",
            EndUtc="",
            LastSeenUtc="",
            Seconds=88.0,
            Status="timing_invalid"
        };
        Exchange(new{
            id=peer.Id,
            token=peer.Token,
            computer="test-peer",
            payload=new Dictionary<string,object>{
                {"roblox",new object[]{session,later,old,spanning,broken}},
                {"youtube",new object[0]}
            }
        });
        WriteReport();
        string windowed=rowsNow();
        Check(
            !windowed.Contains("data-seconds='77'")
                &&windowed.Contains("data-seconds='600'")
                &&windowed.Contains("时间异常")
                &&Num(
                reportData(),
                "windowStart"
            )>0,
            "report covers 90 days, keeps rows crossing the start and rows with unknown time"
        );
        results.Add("PASS report limited to the last 90 days without hiding unknown times");
        PairingSelfTest(results);
        UpdateSelfTest(results);
        SupervisorSelfTest(results);
        File.WriteAllLines(Path.Combine(Root,"test-results.txt"),results,Encoding.UTF8);
        return 0;
    }
    static void Serve(TcpClient client,X509Certificate2 cert) {
        client.ReceiveTimeout=10000;
        client.SendTimeout=10000;
        using(SslStream tls=new SslStream(client.GetStream(),false)) {
            tls.ReadTimeout=10000;
            tls.WriteTimeout=10000;
            tls.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
            var req=Map(Receive(tls,Maximum));
            if(ServePairing(tls,req))return;
            string id=Str(req,"id"),token=Str(req,"token");
            Peer peer=(C.Peers??new Peer[0]).FirstOrDefault(p=>Equal(p.Id,id)&&Equal(p.Token,token));
            if(peer==null){
                Send(tls,new{ok=false},Maximum);
                return;
            }
            string name=Str(req,"computer");
            if(name.Length<1||name.Length>80)throw new Exception("Invalid computer name");
            if(req.ContainsKey("update")){
                Send(tls,UpdateFiles(Str(req,"update")),Maximum);
                return;
            }
            lock(Gate) {
                Store(peer.Id,name,Map(req["payload"]));
                Send(tls,new{ok=true,devices=AllDevices(),update=OfferedUpdate(),family=Family()},Maximum);
            }
        }
    }

    static string H(object x){
        return WebUtility.HtmlEncode(Convert.ToString(x));
    }
    static string Csv(object x){
        string s=Convert.ToString(x)??"";
        string trim=s.TrimStart();
        if(trim.Length>0 && "=+-@".IndexOf(trim[0])>=0)s="'"+s;
        return "\""+s.Replace("\"","\"\"")+"\"";
    }
    static DateTime Time(string x){
        DateTime t;
        return DateTime.TryParse(
            x,
            null,
            System.Globalization.DateTimeStyles.RoundtripKind,
            out t
        )?t.ToUniversalTime():DateTime.MinValue;
    }
    static string When(string x){
        var t=Time(x);
        return t==DateTime.MinValue?"—":t.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }
    static string Epoch(object value){
        try{
            return new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(Convert.ToDouble(value)).ToString("o");
        }catch{
            return "";
        }
    }
    static string Duration(double seconds){
        seconds=Math.Max(0,seconds);
        if(seconds==0)return "0分钟";
        if(seconds<60)return "少于1分钟";
        int minutes=(int)(seconds/60),h=minutes/60,m=minutes%60;
        return (h>0?h+"小时":"")+(m>0?m+"分钟":"");
    }
    static string Asset(string name){
        using(var stream=typeof(FamilySync).Assembly.GetManifestResourceStream(name))using(var reader=new StreamReader(stream))return reader.ReadToEnd();
    }
    static string PageDescription(Dictionary<string,object> s) {
        string context=Str(s,"context");
        string page=context.Split('|').Last();
        if(page=="/")return "浏览 YouTube 首页";
        if(page=="/results")return "浏览 YouTube 搜索结果";
        if(page.StartsWith("/")&&page!="/watch"&&!page.StartsWith("/shorts/")&&!page.StartsWith("/live/"))return "浏览 YouTube 页面（非视频）";
        return "视频标题未取得（页面可能尚在加载）";
    }
    static List<Dictionary<string,object>> MergedYouTube(object sessions) {
        var result=new List<Dictionary<string,object>>();
        foreach(var original in Items(sessions).Select(Map).OrderBy(s=>Num(s,"start"))) {
            var current=new Dictionary<string,object>(original);
            current["segments"]=new List<object>{new Dictionary<string,object>{
                {"start",Epoch(original["start"])},
                {"end",original.ContainsKey("end")&&original["end"]!=null?Epoch(original["end"]):""},
                {"seconds",(Num(original,"ms")/1000).ToString(System.Globalization.CultureInfo.InvariantCulture)}
            }};
            var previous=result.LastOrDefault();
            string context=BrowserMonitor.CanonicalContext(Str(current,"context"));
            bool merge=previous!=null && !String.IsNullOrEmpty(context) && context==BrowserMonitor.CanonicalContext(Str(
                previous,
                "context"
            ))
                && Str(
                current,
                "browser"
            )==Str(previous,"browser") && Str(current,"mode")==Str(previous,"mode") && Str(previous,"status")=="ended"
                && previous.ContainsKey("end") && previous["end"]!=null && Num(
                current,
                "start"
            )-Num(previous,"end")>=0 && Num(current,"start")-Num(previous,"end")<=5000;
            if(merge) {
                previous["ms"]=Num(previous,"ms")+Num(current,"ms");
                ((List<object>)previous["segments"]).AddRange((List<object>)current["segments"]);
                previous["end"]=current.ContainsKey("end")?current["end"]:null;
                previous["status"]=Str(current,"status");
                if(current.ContainsKey("videos") && Items(current["videos"]).Any())previous["videos"]=current["videos"];
            }else result.Add(current);
        }
        return result;
    }
    static void ReportMergeTests() {
        Func<double,double,string,Dictionary<string,object>> row=(start,end,context)=>new Dictionary<string,object>{
            {"start",start},
            {"end",end},
            {"ms",end-start},
            {"context",context},
            {"browser","Chrome"},
            {"status","ended"}
        };
        var a=row(1000,2000,"1:2|youtube.com|videoA");
        var b=row(2000,5000,"1:2|www.youtube.com|videoA");
        var merged=MergedYouTube(new object[]{a,b});
        if(merged.Count!=1 || Num(
            merged[0],
            "ms"
            )!=4000 || Num(a,"ms")!=1000)throw new Exception("Report merge changed duration or source");
        if(MergedYouTube(new object[]{
            a,
            row(2000,3000,"1:2|youtube.com|videoB")
            }).Count!=2)throw new Exception("Different video merged");
        if(MergedYouTube(new object[]{
            a,
            row(2000,3000,"1:3|youtube.com|videoA")
            }).Count!=2)throw new Exception("Different window merged");
        var brief=MergedYouTube(new object[]{a,row(3000,4000,"1:2|youtube.com|videoA")});
        if(brief.Count!=1 || Num(
            brief[0],
            "ms"
            )!=2000 || Items(brief[0]["segments"]).Count()!=2)throw new Exception("Short gap added to duration");
        if(MergedYouTube(new object[]{
            a,
            row(8000,9000,"1:2|youtube.com|videoA")
            }).Count!=2)throw new Exception("Long gap merged");
    }
    static void OpenReport(){
        WriteReport();
        string file=Path.Combine(Root,"家庭使用记录.html");
        Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
    }
    // One rendered report row. Rows are rebuilt only when that device's records change:
    // the report is rewritten every sync cycle, but records change far less often.
    class ReportRow {
        public string Computer,Start,Csv,Html;
        public bool Invalid;
    }
    class DeviceRows {
        public string Key;
        public List<ReportRow> Rows;
    }
    class RenderedRows {
        public string Key,Csv,Json;
        public int Count;
        public Dictionary<string,int> Invalid;
    }
    static readonly Dictionary<string,DeviceRows> RowCache=new Dictionary<string,DeviceRows>();
    static RenderedRows RenderedCache;
    // Output path -> key of the content last written there by this process.
    static readonly Dictionary<string,string> Written=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    // Covers exactly what BuildRows reads. YouTube snapshots also carry exportedAt and daily
    // totals, which change every few seconds without changing any row.
    static string RecordsKey(string computer,Dictionary<string,object> payload){
        var youtube=Items(payload["youtube"]).Select(x=>{
            var snap=x as Dictionary<string,object>;
            return snap!=null&&snap.ContainsKey("sessions")?snap["sessions"]:x;
        }).ToArray();
        string text=computer+"\n"+Json().Serialize(new object[]{payload["roblox"],youtube});
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }
    // Written remembers what this process wrote and when; another process (the native host,
    // a one-off --report or an older version) may rewrite the same file, so a changed
    // timestamp means it must be written again.
    static void WriteIfChanged(string file,string key,Func<string> content){
        string last;
        if(Written.TryGetValue(
            file,
            out last
            )&&File.Exists(file)&&last==key+"|"+File.GetLastWriteTimeUtc(file).Ticks)return;
        Atomic(file,content());
        Written[file]=key+"|"+File.GetLastWriteTimeUtc(file).Ticks;
    }
    // The report covers the last 90 days, today included. Older YouTube sessions are moved to
    // archive files by the recorder (BrowserMonitor.Archive); nothing is deleted.
    internal const int ReportDays=90;
    static double WindowStart(){
        return (DateTime.Today.AddDays(1-ReportDays).ToUniversalTime()-new DateTime(
            1970,
            1,
            1,
            0,
            0,
            0,
            DateTimeKind.Utc
        )).TotalMilliseconds;
    }
    // Rows with an unreadable start time are kept: unknown is never hidden.
    static bool InWindow(Dictionary<string,object> row,double window){
        DateTime start=Time(Str(row,"start"));
        if(start==DateTime.MinValue)return true;
        DateTime end=Time(Str(row,"end"));
        DateTime last=end>start?end:start;
        return (last-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds>=window;
    }
    static List<ReportRow> BuildRows(string computer,Dictionary<string,object> payload,double window){
        var rows=new List<ReportRow>();
        Action<Dictionary<string,object>> add=row=>{
            if(InWindow(row,window))rows.Add(RenderRow(row));
        };
        foreach(object item in Items(payload["roblox"])) {
            var s=Map(item);
            double seconds=Num(s,"Seconds");
            DateTime start=Time(Str(s,"StartUtc"));
            DateTime end=Time(Str(s,"EndUtc"));
            bool invalid=Str(s,"Status")=="timing_invalid" || (!String.IsNullOrEmpty(Str(s,"EndUtc")) && end<start);
            if(invalid){
                seconds=0;
                end=DateTime.MinValue;
            }else if(end==DateTime.MinValue)end=Time(Str(s,"LastSeenUtc"));
            add(new Dictionary<string,object>{
                {"computer",computer},
                {"app","Roblox"},
                {"start",Str(s,"StartUtc")},
                {"end",end==DateTime.MinValue?"":end.ToString("o")},
                {"seconds",invalid?(object)null:seconds},
                {"status",invalid?"timing_invalid":Str(s,"Status")},
                {"detail",ReportAccount(Str(s,"Account"))}
            });
        }
        foreach(object item in Items(payload["youtube"])) {
            var snap=Map(item);
            foreach(object entry in MergedYouTube(snap["sessions"])) {
                var s=Map(entry);
                string titles=s.ContainsKey("videos")?String.Join(
                    "\n",
                    Items(s["videos"]).Select(v=>BrowserMonitor.CleanTitle(Str(
                        Map(v),
                        "title"
                    ))).Where(t=>!String.IsNullOrWhiteSpace(t))
                ):"";
                if(String.IsNullOrWhiteSpace(titles))titles=PageDescription(s);
                if(Str(s,"mode")=="estimated_page")titles="【估算：前台页面停留，播放状态未确认】\n"+titles;
                string browser=Str(s,"browser");
                if(String.IsNullOrEmpty(browser))browser="Chrome（扩展历史）";
                add(new Dictionary<string,object>{
                    {"computer",computer},
                    {"app","YouTube · "+browser},
                    {"start",Epoch(s["start"])},
                    {"end",s.ContainsKey("end")&&s["end"]!=null?Epoch(s["end"]):""},
                    {"seconds",Num(s,"ms")/1000},
                    {"segments",s["segments"]},
                    {"status",Str(s,"status")},
                    {"detail",titles}
                });
            }
        }
        return rows;
    }
    static ReportRow RenderRow(Dictionary<string,object> row){
        string csv=String.Join(
            ",",
            new[]{
                Csv(row["computer"]),
                Csv(row["app"]),
                Csv(row["start"]),
                Csv(row["end"]),
                row["seconds"]==null?"":Num(row,"seconds").ToString(
                    "0.0",
                    System.Globalization.CultureInfo.InvariantCulture
                ),
                Csv(row["status"]),
                Csv(row["detail"])
            }
        );
        string status=Str(row,"status");
        string label=status=="ended"?"已结束":status=="running"?"尚未确认退出":status=="snapshot"?"截至同步时的记录":status=="locked"?"锁屏停止":"中断或结束未知";
        if(status=="timing_invalid")label="时间异常，待本机日志恢复";
        if(status=="recovered_from_event")label="按退出事件日志恢复（近似）";
        if(status=="ended_last_confirmed")label="已结束，仅计最后确认时长";
        if(row.ContainsKey("segments")&&Items(row["segments"]).Count()>1)label+=" · 合并 "
            +Items(row["segments"]).Count()
            +" 段";
        string html="<tr data-segments='"
            +(row.ContainsKey("segments")?H(Json().Serialize(row["segments"])):"")
            +"' data-start='"
            +H(row["start"])
            +"' data-end='"
            +H(row["end"])
            +"' data-seconds='"
            +(row["seconds"]==null?"":Num(
            row,
            "seconds"
            ).ToString(System.Globalization.CultureInfo.InvariantCulture))
        +"' data-computer='"
            +H(row["computer"])
            +"' data-app='"
            +H(row["app"])
            +"'><td>"
            +H(row["computer"])
            +"</td><td>"
            +H(row["app"])
            +"</td><td class='time'>"
            +H(When(Str(
            row,
            "start"
        )))+"</td><td class='time'>"+H(When(Str(
            row,
            "end"
        )))+"</td><td class='duration'>"+(row["seconds"]==null?"未知":Duration(Num(
            row,
            "seconds"
        )))
            +"</td><td class='continuous'></td><td class='status "
            +(status=="timing_invalid"?"warning":"")
            +"'>"
            +label
            +"</td><td class='titles'>"
            +H(row["detail"]).Replace(
            "\n",
            "<br>"
        )+"</td></tr>";
        return new ReportRow{
            Computer=Str(row,"computer"),
            Start=Str(row,"start"),
            Csv=csv,
            Html=html,
            Invalid=status=="timing_invalid"
        };
    }
    static RenderedRows RenderAll(List<Dictionary<string,object>> combined,double window){
        var keys=new List<string>();
        var sets=new List<List<ReportRow>>();
        var seen=new HashSet<string>();
        foreach(var device in combined){
            string id=Str(device,"id"),computer=Str(device,"computer");
            var payload=Map(device["payload"]);
            string key=RecordsKey(computer,payload)+"|"+window;
            DeviceRows cached;
            if(!RowCache.TryGetValue(id,out cached)||cached.Key!=key)RowCache[id]=cached=new DeviceRows{
                Key=key,
                Rows=BuildRows(computer,payload,window)
            };
            seen.Add(id);
            keys.Add(id+"="+key);
            sets.Add(cached.Rows);
        }
        foreach(string stale in RowCache.Keys.Where(k=>!seen.Contains(k)).ToList())RowCache.Remove(stale);
        string all=String.Join("\n",keys);
        if(RenderedCache!=null&&RenderedCache.Key==all)return RenderedCache;
        var rows=sets.SelectMany(r=>r).OrderByDescending(r=>r.Start).ToList();
        var table=new StringBuilder();
        var csv=new StringBuilder("computer,app,start_utc,end_or_last_confirmed_utc,duration_seconds,status,account_or_titles\r\n");
        foreach(var row in rows){
            csv.AppendLine(row.Csv);
            table.Append(row.Html);
        }
        var invalid=new Dictionary<string,int>();
        foreach(var row in rows.Where(r=>r.Invalid)){
            int n;
            invalid.TryGetValue(row.Computer,out n);
            invalid[row.Computer]=n+1;
        }
        return RenderedCache=new RenderedRows{
            Key=all,
            Csv=csv.ToString(),
            Json=Json().Serialize(table.ToString()),
            Count=rows.Count,
            Invalid=invalid
        };
    }
    // devices/localPayload come from the sync cycle when it already holds them; one-off
    // callers (--report, --preview, the browser's report button) load them here.
    static void WriteReport(
        string outputDirectory=null,
        object[] devices=null,
        Dictionary<string,object> localPayload=null
    ) {
        C=C??ReadConfig();
        if(devices==null){
            string cache=Path.Combine(Root,"aggregate.json");
            if(C.Role=="server")devices=AllDevices();
            else devices=File.Exists(cache)?(object[])Json().DeserializeObject(File.ReadAllText(cache)):new object[0];
        }
        if(localPayload==null)localPayload=Gather();
        // Always show the freshest local records, even while the host is offline.
        var combined=devices.Select(Map).Where(d=>Str(d,"id")!=C.Id).ToList();
        combined.Add(new Dictionary<string,object>{
            {"id",C.Id},
            {"computer",Environment.MachineName},
            {"receivedAt",DateTime.UtcNow.ToString("o")},
            {"payload",localPayload}
        });
        double window=WindowStart();
        var rendered=RenderAll(combined,window);
        var deviceInfo=new List<object>();
        foreach(var device in combined) {
            string computer=Str(device,"computer");
            var payload=Map(device["payload"]);
            // Structured health for the report panel; older peers only send plain messages.
            var health=new List<object>();
            if(payload.ContainsKey("healthDetails")&&payload["healthDetails"]!=null)health.AddRange(Items(payload["healthDetails"]));
            else if(payload.ContainsKey("health"))health.AddRange(Items(payload["health"]).Select(x=>(object)new Dictionary<string,object>{
                {"message",Convert.ToString(x)},
                {"since",""}
            }));
            else health.Add(new Dictionary<string,object>{{"message","尚未提供新版监控健康状态，记录完整性未确认"},{"since",""}});
            if(DateTime.UtcNow-Time(Str(device,"receivedAt"))>=TimeSpan.FromMinutes(2))health.Insert(
                0,
                new Dictionary<string,object>{
                    {"message","超过 2 分钟未同步，当前显示缓存；记录可能不完整"},
                    {"since",Str(device,"receivedAt")}
                }
            );
            int unknown;
            rendered.Invalid.TryGetValue(computer,out unknown);
            if(unknown>0)health.Add(new Dictionary<string,object>{{"message",unknown+" 条时间异常，尚未计入用时"},{"since",""}});
            deviceInfo.Add(new Dictionary<string,object>{
                {"computer",computer},
                {"receivedAt",Str(device,"receivedAt")},
                {"local",Str(device,"id")==C.Id},
                {"health",health},
                {"coverage",payload.ContainsKey("coverage")?payload["coverage"]:null},
                {"limit",payload.ContainsKey("limit")?payload["limit"]:null}
            });
        }
        // The page is a static shell. report-data.js (small: status, health, coverage) is
        // re-loaded every 15 s and applied in place; the records (megabytes) go to
        // report-rows.js, rewritten only when they change and fetched by the page only for a
        // new rowsKey. A page from an older version has no usageReportRows and reloads itself.
        var data=new Dictionary<string,object>{
            {"generatedAt",NowMs()},
            {"computer",Environment.MachineName},
            {"devices",deviceInfo},
            {"rowCount",rendered.Count},
            {"windowStart",window},
            {"rowsKey",rendered.Key},
            {"family",Family()}
        };
        string head=Json().Serialize(data);
        string directory=outputDirectory??Root;
        WriteIfChanged(Path.Combine(directory,"all-sessions.csv"),rendered.Key,()=>"﻿"+rendered.Csv);
        WriteIfChanged(
            Path.Combine(directory,"report-rows.js"),
            rendered.Key,
            ()=>"usageReportRows("+Json().Serialize(rendered.Key)+","+rendered.Json+");\n"
        );
        Atomic(
            Path.Combine(directory,"report-data.js"),
            "if(typeof usageReportUpdate!=='function'||typeof usageReportRows!=='function'){try{var t=+sessionStorage.getItem('usageReload')||0;if(Date.now()-t>10000){sessionStorage.setItem('usageReload',String(Date.now()));location.reload();}}catch(e){}}else usageReportUpdate("
                +head
                +");\n"
        );
        WriteIfChanged(Path.Combine(directory,"家庭使用记录.html"),"shell",ReportShell);
    }
    static string ReportShell() {
        return "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>家庭使用记录</title><style>"
            +Asset("report.css")
            +"</style></head><body><main>"
            +"<div id='staleReport' class='health-warning' hidden>记录可能不完整：报告已超过 60 秒未更新，请检查同步程序是否仍在运行。</div>"
            +"<header><div><h1>家庭使用记录</h1><p class='muted'>正在加载记录…</p></div></header><div id='overviewHost'></div>"
            +"<div class='section-head'><h2>电脑用时</h2></div><section class='cards'></section>"
            +"<div class='section-head'><div><h2>使用记录</h2></div><a class='export' href='all-sessions.csv' download>导出全部 CSV ↗</a></div><div class='toolbar'><label>日期范围 <select id='period'><option value='today'>今天</option><option value='yesterday'>昨天</option><option value='week'>近7天</option><option value='month'>近30天</option><option value='year'>今年</option><option value='all'>全部历史</option><option value='custom'>自定义</option></select></label><label>电脑 <select id='computer'><option value=''>全部电脑</option></select></label><label>应用 <select id='app'><option value=''>全部应用</option><option>Roblox</option><option>YouTube</option></select></label><label>从 <input id='day' type='date'><input id='timeFrom' type='time' aria-label='开始时间'></label><label>至 <input id='toDay' type='date'><input id='timeTo' type='time' aria-label='结束时间'></label><label>连续间隔 <select id='gap'><option value='30'>少于30秒</option><option value='60' selected>少于1分钟</option><option value='120'>少于2分钟</option></select></label><label>时长超过 <input id='minMinutes' type='number' min='0' max='30' step='0.1' value='10' aria-label='连续使用最低分钟数'> 分钟（0显示全部）</label><label>搜索 <input id='query' type='search' placeholder='账号、视频标题或状态'></label></div>"
            +"<section class='selection-summary' aria-live='polite'><strong>所选范围汇总</strong><div id='selectionTotals'>正在计算…</div><small id='selectionNote'></small></section><div id='continuousBlocks'></div>"
            +"<details id='rawDetails'><summary>未归类记录：时间未知或零时长</summary><div class='table'><table><thead><tr><th>电脑</th><th>应用</th><th>开始时间</th><th>结束 / 最后确认</th><th>用时</th><th>连续观看 / 游戏时间</th><th>状态</th><th>账号 / 页面内容</th></tr></thead><tbody></tbody></table><div id='empty' class='empty' hidden>没有符合筛选条件的记录</div></div><div class='table-foot'><span id='count'></span><span>每 15 秒自动更新 · 无需刷新页面</span></div></details>"
            +"</main><script>"+Asset("report.js")+"</script><script src='report-data.js'></script></body></html>";
    }
}
