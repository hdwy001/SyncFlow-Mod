// Offline interoperability fixture: original release metadata and empty managed containers.
// No game session, account, credentials, runtime patch, or service traffic.
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using SyncFlow;
using System.Net.Sockets;

var dal=args[0];var ll=args[1];var engine=args[2];
var originPort=int.Parse(args[3]);var a=int.Parse(args[4]);var b=int.Parse(args[5]);
var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(engine)));
int count=0;
void Check(bool state,string text){if(!state)throw new Exception(text);Console.WriteLine($"ok {++count} {text}");}
AssemblyLoadContext.Default.Resolving+=(context,n)=>{
    foreach(var dir in new[]{dal,ll}){
        string p=Path.Combine(dir,n.Name+".dll");
        if(File.Exists(p))return context.LoadFromAssemblyPath(p);
    }
    return null;
};
var api=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dal,"Dalamud.dll"));
var client=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(ll,"LightlessSync.dll"));
Console.WriteLine(client.GetName().Version);var profile=Compatibility.Profile(client);if(args.Length>8&&args[8]=="profile"){Console.WriteLine(profile);return;}
var hostlib=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(ll,"Microsoft.Extensions.Hosting.dll"));
static object Empty(Assembly a,string type){
    object item=RuntimeHelpers.GetUninitializedObject(a.GetType(type,true)!);
    GC.SuppressFinalize(item);
    return item;
}
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
static void Set(object obj,string field,object value)=>obj.GetType().GetField(field,flags)!.SetValue(obj,value);
object service=Empty(client,"LightlessSync.WebAPI.Files.FileTransferOrchestrator");
var catalogType=service.GetType().GetProperty("DownloadCatalog",flags)!.PropertyType.GetProperty("Servers",flags)!.PropertyType;
var connectionType=catalogType.GetProperty("Connection",flags)!.PropertyType;
var nativeMethod=MoonTrial.Sender(service.GetType(),connectionType);
var testConnection=Empty(client,connectionType.FullName!);
var testCatalog=catalogType.GetMethod("FromLegacy",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)!.Invoke(null,
    [testConnection,new[]{"https://cdn.syncflow.test/","https://other.syncflow.test/"}])!;
var serverList=(IEnumerable<string>)catalogType.GetProperty("Servers",flags)!.GetValue(testCatalog)!;
Check(MoonTrial.Targets(serverList).Length==2 && nativeMethod.GetParameters().Length is 5 or 7,
    "published Lightless server list and native speed-test method match");
