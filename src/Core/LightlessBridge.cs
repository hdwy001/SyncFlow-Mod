using System.Reflection;
using System.Net;

namespace SyncFlow;

// Non-public managed layout, pinned to the inspected stock release.
// No patches to binaries, game processes, global proxies or shared handlers.
public sealed class LightlessBridge : IDisposable
{
    private const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    private static readonly (Version Version, Guid Mvid)[] Supported=
    {
        (new Version(3,3,3,0), new Guid("9c8d9242-c6f4-4787-b500-31b5931a6664")),
        (new Version(3,3,3,1), new Guid("8992dc8b-852e-4a6d-be74-5160de996d0d")),
    };
    private readonly object owner;
    private readonly FieldInfo clientField;
    private readonly HttpClient original, facade;
    public ParallelFiles Router {get;}
    public bool Bound=>ReferenceEquals(clientField.GetValue(owner),facade);
    private static object Get(object o,string name)
    {
        for(var t=o.GetType();t!=null;t=t.BaseType)
            if(t.GetField(name,Flags|BindingFlags.DeclaredOnly) is {} f)return f.GetValue(o)??throw new InvalidOperationException();
        throw new MissingFieldException();
    }
    private static object Instance(object exposed)
    {
        if(exposed.GetType().FullName!="Dalamud.Plugin.ExposedPlugin")throw new NotSupportedException();
        return Get(Get(exposed,"<plugin>P"),"instance");
    }
    private readonly object plugin;
    public bool Matches(object exposed)=>ReferenceEquals(Instance(exposed),plugin) && Bound;
    public LightlessBridge(object exposed,FileLane[] lanes)
    {
        plugin=Instance(exposed);
        var type=plugin.GetType();
        var ver=type.Assembly.GetName().Version;
        var mvid=type.Module.ModuleVersionId;
        if(type.FullName!="LightlessSync.Plugin"||!Supported.Any(s=>s.Version==ver && s.Mvid==mvid))throw new NotSupportedException();
        var lifecycle=Get(plugin,"_lifecycle");
        if(Get(lifecycle,"_hostStarted") is not true||Get(lifecycle,"_disposeStarted") is not 0)throw new InvalidOperationException();
        var host=Get(lifecycle,"_host");
        var services=(IServiceProvider)host.GetType().GetProperty("Services",Flags)!.GetValue(host)!;
        var orchestrator=type.Assembly.GetType("LightlessSync.WebAPI.Files.FileTransferOrchestrator",true)!;
        owner=services.GetService(orchestrator)??throw new InvalidOperationException();
        clientField=orchestrator.GetField("_httpClient",Flags)!;
        original=(HttpClient)clientField.GetValue(owner)!;
        if(original.GetType()!=typeof(HttpClient) || Get(original,"_handler") is not SocketsHttpHandler h ||
           h.AllowAutoRedirect||h.UseCookies||original.DefaultRequestHeaders.NonValidated.Any(x=>!x.Key.Equals("User-Agent",StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException();
        Router=new ParallelFiles(h,lanes);
        facade=new HttpClient(Router){Timeout=original.Timeout,DefaultRequestVersion=original.DefaultRequestVersion,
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
        Router.Stop();
        if(Bound)clientField.SetValue(owner,original);
    }
}
