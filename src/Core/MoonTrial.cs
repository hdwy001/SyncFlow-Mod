using System.Reflection;

namespace SyncFlow;

// Only the current Lightless session supplies destinations. Let Lightless construct
// its native speed-test request. No copied credentials, signed URLs or request logs.
internal sealed class MoonTrial : HttpMessageHandler
{
    private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private readonly object owner, catalog, connection;
    private readonly MethodInfo send;
    private readonly HttpMessageInvoker ordinary;
    private sealed record Scope(Uri Destination, FileLane Lane) { internal int Sent; }
    private readonly AsyncLocal<Scope?> scope=new();
    private volatile bool stopped;
    internal readonly Uri[] Servers;
    private static object Property(object instance,string name) =>
        instance.GetType().GetProperty(name,Flags)?.GetValue(instance) ?? throw new InvalidOperationException();
    private object Current()=>Property(Property(owner,"DownloadCatalog"),"Servers");
    internal bool CurrentSession {
        get { try{return !stopped && ReferenceEquals(catalog,Current());} catch{return false;} }
    }
    internal static Uri[] Targets(IEnumerable<string> raw)
    {
        var result=new Dictionary<string,Uri>(StringComparer.OrdinalIgnoreCase);
        foreach(var text in raw){
            if(Probe.Target(text) is not {} uri || uri.Query!="" || uri.Host.EndsWith('.'))continue;
            var destination=new Uri(uri,"speedtest/run");
            result.TryAdd(destination.IdnHost,destination);
        }
        if(result.Count>ParallelFiles.Capacity)throw new NotSupportedException();
        return result.Values.ToArray();
    }
    internal MoonTrial(object service,HttpMessageHandler original)
    {
        owner=service;
        catalog=Current();
        connection=Property(catalog,"Connection");
        Servers=Targets((IEnumerable<string>)Property(catalog,"Servers"));
        if(Servers.Length==0)throw new InvalidOperationException();
        send=Sender(service.GetType(),connection.GetType());
        ordinary=new HttpMessageInvoker(original,false);
    }
    internal static MethodInfo Sender(Type serviceType,Type connectionType) =>
        serviceType.GetMethods(Flags).Single(m=>{
            if(m.Name!="SendRequestAsync"||m.ReturnType!=typeof(Task<HttpResponseMessage>))return false;
            var p=m.GetParameters().Select(a=>a.ParameterType).ToArray();
            return p.Length is 5 or 7 && p[0]==connectionType && p[1]==typeof(HttpMethod)
                && p[2]==typeof(Uri) && (p[3]==typeof(CancellationToken)||p[3]==typeof(CancellationToken?))
                && p[4]==typeof(HttpCompletionOption) && (p.Length==5 ||
                (p[5]==typeof(Action<HttpRequestMessage>) && p[6]==typeof(bool)));
        });
    internal void Stop()=>stopped=true;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var step=scope.Value;
        if(step==null)return ordinary.SendAsync(request,ct);
        if(stopped || request.Method!=HttpMethod.Get || request.Content!=null ||
           request.RequestUri!=step.Destination || Interlocked.Increment(ref step.Sent)!=1)
            throw new InvalidOperationException("Unexpected speed-test route");
        request.Version=System.Net.HttpVersion.Version20;
        request.VersionPolicy=HttpVersionPolicy.RequestVersionOrLower;
        return step.Lane.Transport.SendAsync(request,ct);
    }
    internal async Task<HttpResponseMessage> Sample(FileLane lane,Uri destination,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!CurrentSession || !Servers.Contains(destination))throw new InvalidOperationException();
        var step=scope.Value=new Scope(destination,lane);
        try{
            object?[] args=send.GetParameters().Length==5
                ? [connection,HttpMethod.Get,destination,token,HttpCompletionOption.ResponseHeadersRead]
                : [connection,HttpMethod.Get,destination,token,HttpCompletionOption.ResponseHeadersRead,null,false];
            var res=await ((Task<HttpResponseMessage>)send.Invoke(owner,args)!).ConfigureAwait(false);
            if(step.Sent==1 && CurrentSession)return res;
            res.Dispose();
            throw new InvalidOperationException();
        }
        finally{scope.Value=null;}
    }
}
