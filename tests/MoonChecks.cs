using SyncFlow;
using System.Net;

internal static class MoonChecks
{
    private sealed class Connection {}
    private sealed record ListOfServers(Connection Connection, string[] Servers);
    private sealed record Catalog(ListOfServers Servers);
    private sealed class Native
    {
        public Catalog DownloadCatalog {get;set;}=new(new(new(),["https://alpha.example/","https://beta.example/v2/","https://gamma.example/"]));
        public HttpMessageInvoker Http=null!;
        public async Task<HttpResponseMessage> SendRequestAsync(Connection connection,HttpMethod method,Uri uri,CancellationToken ct,HttpCompletionOption option)
        {
            await Task.Yield();
            if(option!=HttpCompletionOption.ResponseHeadersRead || connection!=DownloadCatalog.Servers.Connection)throw new Exception();
            using var request=new HttpRequestMessage(method,uri.Host=="gamma.example"?new Uri("https://gateway.example/speedtest/run"):uri);
            return await Http.SendAsync(request,ct);
        }
    }
    private sealed class Sample(int id):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            if(req.RequestUri!.AbsolutePath!=(req.RequestUri.Host=="alpha.example"?"/speedtest/run":"/v2/speedtest/run"))
                throw new Exception();
            if((req.RequestUri.Host=="alpha.example")!=(id==0))await Task.Delay(150,ct);
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[3*NodeTrial.Size])};
        }
    }
    internal static async Task Loop(string first,string second,Action<bool,string> check)
    {
        var service=new Native();
        service.DownloadCatalog=new(new(new(),["https://alpha.example/","https://beta.example/v2/"]));
        var origin=new Fixture(_=>throw new Exception("unexpected direct request"));
        using var channel=new MoonTrial(service,origin);
        using var http=service.Http=new HttpMessageInvoker(channel,false);
        NodeTrial.Candidate[] candidates=[new("one",()=>FileLane.Manual(Route.Parse(first)!)),
            new("two",()=>FileLane.Manual(Route.Parse(second)!))];
        var result=await new NodeTrial().Run(candidates,1,default,channel);
        check(result.Length==4 && result.All(r=>r.Passed==2) && result[0].Picked && result[0].Index==0 &&
            result[2].Picked && result[2].Index==1,"two HTTPS origins, two IPv6 proxies, opposite winners");
        var routes=result.Where(r=>r.Picked).ToDictionary(x=>x.Host,x=>new HostRoute(x.Index,x.HeaderMs,x.Speed));
        using var router=new ParallelFiles(origin,candidates.Select(c=>c.Open()).ToArray(),new(routes));
        using var invoker=new HttpMessageInvoker(router,false);
        foreach(var host in new[]{"alpha.example","beta.example","alpha.example","beta.example"}){
            using var file=new HttpRequestMessage(HttpMethod.Get,$"https://{host}/real-file");
            file.Headers.AcceptEncoding.ParseAdd("identity");
            using var res=await invoker.SendAsync(file,default);
            check(await res.Content.ReadAsStringAsync()==(host=="alpha.example"?"0":"1"),"fixed actual file lane "+host);
        }
        check(origin.Calls==0,"no unrequested direct connections");
    }
    internal static async Task Run(Action<bool,string> check)
    {
        var uris=MoonTrial.Targets(["https://alpha.example/","https://alpha.example/a/","https://[2001:db8::12]/","https://[::1]/","http://alpha.example","https://b.example/?sig=secret","https://x:y@b.example/"]);
        check(uris.Length==2 && uris.All(u=>u.AbsolutePath=="/speedtest/run"),"deduplicate catalog, IPv6, reject local / signed / insecure bases");
        var service=new Native();
        var origin=new Fixture(_=>new HttpResponseMessage(HttpStatusCode.NoContent));
        using var channel=new MoonTrial(service,origin);
        using var http=service.Http=new HttpMessageInvoker(channel,false);
        var run=new NodeTrial();
        var task=run.Run([new("A",()=>new FileLane("A",new Sample(0))),new("B",()=>new FileLane("B",new Sample(1)))],3,default,channel);
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://alpha.example/speedtest/run");
        using var res=await http.SendAsync(request,default);
        var rows=await task;
        check(res.StatusCode==HttpStatusCode.NoContent&&origin.Calls==1,"unrelated concurrent traffic remains on native transport");
        check(rows.Length==6 && run.Completed==6 && rows.Count(r=>r.Picked)==2 && rows[0].Name=="A"&&rows[0].Picked&&rows[2].Name=="B"&&rows[2].Picked,"three servers x two nodes, distinct winners, gateway rewrite rejected");
        service.DownloadCatalog=new(new(new(),[]));
        check(!channel.CurrentSession,"reject changed catalog");
    }
}
