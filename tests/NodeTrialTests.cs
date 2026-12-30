using SyncFlow;
using System.Net;

internal static class NodeTrialTests
{
    sealed class Respond(int size, HttpStatusCode code, int delay = 0) : HttpMessageHandler
    {
        public int Calls;
        public bool Closed;
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            if (r.RequestUri!.AbsoluteUri != NodeTrial.Endpoint || r.Method != HttpMethod.Get ||
                r.Content != null || r.Headers.Authorization != null) throw new Exception("unexpected request");
            Calls++;
            if (delay > 0) await Task.Delay(delay,ct);
            return new HttpResponseMessage(code) { Content = new ByteArrayContent(new byte[size]) };
        }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var complete = new Respond(NodeTrial.Size,HttpStatusCode.OK);
        var redirect = new Respond(1,HttpStatusCode.Redirect);
        var partial = new Respond(NodeTrial.Size-1,HttpStatusCode.OK);
        var denied = new Respond(1,HttpStatusCode.Forbidden);
        var run = new NodeTrial();
        var candidates = new[]{redirect,partial,complete,denied}.Select(x =>
            new NodeTrial.Candidate("same label",()=>new FileLane("lane",x))).ToArray();
        var rows = await run.Run(candidates,3,default);
        check(rows.Single(x=>x.Picked).Index==2 && complete.Calls==2,"identity preserved with duplicate labels; two full samples");
        check(rows.Count(x=>x.Passed==0)==3 && redirect.Calls==1 && partial.Calls==1,"403, redirect and short payload excluded");
        check(run.Completed==4 && complete.Closed && partial.Closed && denied.Closed && redirect.Closed,"all transports released");
        check(NodeTrial.Expensive("JP 5x") && NodeTrial.Expensive("US ×10") && NodeTrial.Expensive("倍率 5.0")
            && !NodeTrial.Expensive("0.5x") && !NodeTrial.Expensive("JP 1x"),"skip high multipliers only");
        var steady=NodeTrial.Evaluate(0,"A",[.2,.2],[60,70],"");
        var spike=NodeTrial.Evaluate(1,"B",[.05,.35],[20,80],"");
        var slow=NodeTrial.Evaluate(2,"C",[1,1],[250,290],"");
        var ranked=NodeTrial.Rank([slow,spike,steady],3);
        check(ranked[0].Name=="A" && ranked[0].Speed==2.5 && ranked[0].HeaderMs==65,"steady beats a burst at equal average");
        check(ranked[1].Picked && !ranked[2].Picked && NodeTrial.Rank(ranked,1).Count(x=>x.Picked)==1,"relative cutoff and user limit");
        check(!NodeTrial.Rank(rows.Where(x=>!x.Picked),3).Any(r=>r.Picked),"all failed gives no replacement");
        var wait = new Respond(NodeTrial.Size,HttpStatusCode.OK,5000);
        using var cts = new CancellationTokenSource();
        var task = new NodeTrial().Run([new("wait",()=>new FileLane("wait",wait))],2,cts.Token);
        while (Volatile.Read(ref wait.Calls)==0) await Task.Delay(5);
        cts.Cancel();
        try { await task; throw new Exception("missing cancellation"); } catch (OperationCanceledException) {}
        check(wait.Closed, "cancel releases active trial without a result");
        var original = new Respond(0,HttpStatusCode.Forbidden);
        var one = new Single();
        using var files = new ParallelFiles(original,[new FileLane("one",one)],new RoutingOptions());
        using var invoker = new HttpMessageInvoker(files,false);
        using var file = new HttpRequestMessage(HttpMethod.Get,"https://cdn.syncflow.test/file");
        file.Headers.AcceptEncoding.ParseAdd("identity");
        using var res=await invoker.SendAsync(file,default);
        await res.Content.ReadAsByteArrayAsync();
        check(files.Eligible==1 && files.Lanes[0].Completed==1 && original.Calls==0,"single selected download node works without forcing direct");
        files.Stop();
    }
    sealed class Single : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[512])});
    }
}
