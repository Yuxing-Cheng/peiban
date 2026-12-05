using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Threading;

// Joining a computer without copying a pairing file.
//
// 1. The host makes a one-time 8-digit code (--add-computer): valid 10 minutes, 5 wrong tries
//    cancel every open code. Only a salted hash is stored (pairing-codes.json).
// 2. The new computer finds the host with a UDP broadcast on the LAN (port 48764), opens TLS
//    to it without a pin yet and reads the host certificate fingerprint.
// 3. Both screens show the same 6-digit check number, HMAC-SHA256(code, fingerprint). A fake
//    host would need the code to make the numbers match, and the code is only sent after the
//    parent has compared them (Bluetooth "numeric comparison"). Design borrowed from KDE
//    Connect (UDP discovery, confirm on both sides) and magic-wormhole (short one-time code);
//    no code or dependency copied.
// 4. The new computer sends the code over TLS pinned to that fingerprint. The host checks it,
//    appends a peer (id, token) to config.json and to the running server, and answers with
//    the client configuration. No restart is needed.
partial class FamilySync {
    internal const int DiscoveryPort=48764;
    const string DiscoverRequest="FAMILYUSAGE-DISCOVER-1";
    internal const int CodeMinutes=10,CodeAttempts=5;
    // The add-computer window and the running server both write pairing-codes.json.
    sealed class Held:IDisposable {
        public Mutex M;
        public void Dispose(){
            M.ReleaseMutex();
            M.Dispose();
        }
    }
    static IDisposable PairGuard(){
        var m=new Mutex(false,"Local\\FamilyUsagePairing");
        try{
            m.WaitOne();
        }catch(AbandonedMutexException){}
        return new Held{M=m};
    }

    internal class PairingCode {
        public string Salt,Hash,Name;
        public double Expires;
    }
    internal class PairingCodes {
        public List<PairingCode> Codes=new List<PairingCode>();
        public int Failures;
    }
    internal class FoundHost {
        public string Name,Address;
        public int Port;
    }
    internal class JoinResult {
        public bool Ok;
        public string Message;
        public Config Config;
    }

