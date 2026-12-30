using System.Reflection;
using System.Net;

namespace SyncFlow;

// Non-public managed layout, verified against reviewed download profiles.
// No patches to binaries, game processes, global proxies or shared handlers.
public sealed class LightlessBridge : IDisposable
{
    private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    public Version? ClientVersion=>plugin.GetType().Assembly.GetName().Version;
    private readonly object owner;
    private readonly FieldInfo clientField;
    private readonly HttpClient original, facade;
    private readonly ParallelFiles? router;
    public ParallelFiles Router=>router??throw new InvalidOperationException();
    internal MoonTrial? Trial {get;}
    public bool Bound=>ReferenceEquals(clientField.GetValue(owner),facade);
    internal static object Get(object o,string name)
    {
        for(var t=o.GetType();t!=null;t=t.BaseType)
            if(t.GetField(name,Flags|BindingFlags.DeclaredOnly) is {} f)return f.GetValue(o)??throw new InvalidOperationException();
        throw new MissingFieldException();
    }
    internal static object Instance(object exposed)
    {
        if(exposed.GetType().FullName!="Dalamud.Plugin.ExposedPlugin")throw new NotSupportedException();
        return Get(Get(exposed,"<plugin>P"),"instance");
    }
    private readonly object plugin;
    public bool Matches(object exposed)=>ReferenceEquals(Instance(exposed),plugin) && Bound;
    public LightlessBridge(object exposed,FileLane[] lanes,RoutingOptions? options=null)
        : this(exposed,lanes,options,false) { }
    internal static LightlessBridge ForTrial(object exposed)=>new(exposed,[],null,true);
    private LightlessBridge(object exposed,FileLane[] lanes,RoutingOptions? options,bool trial)
    {
        plugin=Instance(exposed);
        var type=plugin.GetType();
        if(!Compatibility.Accept(type,Get(exposed,"<plugin>P")))throw new NotSupportedException();
        var lifecycle=Get(plugin,"_lifecycle");
        if(Get(lifecycle,"_hostStarted") is not true||Get(lifecycle,"_disposeStarted") is not 0)throw new InvalidOperationException();
        var host=Get(lifecycle,"_host");
        var services=(IServiceProvider)host.GetType().GetProperty("Services",Flags)!.GetValue(host)!;
        var orchestrator=type.Assembly.GetType("LightlessSync.WebAPI.Files.FileTransferOrchestrator",true)!;
        owner=services.GetService(orchestrator)??throw new InvalidOperationException();
        clientField=orchestrator.GetField("_httpClient",Flags)!;
        if(owner.GetType()!=orchestrator||clientField.FieldType!=typeof(HttpClient)||!clientField.IsInitOnly)throw new NotSupportedException();
        original=(HttpClient)clientField.GetValue(owner)!;
        if(original.GetType()!=typeof(HttpClient) || Get(original,"_handler") is not SocketsHttpHandler h ||
           h.AllowAutoRedirect||h.UseCookies||original.DefaultRequestHeaders.NonValidated.Any(x=>!x.Key.Equals("User-Agent",StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException();
        HttpMessageHandler handler;
        if(trial)handler=Trial=new MoonTrial(owner,h);
        else handler=router=new ParallelFiles(h,lanes,options);
        facade=new HttpClient(handler){Timeout=original.Timeout,DefaultRequestVersion=original.DefaultRequestVersion,
          DefaultVersionPolicy=original.DefaultVersionPolicy,MaxResponseContentBufferSize=original.MaxResponseContentBufferSize};
        foreach(var header in original.DefaultRequestHeaders.NonValidated)
            facade.DefaultRequestHeaders.TryAddWithoutValidation(header.Key,header.Value);
        if(!ReferenceEquals(clientField.GetValue(owner),original))throw new InvalidOperationException();
        clientField.SetValue(owner,facade);
    }
    public void Dispose()
    {
        // Calls that already read the facade remain valid and use the stock handler.
        // Only our own lane handlers are drained. Never dispose the borrowed client.
        router?.Stop();
        Trial?.Stop();
        if(Bound)clientField.SetValue(owner,original);
    }
}
