using SyncFlow;
using System.Net;

int count=0;
void Check(bool ok, string title)
{
    if (!ok) throw new Exception(title);
    Console.WriteLine($"ok {++count}  {title}");
}
if (args.Length==3 && args[0]=="moon-loop") { await MoonChecks.Loop(args[1],args[2],Check);return; }
if (args.Length == 2 && args[0]=="login-loop") { await LoginTests.Loop(args[1]); return; }
if (args.Length == 2 && args[0]=="trial-loop")
{
    var proxy = Route.Parse(args[1])!;
    var result = await new NodeTrial().Run([new("loop", () => FileLane.Manual(proxy))], 1, default);
    Check(result.Single().Picked && result.Single().Passed == 2, "loopback trial " + result.Single().Status);
    return;
}
await MoonChecks.Run(Check);
await NodeTrialTests.Run(Check);
await LoginTests.Run(Check);
await AdaptiveChecks.Run(Check);
Check(Route.Parse("socks5://127.0.0.1:1080")?.Persisted=="socks5://127.0.0.1:1080","SOCKS5 parse");
Check(Route.Parse("http://proxy.test:80")?.Persisted=="http://proxy.test:80","port 80 retained");
Check(Route.Parse("http://[::1]:3210")?.Persisted=="http://[::1]:3210","IPv6 endpoint");
foreach (var bad in new[]{"http://name:secret@host:80","http://host","socks5://p:0","http://h:99?x","ftp://h:21","http://h:99999","http://h:8/a","http://h:8#x"})
    Check(Route.Parse(bad)==null,"invalid node rejected");
Check(Probe.Target("https://example.org/file")!=null,"public HTTPS input");
foreach(var bad in new[]{"http://a.test/down","https://a.test/?token=x","https://user@a.test","https://a.test/#a","https://127.0.0.1","https://localhost/"})
    Check(Probe.Target(bad)==null,"invalid target rejected");
Check(Probe.Target("https://[2001:db8::12]/test")!=null,"IPv6 literal target");
foreach(var addr in new[]{"::1","::","ff02::1","fe80::1","fc00::1","::ffff:127.0.0.1","2001:db8::12%251"}){
    var url=$"https://[{addr}]/test";
    using var msg=new HttpRequestMessage(HttpMethod.Get,url);
    msg.Headers.AcceptEncoding.ParseAdd("identity");
    Check(Probe.Target(url)==null&&!ParallelFiles.IsFile(msg),"excluded IPv6 "+addr);
}
var pool = new RoutePool(2);
Check(pool.Acquire().Slot==-1,"off by default");
pool.Enable(false);
Check(pool.Acquire().Slot==-1,"no verified adapter");
pool.Enable(true);
using var a=pool.Acquire();
using var b=pool.Acquire();
using var c=pool.Acquire();
Check(new[]{a.Slot,b.Slot,c.Slot}.SequenceEqual(new[]{0,1,2}),"rotate equal routes");
b.Dispose(); b.Dispose();
using var d=pool.Acquire();
Check(d.Slot==1,"reuse free route");
d.Fail();
Check(pool.Acquire().Slot==-1,"next task goes back to host");
var only = new RoutePool(0);
only.Enable(true);
Check(only.Acquire().Slot==-1,"no secondary route");
var abort=await Probe.Measure(Route.Direct,null,new Uri("https://example.invalid"),new CancellationToken(true));
Check(abort.Cancelled && !abort.Failed,"cancellation is not a failure");
Check(Subscription.Link("https://example.org/path?token=FAKE")!=null,"subscription query");
Check(Subscription.Link("https://user:pass@example.org/x")==null,"no credentials in authority");
Check(Subscription.Link("http://example.org/link")==null,"reject plain HTTP");
Check(Probe.Target(Subscription.PublicTest)!=null,"preset accepted");
var link=Subscription.Link("https://example.org/in?token=FAKE")!;
var site=new Fixture(uri=>uri.AbsolutePath=="/in" ? new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri("/body",UriKind.Relative)}} :
    new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("proxies: []")});
Check(await Subscription.FetchFrom(site,link,default)=="proxies: []" && site.Calls==2,"same origin redirect");
foreach(var response in new[]{new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri("https://different.test/x")}},
    new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<!doctype html>")},
    new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('a',Subscription.Limit+1))},
    new HttpResponseMessage(HttpStatusCode.Forbidden)}) {
    var mock=new Fixture(_=>response);
    try {await Subscription.FetchFrom(mock,link,default);throw new Exception("unexpected success");}
    catch(ImportError e){Check(mock.Calls==1 && !e.Message.Contains("FAKE"),"reject bad response without token");}
}
if(args.Length==4)
{
    var target = new Uri($"https://localhost:{args[0]}/sample");
    var http=Route.Parse($"http://[::1]:{args[1]}")!;
    var socks=Route.Parse($"socks5://[::1]:{args[2]}")!;
    var auth = new NetworkCredential("local","test");
    var results=await Task.WhenAll(new[]{Route.Direct,http,socks}.Select(x=>Probe.Measure(x,auth,target,default)));
    foreach(var r in results)
        Check(!r.Failed && r.Bytes==Probe.Limit,$"{r.Label.Split(':')[0]} TLS sample cap {r.Bytes} ({r.Status})");
    if(Environment.GetEnvironmentVariable("SYNCFLOW_ENGINE") is {} engine){
        var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(engine)));
        await IPv6Import.Run(engine,sha,int.Parse(args[3]),Check);
        var body=$"proxies:\n  - {{name: 香港, type: http, server: '::1', port: {args[1]}, username: local, password: test}}\n  - {{name: 日本, type: socks5, server: '::1', port: {args[2]}, username: local, password: test}}";
        var list=await Subscription.Run(engine,sha,body,"",[],default);
        Check(list.Entries?.Length==2 && list.Entries[0].Name=="香港","engine YAML over stdin");
        var rows=await Subscription.Run(engine,sha,body,"https://localhost/sample",[0,1],default);
        foreach(var row in rows.Samples!)Check(row.Bytes==Probe.Limit && row.Status=="成功",$"imported {row.Id} download {row.Bytes} {row.Status}");
        try {await Subscription.Run(engine,"invalid",body,"",[],default);throw new Exception("wrong hash");}
        catch(ImportError){Check(true,"helper integrity check");}
    }
    var deny=await Probe.Measure(socks,new NetworkCredential("local","wrong"),target,default);
    Check(deny.Failed && deny.Bytes==0,"SOCKS authentication failure");
    var redirect=await Probe.Measure(Route.Direct,null,new Uri(target,"/move"),default);
    Check(redirect.Status=="HTTP 302" && redirect.Bytes==0,"no redirection");
    var empty=await Probe.Measure(Route.Direct,null,new Uri(target,"/empty"),default);
    Check(empty.Failed && empty.Bytes==0,"empty body rejected");
}
Console.WriteLine($"PASS {count}");
