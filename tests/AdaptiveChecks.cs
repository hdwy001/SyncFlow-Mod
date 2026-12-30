using SyncFlow;
using System.Net;

internal static class AdaptiveChecks
{
    private sealed class ManualClock : TimeProvider
    {
        private long ms;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>ms;
        public void Advance(long delta)=>ms+=delta;
    }
    private sealed class Fixture(ManualClock clock,int lane) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;
            ct.ThrowIfCancellationRequested();
            clock.Advance(20);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new ByteArrayContent(new byte[request.RequestUri!.AbsolutePath=="/tiny"?64:131072]),
                ReasonPhrase=lane.ToString()
            });
        }
    }
    public static async Task Run(Action<bool,string> check)
    {
        var clock=new ManualClock();
        using var stock=new Fixture(clock,-2);
        var a=new Fixture(clock,0);
        var b=new Fixture(clock,1);
        using var router=new ParallelFiles(stock,[new FileLane("A",a),new FileLane("B",b)],new(true,60),clock);
        using var http=new HttpMessageInvoker(router,false);
        const string one="alpha.example",two="beta.example";
        async Task<HttpResponseMessage> Open(string host,string path="body",CancellationToken ct=default)
        {
            using var req=new HttpRequestMessage(HttpMethod.Get,$"https://{host}/{path}?signature=secret");
            req.Headers.AcceptEncoding.ParseAdd("identity");
            return await http.SendAsync(req,ct);
        }
        async Task<int> File(string host,string path="body")
        {
            using var res=await Open(host,path);
            int lane=int.Parse(res.ReasonPhrase!);
            clock.Advance(lane==(host==one?0:1)?25:250);
            await res.Content.ReadAsByteArrayAsync();
            return lane;
        }
        HostView Row(string host)=>router.Snapshot().Single(x=>x.Host==host);
        foreach(var host in new[]{one,two}){
            int first=await File(host),second=await File(host);
            check(first!=second&&Row(host).Best==(host==one?0:1),"equal headers, independent throughput winner "+host);
        }
        check(await File(one)==0&&await File(two)==1&&a.Calls+b.Calls==6,"uses best per host with no redundant downloads");
        check(!System.Text.Json.JsonSerializer.Serialize(router.Snapshot()).Contains("secret"),"no signed URL in host snapshots");
        check(!router.SetPolicy(one,2)&&!router.SetPolicy("unknown.example",0),"unknown hosts / lanes rejected");
        check(router.SetPolicy(one,1)&&await File(one)==1&&await File(two)==1,"per-host pin");
        check(router.SetPolicy(one,-2)&&await File(one)==-2&&stock.Calls==1,"per-host stock bypass");
        check(router.SetPolicy(one,-1)&&await File(one)==0,"resume automatic choice");
        clock.Advance(61000);
        int old=Row(one).Lanes[1].Samples;
        await File(one);await File(one);
        check(Row(one).Lanes[1].Samples==old+1,"stale slower lane resampled on next real jobs");
        using(var open=await Open(one)){
            router.ResetHost(one);
            await open.Content.ReadAsByteArrayAsync();
        }
        check(Row(one).Lanes.All(x=>x.Samples==0)&&Row(two).Best==1,"late reads cannot contaminate reset");
        using(var cancelled=await Open(one)){}
        try{using var unused=await Open(one,"body",new CancellationToken(true));}catch(OperationCanceledException){}
        check(router.Active&&Row(one).Lanes.All(x=>x.Active==0&&x.Samples==0),"cancelled reads and requests excluded");
        await File(one,"tiny");
        check(Row(one).Lanes.All(x=>x.MiBps==0)&&Row(one).Best==-1,"small files measure latency only, incomplete ranking withheld");
        router.SetPolicy(two,0);
        for(int i=0;i<70;i++)await File($"host{i}.example","tiny");
        check(router.Snapshot().Length==64&&Row(two).Policy==0,"bounded host table retains manual choices");
    }
}
