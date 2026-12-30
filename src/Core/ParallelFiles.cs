using System.Net;
using System.Reflection;
namespace SyncFlow;

public sealed class FileLane(string name,HttpMessageHandler handler)
{
    public string Name {get;}=name;
    private HttpMessageInvoker? transport=new(handler);
    internal HttpMessageInvoker Transport=>transport??throw new ObjectDisposedException(nameof(FileLane));
    internal void Release()=>Interlocked.Exchange(ref transport,null)?.Dispose();
    public int Active, Completed, Failures, Cancelled;
    public long Bytes, LastMilliseconds;
    private static SocketsHttpHandler Base(bool login) => new(){
        UseCookies=false,AllowAutoRedirect=false,UseProxy=false,AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromSeconds(login ? 6 : 13),MaxConnectionsPerServer=login ? 4 : 2,MaxResponseDrainSize=0,
        PooledConnectionIdleTimeout=TimeSpan.FromSeconds(login ? 60 : 6),PooledConnectionLifetime=TimeSpan.FromMinutes(2)
    };
    public static FileLane SubscriptionNode(string label,string file,string hash,string body,int id,bool login=false)
    {
        var h=Base(login);
        var slots=new SemaphoreSlim(login ? 6 : 3);
        h.ConnectCallback=(ctx,ct)=>FilePipe.Open(file,hash,body,id,slots,ctx,ct);
        return new FileLane(label,h);
    }
    public static FileLane Manual(Route route,NetworkCredential? credentials=null,bool login=false)
    {
        var h=Base(login);
        if(route.Address!=null){h.UseProxy=true;h.Proxy=new WebProxy(route.Address){Credentials=credentials};}
        return new FileLane(route.Label,h);
    }
}

