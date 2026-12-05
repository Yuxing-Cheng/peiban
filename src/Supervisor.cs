using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

// The Roblox monitor (Guard.cs) runs inside FamilySync.exe as "--guard". The background agent
// (--serve) keeps it running: every few seconds, if no monitor holds its mutex, it starts one.
// A parent who exits the monitor with the password leaves a marker, and the monitor then stays
// off until the agent starts again (the next logon), as before. Not tamper-proof: anyone on the
// shared account can still end both processes.
partial class FamilySync {
    static int RunGuard(string[] args){
        int code=2;
        var thread=new Thread(()=>{
            code=Guard.Main(args);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;
    }

    internal static bool GuardRunningNow(){
        Mutex m;
        if(!Mutex.TryOpenExisting(Guard.MutexName,out m))return false;
        m.Dispose();
        return true;
    }

    // Starts the monitor unless one is running, the parent stopped it, or no password is set.
    // At most 5 starts in 10 minutes, so a monitor that keeps failing does not flash dialogs.
    internal static bool StartGuardIfNeeded(Queue<DateTime> starts){
        if(GuardRunningNow()||File.Exists(Guard.StopMarker)||!Guard.PasswordReady)return false;
        var now=DateTime.UtcNow;
        while(starts.Count>0&&(now-starts.Peek()).TotalMinutes>=10)starts.Dequeue();
        if(starts.Count>=5)return false;
        starts.Enqueue(now);
        var exe=Process.GetCurrentProcess().MainModule.FileName;
        Process.Start(new ProcessStartInfo(exe,"--guard --supervised"){
            UseShellExecute=false,
            CreateNoWindow=true
        }).Dispose();
        return true;
    }

    // Never starts a real monitor: each case returns before Process.Start.
    static void SupervisorSelfTest(List<string> results){
        bool created;
        using(var held=new Mutex(true,Guard.MutexName,out created)){
            Check(GuardRunningNow(),"guard mutex seen as running");
            var starts=new Queue<DateTime>();
            Check(!StartGuardIfNeeded(starts)&&starts.Count==0,"no second monitor while one runs");
            if(created)held.ReleaseMutex();
        }
        if(!GuardRunningNow()&&!File.Exists(Guard.StopMarker)&&Guard.PasswordReady){
            var full=new Queue<DateTime>();
            for(int i=0;i<5;i++)full.Enqueue(DateTime.UtcNow.AddMinutes(-1));
            Check(!StartGuardIfNeeded(full)&&full.Count==5,"at most 5 starts in 10 minutes");
        }
        results.Add("PASS Roblox monitor supervision: no duplicate monitor, restart limit");
    }

    static void StartGuardSupervisor(){
        // A new logon (or a restarted agent) clears a parent's earlier stop.
        try{
            File.Delete(Guard.StopMarker);
        }catch{}
        new Thread(()=>{
            var starts=new Queue<DateTime>();
            while(true){
                try{
                    if(StartGuardIfNeeded(starts))Thread.Sleep(5000);
                }catch{}
                Thread.Sleep(3000);
            }
        }){IsBackground=true}.Start();
    }
}
