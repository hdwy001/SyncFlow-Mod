using System.Net;
using System.Net.WebSockets;
using SyncFlow;

internal static class LoginTests
{
    private sealed class Stub : HttpMessageHandler
    {
        public int Count;
        public bool Closed, Fail, Private;
        public TaskCompletionSource? Hold;
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Count++;
            Private |= r.RequestUri!.AbsoluteUri != LoginRoute.Ready || r.Method != HttpMethod.Get ||
                r.Content != null || r.Headers.Authorization != null || r.Headers.Contains("Cookie");
            if (Hold != null) await Hold.Task.WaitAsync(ct);
            if (Fail) throw new HttpRequestException();
            return new HttpResponseMessage(Status) {Content = new StringContent("ok")};
        }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        check(LoginRoute.Score([120,120,120]) < LoginRoute.Score([20,20,700]), "stable beats jitter");
        check(double.IsInfinity(LoginRoute.Score([10,10,1800])), "one timeout disqualifies candidate");
        using var stock = new Stub();
        var failed = new Stub { Fail = true };
        var fastest = new Stub();
        var best = await LoginRoute.Choose(new Stub { Fail = true },
            [new("failed", failed), new("best", fastest)], default);
        check(best.Winner?.Name == "best" && fastest.Count == 3 && !fastest.Private && failed.Closed, "anonymous three pass selection and cleanup");
        check(best.Results.Length==3 && best.Results[2].Chosen && best.Results[2].Success==3 && best.Results[1].Success==0,"login metrics follow chosen node and rejected node");
        best.Winner!.Release();
        var close = new Stub();
        var same = await LoginRoute.Choose(stock, [new("near", close)], default);
        check(same.Winner == null && close.Closed && !stock.Closed, "near tie keeps native");
        var bad = new Stub {Status = HttpStatusCode.Redirect};
        check((await LoginRoute.Choose(stock, [new("bad", bad)], default)).Winner == null && bad.Count == 1, "no redirect");
        var held = new Stub {Hold = new()};
        using var cancel = new CancellationTokenSource();
        var pending = LoginRoute.Choose(stock, [new("held", held)], cancel.Token);
        cancel.Cancel();
        try { await pending; throw new Exception("missing cancellation"); } catch (OperationCanceledException) { }
        check(held.Closed && !stock.Closed, "cancel frees candidate only");

        var proxy = new Stub();
        using var session = new LoginRoute(stock, new("chosen", proxy));
        using var auth = new HttpClient(new LoginRoute.Handler(session, LoginRoute.Role.Token));
        using var health = new HttpClient(new LoginRoute.Handler(session, LoginRoute.Role.Health));
        const string endpoint = "https://sync.lightless-sync.org/fixture";
        using var early = await auth.PostAsync(endpoint, null);
        check(proxy.Count == 0 && !session.InUse, "no switch before native selection");
        using var ready = await health.GetAsync(LoginRoute.Ready);
        foreach (var url in new[]{"http://sync.lightless-sync.org/", "https://sync.lightless-sync.org:444/",
                 "https://sync.lightless-sync.org.example.org/", "https://gateway1-fr.lightless-sync.org/"})
            using (await auth.GetAsync(url)) { }
        check(proxy.Count == 1 && session.InUse, "non-main origins keep stock handler");
        int baseline = stock.Count;
        foreach (var status in new[]{HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.TooManyRequests})
        {
            proxy.Status = status;
            int before = proxy.Count;
            using var result = await auth.PostAsync(endpoint, new StringContent("mock"));
            check(result.StatusCode == status && stock.Count == baseline && proxy.Count == before + 1 &&
                !session.Stopped, "no replay or switch on " + status);
        }
        proxy.Fail = true;
        int calls = proxy.Count;
        try { using var response = await auth.PostAsync(endpoint, null); throw new Exception("failure swallowed"); }
        catch (HttpRequestException) { }
        check(session.Stopped && proxy.Count == calls+1 && stock.Count == baseline, "transport fault stops without replay");
        using var after = await auth.PostAsync(endpoint, null);
        check(stock.Count == baseline+1 && proxy.Closed, "next request returned to stock");

        using var timeout = new LoginRoute(stock, new FileLane("timeout", new Stub { Hold = new() }));
        using var slow = new HttpClient(new LoginRoute.Handler(timeout, LoginRoute.Role.Health));
        using var limit = new CancellationTokenSource();
        var delayed = slow.GetAsync(LoginRoute.Ready, limit.Token);
        limit.Cancel();
        try { await delayed; throw new Exception("deadline ignored"); } catch (OperationCanceledException) { }
        check(timeout.Stopped, "readiness deadline restores native routing");
        var drain = new Stub { Hold = new() };
        using var active = new LoginRoute(stock, new("drain", drain));
        using var client = new HttpClient(new LoginRoute.Handler(active, LoginRoute.Role.Health));
        var running = client.GetAsync(LoginRoute.Ready);
        active.Dispose();
        check(!drain.Closed, "stop lets existing request complete");
        drain.Hold.SetResult();
        using var finished = await running;
        check(drain.Closed && !stock.Closed, "released after drain");
    }

    internal static async Task Loop(string proxy)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        using var stock = new Stub {Fail=true};
        var address = Route.Parse(proxy)!;
        var lane = FileLane.Manual(address, login:true);
        if (Environment.GetEnvironmentVariable("SYNCFLOW_ENGINE") is { } engine)
        {
            lane.Release();
            string body = $"proxies:\n  - {{name: fixture, type: http, server: 127.0.0.1, port: {address.Address!.Port}}}";
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(engine)));
            lane = FileLane.SubscriptionNode("local", engine, digest, body, 0, login:true);
        }
        var result = await LoginRoute.Choose(stock, [lane], ct);
        using var session = new LoginRoute(stock, result.Winner ?? throw new Exception("probe failed"));
        using var health = new HttpClient(new LoginRoute.Handler(session, LoginRoute.Role.Health));
        using var client = new HttpClient(new LoginRoute.Handler(session, LoginRoute.Role.Socket));
        using var token = new HttpClient(new LoginRoute.Handler(session, LoginRoute.Role.Token));
        using var ready = await health.GetAsync(LoginRoute.Ready, ct);
        using var post = await token.PostAsync("https://sync.lightless-sync.org/fixture", new StringContent("mock"), ct);
        post.EnsureSuccessStatusCode();
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri("wss://sync.lightless-sync.org/socket"), client, ct);
        for (int i=0; i<100; i++)
        {
            if (i==50) session.Dispose();
            byte[] bytes = BitConverter.GetBytes(i), received = new byte[16];
            await ws.SendAsync(bytes.AsMemory(), WebSocketMessageType.Binary, true, ct);
            var r = await ws.ReceiveAsync(received.AsMemory(), ct);
            if (r.Count != 4 || !r.EndOfMessage || BitConverter.ToInt32(received)!=i) throw new IOException();
        }
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct);
        Console.WriteLine("PASS proxy TLS readiness + POST + WSS 100 echoes, including 50 after stop");
    }
}