var host=Empty(hostlib,"Microsoft.Extensions.Hosting.Internal.Host");
var lifecycle=Empty(client,"LightlessSync.PluginLifecycle");
var plugin=Empty(client,"LightlessSync.Plugin");
var local=Empty(api,"Dalamud.Plugin.Internal.Types.LocalPlugin");
var exposed=Empty(api,"Dalamud.Plugin.ExposedPlugin");
Set(host,"<Services>k__BackingField",new OneService(service));
Set(lifecycle,"_host",host);Set(lifecycle,"_hostStarted",true);
Set(plugin,"_lifecycle",lifecycle);Set(local,"instance",plugin);Set(exposed,"<plugin>P",local);
int native=0;
using var stock=new HttpClient(new SocketsHttpHandler{
    UseProxy=false,UseCookies=false,AllowAutoRedirect=false,ConnectCallback=async(ctx,ct)=>{
        Interlocked.Increment(ref native);
        var tcp=new Socket(SocketType.Stream,ProtocolType.Tcp);
        await tcp.ConnectAsync(IPAddress.Loopback,originPort,ct);
        return new NetworkStream(tcp,true);
    }
});
stock.DefaultRequestHeaders.UserAgent.ParseAdd("LightlessSync/3.3.3");
Set(service,"_httpClient",stock);
HttpClient Current()=>(HttpClient)service.GetType().GetField("_httpClient",flags)!.GetValue(service)!;
var body=$"proxies:\n - {{name: first, type: http, server: 127.0.0.1, port: {a}}}\n - {{name: second, type: socks5, server: 127.0.0.1, port: {b}}}";
if (args.Length>8 && args[8]=="tls"){
    body=$"proxies:\n - {{name: first, type: trojan, password: local-fixture, sni: cdn.syncflow.test, server: 127.0.0.1, port: {a}}}\n - {{name: second, type: vless, uuid: 3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf, network: tcp, tls: true, servername: cdn.syncflow.test, server: 127.0.0.1, port: {b}}}";
}
FileLane[] Lanes()=>[FileLane.SubscriptionNode("A",engine,hash,body,0),FileLane.SubscriptionNode("B",engine,hash,body,1)];
var family=args[9];
if(family!="ipv4")body=body.Replace("127.0.0.1","'::1'").Replace("first,","first, ip-version: ipv6, ");
if(family=="dns6")body=body.Replace("'::1'","localhost").Replace("second,","second, ip-version: ipv6,");
if(family=="literal6")body=body.Replace("'::1'","'[::1]'");
var target=family=="literal6"?"[2001:db8::12]":"cdn.syncflow.test";
Check(Compatibility.Known(profile)&&!Compatibility.Known(profile+"0"),"recognized file profile, changed fingerprint rejected");
var invalid=Lanes();
using(var unexpected=new HttpClient(new SocketsHttpHandler{UseCookies=true,AllowAutoRedirect=false})){
    Set(service,"_httpClient",unexpected);
    try{using var refused=new LightlessBridge(exposed,invalid);throw new Exception("unexpected activation");}
    catch(NotSupportedException){Check(ReferenceEquals(Current(),unexpected),"unreviewed handler stays untouched");}
    finally{foreach(var lane in invalid)lane.Release();Set(service,"_httpClient",stock);}
}
var lanes=Lanes();
using var link=new LightlessBridge(exposed,lanes);
Check(link.Bound&&link.Matches(exposed)&&!ReferenceEquals(stock,Current()),"original managed container and API 15 layout matched");
HttpRequestMessage MakeFileRequest(string path){
    var r=new HttpRequestMessage(HttpMethod.Get,"https://"+target+"/"+path){Version=HttpVersion.Version30,VersionPolicy=HttpVersionPolicy.RequestVersionOrLower};
    r.Headers.AcceptEncoding.ParseAdd("identity");return r;
}
async Task<HttpResponseMessage> Headers(string path){
    using var r=MakeFileRequest(path);
    var response=await Current().SendAsync(r,HttpCompletionOption.ResponseHeadersRead);
    response.EnsureSuccessStatusCode();return response;
}
async Task<byte[]> Read(HttpResponseMessage response){
    await using var s=await response.Content.ReadAsStreamAsync();
    using var m=new MemoryStream();await s.CopyToAsync(m);return m.ToArray();
}
var two=await Task.WhenAll(Headers("a.tex?sig=fixture"),Headers("b.mdl?sig=fixture")).WaitAsync(TimeSpan.FromSeconds(25));
Check(link.Router.Peak==2&&lanes.All(l=>l.Active==1)&&native==0,"both selected nodes active during payloads");
Check(two.All(r=>r.Headers.ETag?.Tag=="\"file-v1\""&& r.Content.Headers.ContentLength==1572864),"headers and ETag retained");
var files=await Task.WhenAll(two.Select(Read));
for(int i=0;i<2;i++){
    Check(Convert.ToHexString(SHA256.HashData(files[i]))==args[6+i],"distinct file >1 MiB, SHA256 matches");
    two[i].Dispose();
}
Check(lanes.All(l=>l.Bytes==1572864&&l.Completed==1&&l.Active==0),"per-route byte counters and complete reads");
foreach(var path in new[]{"a.tex?sig=fixture","b.mdl?sig=fixture"}){
    using var repeated=await Headers(path);
    var data=await Read(repeated);
    Check(Convert.ToHexString(SHA256.HashData(data))==args[path[0]=='a'?6:7],"next payload keeps integrity");
}
Check(lanes.All(l=>l.Completed==2),"same-load rotation continues");
foreach(var tag in new[]{"auth","cookie","range","ordinary","upload","post","unknown-header","head"}){
    using var req=MakeFileRequest(tag);
    switch(tag){
        case "auth":req.Headers.Authorization=new("Bearer","test-only");break;
        case "cookie":req.Headers.TryAddWithoutValidation("Cookie","fixture=yes");break;
        case "range":req.Headers.Range=new(12,null);break;
        case "ordinary":req.Headers.Clear();break;
        case "upload":req.Method=HttpMethod.Put;req.Content=new StringContent("sample");break;
        case "post":req.Method=HttpMethod.Post;break;
        case "unknown-header":req.Headers.TryAddWithoutValidation("X-Other","value");break;
        case "head":req.Method=HttpMethod.Head;break;
    }
    using var resp=await Current().SendAsync(req);
    Check(resp.StatusCode==HttpStatusCode.NoContent&&link.Router.Eligible==4,"untouched original handler: "+tag);
}
using(var unfinished=await Headers("drain")){
    link.Dispose();
    Check(ReferenceEquals(stock,Current()),"original reference restored before last body finishes");
    Check((await Read(unfinished)).Length==1572864,"in-flight read finishes after stop");
}
using(var later=await Headers("after")) Check(later.StatusCode==HttpStatusCode.NoContent,"original still usable");
using(var link2=new LightlessBridge(exposed,Lanes())){
    using(var fail=MakeFileRequest("fail")){
        using var response=await Current().SendAsync(fail);
        Check(response.StatusCode==HttpStatusCode.Forbidden&&!link2.Router.Active,"failed request preserved, no silent replay");
    }
    using var fallback=await Headers("fallback");
    Check(fallback.StatusCode==HttpStatusCode.NoContent&&link2.Router.Eligible==1,"next download goes to stock handler");
}
Check(ReferenceEquals(Current(),stock),"restore after error");
if(family=="ipv4" && args[8]=="basic"){
    using var fixedPlan=new LightlessBridge(exposed,Lanes(),new RoutingOptions(new Dictionary<string,HostRoute>{{"cdn.syncflow.test",new(0,32,3)},{"other.syncflow.test",new(1,35,4)}}));
    foreach(var (address,winner) in new[]{("cdn.syncflow.test",0),("other.syncflow.test",1)}){
        target=address;
        for(int turn=0;turn<3;turn++){
            using var response=await Headers("a.tex?sig=fixture");
            Check(Convert.ToHexString(SHA256.HashData(await Read(response)))==args[6],"fixedPlan payload integrity");
        }
        var result=fixedPlan.Router.Snapshot().Single(x=>x.Host==address);
        Check(result.Best==winner&&result.Last==winner&&result.Lanes[winner].Samples==2,
            $"fixedPlan {address} picked lane {winner+1} under asymmetric delay");
    }
    Check(fixedPlan.Router.Eligible==6&&fixedPlan.Router.Snapshot().Length==2,"two isolated hosts, six downloads");
}
Console.WriteLine("PASS "+count);
sealed class OneService(object service):IServiceProvider{public object? GetService(Type t)=>service.GetType()==t?service:null;}
