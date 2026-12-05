using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Updates pushed by the record host over the existing pinned TLS sync channel, so computers no
// longer need the shared folder.
//
// Host: 安装陪伴时光.cmd (Setup.ps1) copies the tested files into %ProgramFiles%\FamilyUsageSync\update
// with a manifest.json (id, files with SHA-256). Only what the parent installed on the host is
// offered, never the working folder. Each sync answer carries the small manifest.
// Client: when the manifest id is new, it asks for the files once (about 0.4 MB), checks every
// hash, writes them to update-staging and starts the scheduled task FamilyUsageUpdate-<SID>.
// That task (registered by an administrator, runs elevated without a prompt) runs
// Apply-Update.ps1, which checks the hashes again, copies the files to C:\FamilyUsage and runs
// Setup.ps1 -Unattended (Repair-Monitors.ps1 on clients older than 2.5). The host offers a
// version only after the parent pushed it from the 陪伴时光 window (ReleaseUpdate). The update waits while Roblox is running, and a failed attempt is retried
// at most once an hour.
partial class FamilySync {
    internal static string UpdateRoot=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "FamilyUsageSync",
        "update"
    );
    static readonly Regex UpdatePath=new Regex(@"^(FamilySync\\[^\\/:*?""<>|]+|RobloxGuardV2\\[^\\/:*?""<>|]+|YouTubeUsage\\extension\\[^\\/:*?""<>|]+|使用说明\.md)$");
    static Dictionary<string,object> manifestCache;
    static DateTime manifestTime;
    static string lastUpdateTry;
    static DateTime lastUpdateAt;

    internal static bool SafeUpdatePath(string path){
        return !String.IsNullOrEmpty(path)
            &&UpdatePath.IsMatch(path)
            &&!path.Split('\\').Any(p=>p=="."||p==".."||p.Trim().Length==0);
    }
    static string Sha256(byte[] data){
        using(var sha=SHA256.Create())return Hex(sha.ComputeHash(data));
    }
    // Host: the manifest offered to computers, or null when the host has none.
    internal static Dictionary<string,object> UpdateManifest(){
        string file=Path.Combine(UpdateRoot,"manifest.json");
        try{
            if(!File.Exists(file))return null;
            var time=File.GetLastWriteTimeUtc(file);
            if(manifestCache==null||time!=manifestTime){
                var doc=Map(Json().DeserializeObject(ReadShared(file)));
                if(Str(
                    doc,
                    "id"
                    ).Length!=64||Items(doc.ContainsKey("files")?doc["files"]:null).Any(f=>!SafeUpdatePath(Str(
                        Map(f),
                        "path"
                ))))return null;
                manifestCache=doc;
                manifestTime=time;
            }
            return manifestCache;
        }catch{
            return null;
        }
    }
    // Host: a version installed here is offered to the other computers only after the parent
    // checked it on the host and clicked 推送给其他电脑 in the 陪伴时光 window, which writes
    // the manifest id into update-released.json (the parent's own data folder, no admin needed).
    static string ReleasedFile(){
        return Path.Combine(Root,"update-released.json");
    }
    internal static string ReleasedId(){
        try{
            return Str(Map(Json().DeserializeObject(ReadShared(ReleasedFile()))),"id");
        }catch{
            return "";
        }
    }
    internal static void ReleaseUpdate(string id){
        Atomic(ReleasedFile(),Json().Serialize(new{id=id,at=DateTime.UtcNow.ToString("o")}));
    }
    internal static Dictionary<string,object> OfferedUpdate(){
        var manifest=UpdateManifest();
        return manifest!=null&&Equal(Str(manifest,"id"),ReleasedId())?manifest:null;
    }
    // Host: answer a paired computer's request for the files of the current update.
    static object UpdateFiles(string id){
        var manifest=OfferedUpdate();
        if(manifest==null||!Equal(Str(manifest,"id"),id))return new{ok=false,message="主机上的更新已变化"};
        var files=new List<object>();
        foreach(var f in Items(manifest["files"]).Select(Map)){
            byte[] data=File.ReadAllBytes(Path.Combine(UpdateRoot,Str(f,"path")));
            if(!Equal(Sha256(data),Str(f,"sha256")))return new{ok=false,message="主机上的更新文件不完整"};
            files.Add(new{path=Str(f,"path"),sha256=Str(f,"sha256"),data=Convert.ToBase64String(data)});
        }
        return new{ok=true,id=id,files=files};
    }

    static string StagingDir(){
        return Path.Combine(Root,"update-staging");
    }
    static string AppliedId(){
        try{
            return Str(Map(Json().DeserializeObject(ReadShared(Path.Combine(Root,"update-applied.json")))),"id");
        }catch{
            return "";
        }
    }
    internal static void UpdateLog(string message){
        try{
            string file=Path.Combine(Root,"update-log.txt");
            if(File.Exists(file)&&new FileInfo(file).Length>200000)File.Delete(file);
            File.AppendAllText(file,DateTime.Now.ToString("s")+" "+message+"\r\n",Encoding.UTF8);
        }catch{}
    }
    // Client: called after each successful sync with the manifest from the host's answer.
    // Returns what it did, for the self-test.
    internal static string ConsiderUpdate(object offered,Func<string,Dictionary<string,object>> fetch,Func<bool> apply){
        if(C.Role=="server"||offered==null)return "none";
        var manifest=Map(offered);
        string id=Str(manifest,"id");
        if(id.Length!=64||Equal(id,AppliedId()))return "current";
        // The last attempt is kept on disk: a failed apply restarts this program (rollback), and
        // an in-memory throttle would then start the same failing update again at once.
        string attempt=Path.Combine(Root,"update-attempt.json");
        if(lastUpdateTry==null){
            try{
                var a=Map(Json().DeserializeObject(ReadShared(attempt)));
                lastUpdateAt=DateTime.Parse(
                    Str(a,"at"),
                    null,
                    System.Globalization.DateTimeStyles.RoundtripKind
                ).ToUniversalTime();
                lastUpdateTry=Str(a,"id");
            }catch{}
        }
        if(lastUpdateTry==id&&DateTime.UtcNow-lastUpdateAt<TimeSpan.FromHours(1))return "waiting";
        if(Process.GetProcessesByName("RobloxPlayerBeta").Length>0)return "roblox";
        lastUpdateTry=id;
        lastUpdateAt=DateTime.UtcNow;
        Atomic(attempt,Json().Serialize(new{id=id,at=lastUpdateAt.ToString("o")}));
        string staged=Path.Combine(StagingDir(),"manifest.json");
        bool ready=false;
        try{
            ready=File.Exists(staged)&&Equal(Str(Map(Json().DeserializeObject(ReadShared(staged))),"id"),id);
        }catch{}
        if(!ready){
            var reply=fetch(id);
            if(reply==null||!reply.ContainsKey("ok")||!(reply["ok"] is bool)||!(bool)reply["ok"]){
                UpdateLog("下载更新失败："+Str(reply??new Dictionary<string,object>(),"message"));
                return "fetch-failed";
            }
            var files=Items(reply["files"]).Select(Map).ToList();
            var wanted=Items(manifest["files"]).Select(Map).ToDictionary(f=>Str(f,"path"),f=>Str(f,"sha256"));
            if(files.Count!=wanted.Count){
                UpdateLog("更新文件数量不对");
                return "bad";
            }
            string dir=StagingDir();
            if(Directory.Exists(dir))Directory.Delete(dir,true);
            foreach(var f in files){
                string path=Str(f,"path");
                byte[] data=Convert.FromBase64String(Str(f,"data"));
                string hash;
                if(!SafeUpdatePath(path)||!wanted.TryGetValue(path,out hash)||!Equal(Sha256(data),hash)||!Equal(
                    Str(f,"sha256"),
                    hash
                )){
                    UpdateLog("更新文件校验失败："+path);
                    if(Directory.Exists(dir))Directory.Delete(dir,true);
                    return "bad";
                }
                string to=Path.Combine(dir,path);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.WriteAllBytes(to,data);
            }
            // The manifest goes last: its presence means every file is in place.
            Atomic(staged,Json().Serialize(manifest));
            UpdateLog("已下载主机的更新 "+id.Substring(0,12));
        }
        if(!apply()){
            UpdateLog("无法启动更新任务 FamilyUsageUpdate。请在这台电脑上运行一次记录主机共享文件夹里的 安装陪伴时光.cmd。");
            return "no-task";
        }
        UpdateLog("已启动更新任务");
        return "started";
    }
    static Dictionary<string,object> FetchUpdate(string id){
        return Map(Exchange(new{id=C.Id,token=C.Token,computer=Environment.MachineName,update=id}));
    }
    static bool StartUpdateTask(){
        string task="FamilyUsageUpdate-"+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        var info=new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory,"schtasks.exe"),
            "/run /tn \""+task+"\""
        ){UseShellExecute=false,CreateNoWindow=true};
        using(var p=Process.Start(info)){
            p.WaitForExit(15000);
            return p.HasExited&&p.ExitCode==0;
        }
    }

    // Runs inside SelfTest after the pairing test: host and client in one process.
    static void UpdateSelfTest(List<string> results){
        string saved=UpdateRoot;
        UpdateRoot=Path.Combine(Root,"host-update");
        try{
            Check(
                SafeUpdatePath(@"FamilySync\FamilySync.exe")
                    &&SafeUpdatePath(@"YouTubeUsage\extension\worker.js")
                    &&SafeUpdatePath("使用说明.md"),
                "update paths allowed"
            );
            Check(
                !SafeUpdatePath(@"FamilySync\..\x.exe")
                    &&!SafeUpdatePath(@"C:\x.exe")
                    &&!SafeUpdatePath(@"Windows\x.exe")
                    &&!SafeUpdatePath(@"FamilySync\a\b.exe")
                    &&!SafeUpdatePath(@"FamilySync\.."),
                "update paths outside the bundle refused"
            );
            Check(UpdateManifest()==null,"no manifest means no update");
            var bytes=new Dictionary<string,byte[]>{
                {@"FamilySync\FamilySync.exe",Encoding.UTF8.GetBytes("new exe")},
                {@"YouTubeUsage\extension\worker.js",Encoding.UTF8.GetBytes("new worker")}
            };
            var list=new List<object>();
            foreach(var b in bytes){
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(UpdateRoot,b.Key)));
                File.WriteAllBytes(Path.Combine(UpdateRoot,b.Key),b.Value);
                list.Add(new Dictionary<string,object>{
                    {"path",b.Key},
                    {"sha256",Sha256(b.Value)},
                    {"size",b.Value.Length}
                });
            }
            string id=Sha256(Encoding.UTF8.GetBytes("test-update-1"));
            File.WriteAllText(
                Path.Combine(UpdateRoot,"manifest.json"),
                Json().Serialize(new Dictionary<string,object>{{"id",id},{"files",list}})
            );
            var manifest=UpdateManifest();
            Check(manifest!=null&&Str(manifest,"id")==id,"host reads its manifest");
            var peer=C.Peers[0];
            var empty=new Dictionary<string,object>{{"roblox",new object[0]},{"youtube",new object[0]}};
            try{
                File.Delete(ReleasedFile());
            }catch{}
            var held=Map(Exchange(new{id=peer.Id,token=peer.Token,computer="update-peer",payload=empty}));
            Check(
                held["update"]==null&&!(bool)Map(Exchange(new{
                    id=peer.Id,
                    token=peer.Token,
                    computer="update-peer",
                    update=id
                }))["ok"],
                "an update not yet pushed by the parent is not offered"
            );
            ReleaseUpdate(id);
            var sync=Map(Exchange(new{id=peer.Id,token=peer.Token,computer="update-peer",payload=empty}));
            Check(sync.ContainsKey("update")&&Str(Map(sync["update"]),"id")==id,"sync answer carries the manifest");
            Check(
                !(bool)Map(Exchange(new{id=peer.Id,token="wrong",computer="update-peer",update=id}))["ok"],
                "update files refused without the token"
            );
            Check(
                !(bool)Map(Exchange(new{
                    id=peer.Id,
                    token=peer.Token,
                    computer="update-peer",
                    update=new string('0',64)
                }))["ok"],
                "stale update id refused"
            );
            // Pretend to be the client from here on.
            string role=C.Role,myId=C.Id,myToken=C.Token;
            C.Role="client";
            C.Id=peer.Id;
            C.Token=peer.Token;
            try{
                int applied=0;
                Func<bool> apply=()=>{
                    applied++;
                    return true;
                };
                Check(
                    ConsiderUpdate(sync["update"],FetchUpdate,apply)=="started"&&applied==1,
                    "client downloads and starts the update"
                );
                Check(
                    File.ReadAllText(Path.Combine(
                        StagingDir(),
                        @"YouTubeUsage\extension\worker.js"
                    ))=="new worker"&&File.Exists(Path.Combine(StagingDir(),"manifest.json")),
                    "staged files match the host"
                );
                Check(
                    ConsiderUpdate(sync["update"],FetchUpdate,apply)=="waiting"&&applied==1,
                    "no second attempt within the hour"
                );
                lastUpdateTry=null; // as after a restart (rollback restarts the program)
                Check(
                    ConsiderUpdate(sync["update"],FetchUpdate,apply)=="waiting"&&applied==1,
                    "the hour also holds across a restart"
                );
                File.WriteAllText(Path.Combine(Root,"update-applied.json"),Json().Serialize(new{id=id}));
                Check(ConsiderUpdate(sync["update"],FetchUpdate,apply)=="current","applied update not fetched again");
                lastUpdateTry=null;
                File.Delete(Path.Combine(Root,"update-attempt.json"));
                File.Delete(Path.Combine(Root,"update-applied.json"));
                Directory.Delete(StagingDir(),true);
                Func<string,Dictionary<string,object>> tampered=x=>{
                    var reply=FetchUpdate(x);
                    var first=Map(Items(reply["files"]).First());
                    first["data"]=Convert.ToBase64String(Encoding.UTF8.GetBytes("evil"));
                    return reply;
                };
                Check(
                    ConsiderUpdate(sync["update"],tampered,apply)=="bad"&&applied==1&&!Directory.Exists(StagingDir()),
                    "file with a wrong hash refused and nothing staged"
                );
            }finally{
                C.Role=role;
                C.Id=myId;
                C.Token=myToken;
            }
            results.Add("PASS host-pushed update: manifest in sync answer, token required, hashes checked, one try per hour");
        }finally{
            UpdateRoot=saved;
            manifestCache=null;
        }
    }
}