    static string CodesFile(){
        return Path.Combine(Root,"pairing-codes.json");
    }
    static string Hex(byte[] b){
        return BitConverter.ToString(b).Replace("-","");
    }
    static string CodeHash(string salt,string code){
        using(var sha=SHA256.Create())return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(salt+":"+code)));
    }
    internal static string NormalizeCode(string code){
        return new string((code??"").Where(Char.IsDigit).ToArray());
    }
    // The 6-digit number both screens show; shown as "123 456".
    internal static string CheckNumber(string code,string pin){
        using(var h=new HMACSHA256(Encoding.UTF8.GetBytes(NormalizeCode(code)))){
            byte[] mac=h.ComputeHash(Encoding.UTF8.GetBytes((pin??"").ToUpperInvariant()));
            uint n=((uint)mac[0]<<24|(uint)mac[1]<<16|(uint)mac[2]<<8|mac[3])%1000000;
            string s=n.ToString("D6");
            return s.Substring(0,3)+" "+s.Substring(3);
        }
    }
    static PairingCodes LoadCodes(){
        try{
            if(File.Exists(CodesFile()))return Json().Deserialize<PairingCodes>(ReadShared(CodesFile()))??new PairingCodes();
        }catch{}
        return new PairingCodes();
    }
    static void SaveCodes(PairingCodes codes){
        Atomic(CodesFile(),Json().Serialize(codes));
    }
    // Host: make a new one-time code for a computer called name. Returns the code.
    internal static string NewPairingCode(string name){
        if(C==null||C.Role!="server")throw new InvalidOperationException("只有记录主机可以添加电脑。");
        byte[] r=new byte[8];
        using(var rng=RandomNumberGenerator.Create())rng.GetBytes(r);
        string code=(BitConverter.ToUInt64(r,0)%100000000UL).ToString("D8");
        byte[] s=new byte[16];
        using(var rng=RandomNumberGenerator.Create())rng.GetBytes(s);
        string salt=Hex(s);
        using(PairGuard()){
            var codes=LoadCodes();
            double now=NowMs();
            codes.Codes.RemoveAll(c=>c.Expires<=now);
            if(codes.Codes.Count==0)codes.Failures=0;
            codes.Codes.Add(new PairingCode{
                Salt=salt,
                Hash=CodeHash(salt,code),
                Name=CleanName(name),
                Expires=now+CodeMinutes*60000.0
            });
            SaveCodes(codes);
        }
        return code;
    }
    // Host: the window was closed before anyone joined; the code stops working at once.
    internal static void CancelPairingCode(string code){
        using(PairGuard()){
            var codes=LoadCodes();
            codes.Codes.RemoveAll(c=>Equal(CodeHash(c.Salt,NormalizeCode(code)),c.Hash)||c.Expires<=NowMs());
            SaveCodes(codes);
        }
    }
    static string CleanName(string name){
        string clean=new string((name??"").Where(c=>Char.IsLetterOrDigit(c)||c=='-'||c=='_'||c==' ').ToArray()).Trim();
        return clean.Length==0?"新电脑":(clean.Length>40?clean.Substring(0,40):clean);
    }
    // Host: check a code sent by a joining computer; on success add the peer and return it.
    internal static Peer RedeemPairingCode(string code,string computer){
        code=NormalizeCode(code);
        using(PairGuard()){
            var codes=LoadCodes();
            double now=NowMs();
            codes.Codes.RemoveAll(c=>c.Expires<=now);
            PairingCode match=null;
            foreach(var c in codes.Codes)if(code.Length==8&&Equal(CodeHash(c.Salt,code),c.Hash))match=c;
            if(match==null){
                codes.Failures++;
                if(codes.Failures>=CodeAttempts)codes.Codes.Clear();
                SaveCodes(codes);
                return null;
            }
            codes.Codes.Remove(match);
            SaveCodes(codes);
            byte[] t=new byte[32];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(t);
            string label=match.Name=="新电脑"&&!String.IsNullOrWhiteSpace(computer)?CleanName(computer):match.Name;
            var peer=new Peer{Id=Guid.NewGuid().ToString(),Token=Convert.ToBase64String(t),Name=label};
            lock(Gate){
                // config.json is the file the server starts from; the running server sees the
                // new peer at once through C.Peers.
                string file=Path.Combine(Root,"config.json");
                var doc=Map(Json().DeserializeObject(ReadShared(file)));
                var list=doc.ContainsKey("Peers")&&doc["Peers"]!=null?Items(doc["Peers"]).ToList():new List<object>();
                list.Add(new Dictionary<string,object>{{"Id",peer.Id},{"Token",peer.Token},{"Name",peer.Name}});
                doc["Peers"]=list;
                if(File.Exists(file))File.Copy(file,file+".previous",true);
                Atomic(file,Json().Serialize(doc));
                C.Peers=(C.Peers??new Peer[0]).Concat(new[]{peer}).ToArray();
            }
            return peer;
        }
    }
    // Host: answer discovery broadcasts. Runs beside the TLS listener.
    static void AnswerDiscovery(){
        AnswerDiscovery(IPAddress.Any,DiscoveryPort);
    }
    static void AnswerDiscovery(IPAddress bind,int port){
        try{
            using(var udp=new UdpClient(new IPEndPoint(bind,port))){
                IgnoreUnreachable(udp);
                while(true){
                    var from=new IPEndPoint(IPAddress.Any,0);
                    byte[] data;
                    try{
                        data=udp.Receive(ref from);
                    }catch(SocketException){
                        Thread.Sleep(100);
                        continue;
                    }
                    if(Encoding.ASCII.GetString(data)!=DiscoverRequest)continue;
                    byte[] reply=Encoding.UTF8.GetBytes(Json().Serialize(new{
                        family="usage",
                        version=1,
                        name=Environment.MachineName,
                        port=C.Port
                    }));
                    try{
                        udp.Send(reply,reply.Length,from);
                    }catch{}
                }
            }
        }catch{}
    }
    // Windows reports an ICMP "port unreachable" from an earlier send as an error on the next
    // receive (WSAECONNRESET); switch that off (SIO_UDP_CONNRESET).
    static void IgnoreUnreachable(UdpClient udp){
        try{
            udp.Client.IOControl(-1744830452,new byte[]{0,0,0,0},null);
        }catch{}
    }
    // New computer: broadcast and collect the hosts that answer within the wait.
    internal static List<FoundHost> Discover(int waitMs){
        return Discover(waitMs,DiscoveryPort);
    }
    static List<FoundHost> Discover(int waitMs,int port){
        var found=new Dictionary<string,FoundHost>();
        using(var udp=new UdpClient(new IPEndPoint(IPAddress.Any,0))){
            udp.EnableBroadcast=true;
            IgnoreUnreachable(udp);
            byte[] ask=Encoding.ASCII.GetBytes(DiscoverRequest);
            var targets=new List<IPAddress>{IPAddress.Broadcast,IPAddress.Loopback};
            foreach(var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            foreach(var ua in nic.GetIPProperties().UnicastAddresses)
            if(ua.Address.AddressFamily==AddressFamily.InterNetwork&&ua.IPv4Mask!=null){
                byte[] a=ua.Address.GetAddressBytes(),m=ua.IPv4Mask.GetAddressBytes();
                for(int i=0;i<4;i++)a[i]=(byte)(a[i]|~m[i]);
                targets.Add(new IPAddress(a));
            }
            for(int round=0;round<2;round++)foreach(var t in targets.Distinct())try{
                udp.Send(ask,ask.Length,new IPEndPoint(t,port));
            }catch{}
            var until=DateTime.UtcNow.AddMilliseconds(waitMs);
            while(DateTime.UtcNow<until){
                var wait=udp.BeginReceive(null,null);
                try{
                    if(!wait.AsyncWaitHandle.WaitOne(until-DateTime.UtcNow>TimeSpan.Zero?until-DateTime.UtcNow:TimeSpan.Zero))break;
                }finally{
                    wait.AsyncWaitHandle.Close();
                }
                var from=new IPEndPoint(IPAddress.Any,0);
                try{
                    var doc=Map(Json().DeserializeObject(Encoding.UTF8.GetString(udp.EndReceive(wait,ref from))));
                    if(Str(doc,"family")!="usage")continue;
                    string name=Str(doc,"name");
                    string key=from.Address+":"+Num(doc,"port");
                    if(!found.ContainsKey(key))found[key]=new FoundHost{
                        Name=name,
                        Address=from.Address.ToString(),
                        Port=(int)Num(doc,"port")
                    };
                }catch{}
            }
        }
        return found.Values.OrderBy(h=>h.Name).ToList();
    }
    // New computer: read the host certificate fingerprint (no pin known yet).
    internal static string ProbePin(string address,int port){
        string pin=null;
        using(var client=new TcpClient()){
            var wait=client.BeginConnect(address,port,null,null);
            try{
                if(!wait.AsyncWaitHandle.WaitOne(3000))throw new IOException("连接主机超时");
                client.EndConnect(wait);
            }finally{
                wait.AsyncWaitHandle.Close();
            }
            using(var tls=new SslStream(client.GetStream(),false,(s,cert,chain,errors)=>{
                if(cert!=null)pin=Fingerprint(cert);
                return cert!=null;
            })){
                tls.AuthenticateAsClient(address,null,SslProtocols.Tls12,false);
                Send(tls,new{probe=true},1024);
            }
        }
        if(pin==null)throw new IOException("主机没有提供证书");
        return pin;
    }
    // New computer: send the code over TLS pinned to the fingerprint the parent confirmed.
    internal static JoinResult Join(string address,int port,string pin,string code){
        using(var client=new TcpClient()){
            var wait=client.BeginConnect(address,port,null,null);
            try{
                if(!wait.AsyncWaitHandle.WaitOne(3000))throw new IOException("连接主机超时");
                client.EndConnect(wait);
            }finally{
                wait.AsyncWaitHandle.Close();
            }
            using(var tls=new SslStream(
                client.GetStream(),
                false,
                (s,cert,chain,errors)=>cert!=null&&Equal(Fingerprint(cert),pin)
            )){
                tls.ReadTimeout=10000;
                tls.WriteTimeout=10000;
                tls.AuthenticateAsClient(address,null,SslProtocols.Tls12,false);
                Send(tls,new{pair=NormalizeCode(code),computer=Environment.MachineName},4096);
                var reply=Map(Receive(tls,65536));
                if(!(reply.ContainsKey("ok")&&reply["ok"] is bool&&(bool)reply["ok"]))
                return new JoinResult{
                    Ok=false,
                    Message=Str(reply,"message").Length>0?Str(reply,"message"):"配对码不对或已过期。请在主机上重新生成配对码。"
                };
                var config=new Config{Role="client",Host=Str(
                    reply,
                    "host"
                    ),Pin=pin,Id=Str(reply,"id"),Token=Str(reply,"token"),Port=port,
                    Addresses=new[]{address}.Concat(Items(reply.ContainsKey("addresses")?reply["addresses"]:null).Select(Convert.ToString)).Distinct().ToArray()};
                return new JoinResult{Ok=true,Config=config};
            }
        }
    }
    // Server side of a pairing request (called from Serve before the peer check).
    static bool ServePairing(SslStream tls,Dictionary<string,object> req){
        if(req.ContainsKey("probe"))return true;
        if(!req.ContainsKey("pair"))return false;
        var peer=RedeemPairingCode(Str(req,"pair"),Str(req,"computer"));
        if(peer==null){
            Thread.Sleep(1000); // slow down guessing; the 5-failure limit is the real bound
            Send(tls,new{ok=false,message="配对码不对或已过期。请在主机上重新生成配对码。"},4096);
            return true;
        }
        Send(tls,new{ok=true,id=peer.Id,token=peer.Token,host=C.Host,addresses=C.Addresses??new string[0]},65536);
        return true;
    }
    // Run from SelfTest with the TLS listener up (server role, loopback).
    static void PairingSelfTest(List<string> results){
        string address="127.0.0.1";
        Check(
            NormalizeCode("1234 5678")=="12345678"&&CheckNumber(
                "1234 5678",
                C.Pin.ToLowerInvariant()
            )==CheckNumber("12345678",C.Pin),
            "check number normalizes code and pin"
        );
        Check(
            CheckNumber("12345678",C.Pin)!=CheckNumber("12345678",new string((char)65,64)),
            "check number depends on the host certificate"
        );
        Check(Equal(ProbePin(address,C.Port),C.Pin),"probe reads the host fingerprint");
        int peers=C.Peers.Length;
        string code=NewPairingCode("新电脑");
        Check(!File.ReadAllText(CodesFile()).Contains(code),"code stored only as a hash");
        bool refused=false;
        try{
            Join(address,C.Port,new string((char)48,64),code);
        }catch{
            refused=true;
        }
        Check(refused&&C.Peers.Length==peers,"join refuses a host with another fingerprint before sending the code");
        var wrong=Join(address,C.Port,C.Pin,code=="00000000"?"00000001":"00000000");
        Check(!wrong.Ok&&C.Peers.Length==peers,"wrong code adds no computer");
        var joined=Join(address,C.Port,C.Pin,code);
        Check(
            joined.Ok
                &&joined.Config.Role=="client"
                &&joined.Config.Pin==C.Pin
                &&joined.Config.Token.Length>=40
                &&joined.Config.Addresses[0]==address,
            "right code returns a client configuration"
        );
        Check(
            C.Peers.Length==peers+1&&ReadConfig().Peers.Length==peers+1&&File.Exists(Path.Combine(
                Root,
                "config.json.previous"
            )),
            "new computer saved to config.json and the running server"
        );
        var empty=new Dictionary<string,object>{{"roblox",new object[0]},{"youtube",new object[0]}};
        Check(
            (bool)Map(Exchange(new{
                id=joined.Config.Id,
                token=joined.Config.Token,
                computer="joined-peer",
                payload=empty
            }))["ok"],
            "joined computer can sync without a restart"
        );
        Check(!Join(address,C.Port,C.Pin,code).Ok,"code works only once");
        results.Add("PASS pairing code: fingerprint check, wrong code, one-time join, immediate sync");
        string other=NewPairingCode("新电脑");
        for(int i=0;i<CodeAttempts;i++)RedeemPairingCode("99999999"==other?"99999998":"99999999","x");
        Check(RedeemPairingCode(other,"x")==null,"five wrong codes cancel open codes");
        string closed=NewPairingCode("新电脑");
        CancelPairingCode(closed);
        Check(RedeemPairingCode(closed,"x")==null,"closing the window cancels the code");
        string old=NewPairingCode("新电脑");
        var expired=LoadCodes();
        foreach(var c in expired.Codes)c.Expires=NowMs()-1;
        SaveCodes(expired);
        Check(RedeemPairingCode(old,"x")==null,"expired code refused");
        results.Add("PASS pairing code: 5-try limit, cancel on close, 10-minute expiry");
        int port=48766;
        new Thread(()=>AnswerDiscovery(IPAddress.Loopback,port)){IsBackground=true}.Start();
        Thread.Sleep(200);
        var found=Discover(800,port);
        Check(
            found.Any(h=>h.Address==address&&h.Port==C.Port&&h.Name==Environment.MachineName),
            "discovery finds the host"
        );
        results.Add("PASS LAN discovery answers with host name and port");
    }
}