// Scoped to Lightless FileTransferOrchestrator, never attached to a shared handler.
public sealed partial class ParallelFiles : HttpMessageHandler
{
    public readonly FileLane[] Lanes;
    private readonly HttpMessageInvoker origin;
    private readonly object gate=new();
    private int next;
    private bool ended,disposed;
    public int Peak, Bypassed, Eligible;
    public string Reason {get;private set;}="";
    public bool Active {get {lock(gate)return !ended;}}
    public ParallelFiles(HttpMessageHandler original,FileLane[] lanes,RoutingOptions? options=null,TimeProvider? time=null)
    {
        if(lanes.Length<1 || lanes.Length>(options?.Routes==null?6:Capacity))throw new ArgumentOutOfRangeException(nameof(lanes));
        origin=new HttpMessageInvoker(original,disposeHandler:false);
        Lanes=lanes;
        if(options?.Routes is {} routes){
            if(routes.Count is <1 or >Capacity)throw new ArgumentOutOfRangeException(nameof(options));
            tested=true;
            foreach(var (host,route) in routes){
                if(route.Index<0||route.Index>=lanes.Length)throw new ArgumentOutOfRangeException(nameof(options));
                hosts.Add(host,new Group(lanes.Length,route));
            }
        }
        clock=time??TimeProvider.System;
    }
    public static bool IsFile(HttpRequestMessage req)
    {
        if(req.Method!=HttpMethod.Get||req.Content!=null||req.RequestUri is not {IsAbsoluteUri:true,Scheme:"https",Port:443,IsLoopback:false,UserInfo:"",Fragment:""} u || !Probe.DownloadHost(u))return false;
        // Only the anonymous, identity-encoded CDN body in reviewed releases matches.
        // Preserve Range/If-Range on the original transport so resume decisions stay upstream.
        if(req.Headers.AcceptEncoding.Count!=1||!req.Headers.AcceptEncoding.First().Value.Equals("identity",StringComparison.OrdinalIgnoreCase))return false;
        foreach(var h in req.Headers.NonValidated)
            if(!h.Key.Equals("Accept-Encoding",StringComparison.OrdinalIgnoreCase)&&
               !h.Key.Equals("User-Agent",StringComparison.OrdinalIgnoreCase))return false;
        return true;
    }
    public void Stop(string reason="已关闭")
    {
        lock(gate){if(!ended){ended=true;Reason=reason;} Drain();}
    }
    private void Drain()
    {
        if(ended&&!disposed&&Lanes.All(x=>x.Active==0))
        {
            disposed=true;
            foreach(var lane in Lanes)lane.Release();
        }
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        if(IsFile(req) && Reserve(req.RequestUri!.IdnHost.TrimEnd('.')) is {} lane)return RouteFile(lane,req,ct);
        Interlocked.Increment(ref Bypassed);
        return origin.SendAsync(req,ct);
    }
    private async Task<HttpResponseMessage> RouteFile(Pick pick,HttpRequestMessage req,CancellationToken ct)
    {
        var lane=Lanes[pick.Index];
        long start=clock.GetTimestamp();

        int released=0;
        void Finish(bool ok,bool cancelled,string why,long bytes=0)
        {
            if(Interlocked.Exchange(ref released,1)!=0)return;
            lock(gate){
                lane.Active--;
                long now=clock.GetTimestamp();
                double elapsed=clock.GetElapsedTime(start,now).TotalMilliseconds;
                lane.LastMilliseconds=(long)elapsed;
                pick.Group.Busy[pick.Index]--;
                if(ok)lane.Completed++;
                else if(cancelled)lane.Cancelled++;
                else {lane.Failures++; if(!ended){ended=true;Reason=why;}}
                Drain();
            }
        }
        HttpResponseMessage? response=null;
        try
        {
            using var copy=new HttpRequestMessage(HttpMethod.Get,req.RequestUri){
                Version=HttpVersion.Version20,VersionPolicy=HttpVersionPolicy.RequestVersionOrLower
            };
            foreach(var h in req.Headers.NonValidated)copy.Headers.TryAddWithoutValidation(h.Key,h.Value);
            response=await lane.Transport.SendAsync(copy,ct).ConfigureAwait(false);

            response.RequestMessage=req;
            if(!response.IsSuccessStatusCode){
                var code=(int)response.StatusCode;
                Finish(false,code is 301 or 302 or 303 or 307 or 308,"HTTP "+code+"，新请求恢复原版");
                return response;
            }
            var content=response.Content;
            var source=await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var meter=new CountedBody(source,content,lane,content.Headers.ContentLength,Finish);
            var replacement=new StreamContent(meter);
            foreach(var header in content.Headers.NonValidated)
                replacement.Headers.TryAddWithoutValidation(header.Key,header.Value);
            response.Content=replacement;
            return response;
        }
        catch(Exception ex){
            response?.Dispose();
            Finish(false,ct.IsCancellationRequested,"线路连接失败，新请求恢复原版");
            if(ct.IsCancellationRequested)throw new OperationCanceledException(ct);
            if(ex is HttpRequestException)throw;
            throw new HttpRequestException("SyncFlow transport failed");
        }
    }
    protected override void Dispose(bool disposing){if(disposing)Stop();base.Dispose(disposing);}
}

internal sealed class CountedBody(Stream source,HttpContent original,FileLane lane,long? expected,
    Action<bool,bool,string,long> finish):Stream
{
    private long received;
    private int closed;
    private int Add(int n,int asked)
    {
        if(n>0){received+=n;Interlocked.Add(ref lane.Bytes,n);}
        else if(asked>0)finish(received>0&&(!expected.HasValue||received==expected),false,"文件响应不完整，新请求恢复原版",received);
        return n;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)
    {
        try{return Add(await source.ReadAsync(b,ct).ConfigureAwait(false),b.Length);}
        catch{finish(false,ct.IsCancellationRequested,"文件读取失败，新请求恢复原版",received);throw;}
    }
    public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken ct)=>ReadAsync(b.AsMemory(o,n),ct).AsTask();
    public override int Read(byte[] b,int o,int n)
    {
        try{return Add(source.Read(b,o,n),n);}
        catch{finish(false,false,"文件读取失败，新请求恢复原版",received);throw;}
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && Interlocked.Exchange(ref closed,1)==0){
            try{original.Dispose();}finally{finish(received>0&&received==expected,true,"",received);}
        }
        base.Dispose(disposing);
    }
    public override bool CanRead=>source.CanRead;
    public override bool CanWrite=>false;
    public override bool CanSeek=>false;
    public override long Length=>expected??throw new NotSupportedException();
    public override long Position{get=>received;set=>throw new NotSupportedException();}
    public override void Flush(){}
    public override void SetLength(long n)=>throw new NotSupportedException();
    public override long Seek(long o,SeekOrigin so)=>throw new NotSupportedException();
    public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
}
