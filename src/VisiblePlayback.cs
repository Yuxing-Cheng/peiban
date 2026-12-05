using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Web.Script.Serialization;

class PlaybackView {
    public bool playing,pip,visible;
    public double x,y,w,h,pageFraction;
    public string url,title;
    public int tab;
}
class VisibleItem {
    public long hwnd;
    public string title;
    public double x,y,w,h,pageFraction;
    public bool pip;
    public BrowserObservation observation;
}
class PlaybackSnapshot {
    public double at;
    public int pid;
    public string browser,message;
    public List<VisibleItem> items=new List<VisibleItem>();
    public List<ExtensionObservation> covered=new List<ExtensionObservation>();
}
static class VisiblePlayback {
    static readonly Dictionary<string,double> windowSince=new Dictionary<string,double>();
    internal static bool WarnMissingHeartbeat(bool visible,bool fresh,double elapsed){
        return visible&&!fresh&&elapsed>=30000;
    }
    static JavaScriptSerializer Json(){
        return new JavaScriptSerializer{MaxJsonLength=1024*1024};
    }
    static double Now(){
        return (DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalMilliseconds;
    }
    static void Dpi(){
        try{
            SetThreadDpiAwarenessContext(new IntPtr(-4));
        }catch{}
    }
    static string Title(IntPtr hwnd){
        var text=new StringBuilder(1024);
        GetWindowText(hwnd,text,text.Capacity);
        return text.ToString();
    }
    static bool Usable(IntPtr hwnd){
        int cloaked=0;
        try{
            DwmGetWindowAttribute(hwnd,14,out cloaked,4);
        }catch{}
        return IsWindowVisible(hwnd)&&!IsIconic(hwnd)&&cloaked==0;
    }
    static List<IntPtr> Windows(int pid){
        var list=new List<IntPtr>();
        EnumWindows((h,p)=>{
            uint found;
            GetWindowThreadProcessId(h,out found);
            if(found==pid&&Usable(h))list.Add(h);
            return true;
            },IntPtr.Zero);
        return list;
    }
    static bool PipTitle(string title){
        return Regex.IsMatch(title,@"^(Picture.in.picture|画中画|子母畫面)$",RegexOptions.IgnoreCase);
    }
    public static void Receive(string root,int pid,string client,string data){
        Guid id;
        if(pid<=0||!Guid.TryParse(client,out id))throw new IOException("Invalid browser connection");
        var views=Json().Deserialize<PlaybackView[]>(data);
        if(views==null||views.Length>64)throw new IOException("Too many views");
        Dpi();
        string browser;
        using(var p=Process.GetProcessById(pid))browser=p.ProcessName=="msedge"?"Edge":"Chrome";
        var snapshot=new PlaybackSnapshot{
            at=Now(),
            pid=pid,
            browser=browser,
            message=views.Length==0?"没有收到活动视频页面信息":"视频暂停、缓冲或尚未开始播放"
        };
        var windows=Windows(pid);
        int pipCount=views.Count(v=>v.pip&&v.playing);
        foreach(var v in views){
            if((v.visible||v.pip)&&BrowserMonitor.YouTubeAddress(v.url)!=null)foreach(var h in windows.Where(h=>v.pip?PipTitle(Title(h)):BrowserMonitor.MatchesTabTitle(
                Title(h),
                v.title
            )))snapshot.covered.Add(new ExtensionObservation{
                hwnd=h.ToInt64(),
                windowTitle=Title(h)
            });
            if(!v.playing||(!v.pip&&!v.visible)||BrowserMonitor.YouTubeAddress(v.url)==null)continue;
            var matches=windows.Where(h=>v.pip?PipTitle(Title(h)):BrowserMonitor.MatchesTabTitle(
                Title(h),
                v.title
            )).ToList();
            if(matches.Count!=1||(v.pip&&pipCount!=1)){
                snapshot.message="记录可能不完整：无法唯一对应视频窗口或画中画窗口";
                continue;
            }
            if(!v.pip&&(!Finite(v.x)||!Finite(v.y)||!Finite(v.w)||!Finite(v.h)||v.w<=0||v.h<=0||v.w>20||v.h>20||v.pageFraction<0||v.pageFraction>1))continue;
            IntPtr window=matches[0];
            var observation=BrowserMonitor.FromPage(browser,pid+":"+window.ToInt64(),v.url,v.title,Now());
            if(String.IsNullOrEmpty(observation.video))continue;
            observation.status=v.pip?"正在记录可见的画中画播放":"正在记录可见的视频播放（分屏 / 多屏）";
            snapshot.items.Add(new VisibleItem{
                hwnd=window.ToInt64(),
                title=Title(window),
                x=v.x,
                y=v.y,
                w=v.w,
                h=v.h,
                pageFraction=v.pageFraction,
                pip=v.pip,
                observation=observation
            });
        }
        string folder=Path.Combine(root,"playback-observations");
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,id.ToString("N")+".json"),temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,Json().Serialize(snapshot));
        if(File.Exists(file))File.Replace(temp,file,null);
        else File.Move(temp,file);
    }
    static bool Finite(double n){
        return !Double.IsNaN(n)&&!Double.IsInfinity(n);
    }
    internal static bool Covered(string root,long hwnd,string title,double at){
        string folder=Path.Combine(root,"playback-observations");
        if(!Directory.Exists(folder))return false;
        foreach(var file in Directory.GetFiles(folder,"*.json"))try{
            var s=Json().Deserialize<PlaybackSnapshot>(File.ReadAllText(file));
            if(at<s.at||at-s.at>5000)continue;
            if(s.covered!=null&&s.covered.Any(c=>c.hwnd==hwnd&&c.windowTitle==title))return true;
            if(s.items.Any(c=>c.hwnd==hwnd&&c.title==title))return true;
        }catch{}
        return false;
    }
    static System.Windows.Rect DocumentRect(AutomationElement node,ref int remaining,int depth){
        if(node==null||remaining--<=0||depth>14)return System.Windows.Rect.Empty;
        if(node.Current.ControlType==ControlType.Document)return node.Current.IsOffscreen?System.Windows.Rect.Empty:node.Current.BoundingRectangle;
        var walker=TreeWalker.ControlViewWalker;
        for(var child=walker.GetFirstChild(node);child!=null&&remaining>0;child=walker.GetNextSibling(child)){
            var rect=DocumentRect(child,ref remaining,depth+1);
            if(!rect.IsEmpty&&rect.Width>0&&rect.Height>0)return rect;
        }
        return System.Windows.Rect.Empty;
    }
    internal static bool CountPlayback(bool playing,bool locked,double fraction){
        return playing&&!locked&&Finite(fraction)&&fraction>=.5;
    }
    static double Visibility(VisibleItem item){
        IntPtr hwnd=new IntPtr(item.hwnd);
        if(!Usable(hwnd)||Title(hwnd)!=item.title)return 0;
        System.Windows.Rect video,viewport;
        if(item.pip){
            RECT rect;
            if(!GetWindowRect(hwnd,out rect))return 0;
            viewport=video=new System.Windows.Rect(rect.left,rect.top,rect.right-rect.left,rect.bottom-rect.top);
        }
        else {
            int remaining=400;
            viewport=DocumentRect(AutomationElement.FromHandle(hwnd),ref remaining,0);
            if(viewport.IsEmpty)return -1;
            video=new System.Windows.Rect(
                viewport.X+item.x*viewport.Width,
                viewport.Y+item.y*viewport.Height,
                item.w*viewport.Width,
                item.h*viewport.Height
            );
        }
        if(video.Width<=1||video.Height<=1)return 0;
        int visible=0;
        for(int y=0;y<9;y++)for(int x=0;x<9;x++){
            double px=video.X+(x+.5)*video.Width/9,py=video.Y+(y+.5)*video.Height/9;
            if(!viewport.Contains(px,py))continue;
            var top=WindowFromPoint(new POINT{X=(int)px,Y=(int)py});
            if(GetAncestor(top,2)==hwnd)visible++;
        }
        // Conservative lower bound on the intersection of page and OS visibility.
        return Math.Max(0,visible/81.0+(item.pip?1:item.pageFraction)-1);
    }
    public static BrowserObservation Probe(string root){
        Dpi();
        double at=Now();
        var result=new BrowserObservation{at=at,status="当前没有已确认的可见视频播放"};
        string folder=Path.Combine(root,"playback-observations");
        var visible=new List<BrowserObservation>();
        if(!Directory.Exists(folder))return result;
        foreach(string file in Directory.GetFiles(folder,"*.json"))try{
            var snapshot=Json().Deserialize<PlaybackSnapshot>(File.ReadAllText(file));
            if(at<snapshot.at||at-snapshot.at>3500)continue;
            result.status=snapshot.message;
            foreach(var item in snapshot.items){
                uint pid;
                GetWindowThreadProcessId(new IntPtr(item.hwnd),out pid);
                if(pid!=snapshot.pid)continue;
                double fraction=Visibility(item);
                if(fraction<0){
                    result.status="记录可能不完整：未能读取视频显示区域";
                    continue;
                }
                if(CountPlayback(true,false,fraction)){
                    item.observation.at=at;
                    visible.Add(item.observation);
                }
                else result.status="视频可见区域不足一半，或窗口位置/标题正在变化";
            }
        }catch{
            result.status="记录可能不完整：视频可见区域检测失败";
        }
        if(visible.Count==0)return result;
        result=visible.OrderBy(v=>v.context).First();
        result.extra=visible.Select(v=>new BrowserVideo{key=v.video,title=v.title,firstSeen=at,lastSeen=at}).ToList();
        if(visible.Count>1)result.status+="；多路播放按经过时间计一次";
        return result;
    }
    public static List<string> Health(string root){
        var warnings=new List<string>();
        string folder=Path.Combine(root,"playback-observations");
        var fresh=new HashSet<string>();
        if(Directory.Exists(folder))foreach(var file in Directory.GetFiles(folder,"*.json"))try{
            // One file per browser instance; ones left by closed browsers are never read again.
            if(DateTime.UtcNow-File.GetLastWriteTimeUtc(file)>TimeSpan.FromDays(1)){
                File.Delete(file);
                continue;
            }
            var s=Json().Deserialize<PlaybackSnapshot>(File.ReadAllText(file));
            if(Now()-s.at<65000&&Now()>=s.at)fresh.Add(s.browser);
        }catch{}
        foreach(string name in new[]{"chrome","msedge"}){
            bool visible=false;
            foreach(var p in Process.GetProcessesByName(name))using(p){
                try{
                    if(p.SessionId==Process.GetCurrentProcess().SessionId&&Windows(p.Id).Any(h=>!String.IsNullOrWhiteSpace(Title(h))))visible=true;
                }catch{}
            }
            string browser=name=="chrome"?"Chrome":"Edge";
            double elapsed=0;
            lock(windowSince){
                if(!visible)windowSince.Remove(name);
                else{
                    if(!windowSince.ContainsKey(name))windowSince[name]=Now();
                    elapsed=Now()-windowSince[name];
                }
            }
            if(WarnMissingHeartbeat(
                visible,
                fresh.Contains(browser),
                elapsed
            ))warnings.Add(browser+" 窗口已打开，但未收到扩展心跳；记录可能不完整");
        }
        return warnings;
    }
    delegate bool EnumCallback(IntPtr hwnd,IntPtr value);
    [StructLayout(LayoutKind.Sequential)]struct POINT{
        public int X,Y;
    }
    [StructLayout(LayoutKind.Sequential)]struct RECT{
        public int left,top,right,bottom;
    }
    [DllImport("user32.dll")]static extern bool EnumWindows(EnumCallback callback,IntPtr value);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr hwnd,uint flag);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out RECT rect);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(
        IntPtr hwnd,
        StringBuilder title,
        int size
    );
    [DllImport("user32.dll")]static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
}
