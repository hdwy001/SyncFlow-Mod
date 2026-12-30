// Use released Lightless and Dalamud types with empty containers and a
// synthetic HTTP handler. No service, game, secrets or account required.
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using SyncFlow;

string dal = Path.GetFullPath(args[0]), ll = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (context, name) => {
    foreach (var dir in new[] { dal, ll }) {
        string path = Path.Combine(dir, name.Name + ".dll");
        if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
    }
    return null;
};
Assembly Load(string dir, string name) => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(dir, name + ".dll"));
var api = Load(dal, "Dalamud");
var client = Load(ll, "LightlessSync");
Check(LoginBridge.CompatibleProfile(Compatibility.LoginProfile(client)), "login logic profile recognized");
var hosting = Load(ll, "Microsoft.Extensions.Hosting");
static object Empty(Assembly asm, string name)
{
    object item = RuntimeHelpers.GetUninitializedObject(asm.GetType(name, true)!);
    GC.SuppressFinalize(item);
    return item;
}
const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
static void Set(object o, string name, object value) => o.GetType().GetField(name, flags)!.SetValue(o, value);
var host = Empty(hosting, "Microsoft.Extensions.Hosting.Internal.Host");
var lifecycle = Empty(client, "LightlessSync.PluginLifecycle");
var plugin = Empty(client, "LightlessSync.Plugin");
var local = Empty(api, "Dalamud.Plugin.Internal.Types.LocalPlugin");
var exposed = Empty(api, "Dalamud.Plugin.ExposedPlugin");
var token = Empty(client, "LightlessSync.WebAPI.SignalR.TokenProvider");
var hub = Empty(client, "LightlessSync.WebAPI.SignalR.HubFactory");
var routes = Empty(client, "LightlessSync.WebAPI.Routing.GatewayRouteService");
Set(host, "<Services>k__BackingField", new Services(token, hub, routes));
Set(lifecycle, "_host", host);
Set(lifecycle, "_hostStarted", true);
Set(plugin, "_lifecycle", lifecycle);
Set(local, "instance", plugin);
Set(exposed, "<plugin>P", local);
using var stock = new HttpClient(new SocketsHttpHandler {
    UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
    ConnectCallback = (_, _) => throw new IOException("no outbound traffic")
});
stock.DefaultRequestHeaders.UserAgent.ParseAdd("LightlessSync/3.3.3");
Set(token, "_httpClient", stock);
Set(hub, "<serviceHttpClient>P", stock);
Set(routes, "_http", stock);
HttpClient Token() => (HttpClient)LightlessBridge.Get(token, "_httpClient");
HttpClient Socket() => (HttpClient)LightlessBridge.Get(hub, "<serviceHttpClient>P");
HttpClient Health() => (HttpClient)LightlessBridge.Get(routes, "_http");
void Check(bool b, string msg) { if (!b) throw new Exception(msg); Console.WriteLine("ok " + msg); }
Check(LoginBridge.Recognized(new Version(3,3,3,1),new Guid("8992dc8b-852e-4a6d-be74-5160de996d0d")), "3.3.3.1 known build accepted");
Check(!LoginBridge.Recognized(new Version(3,3,3,1),Guid.Empty) && !LoginBridge.CompatibleProfile("changed"), "unreviewed identity cannot skip profile check");
Set(lifecycle,"_hostStarted",false);
try { using var early = new LoginBridge(exposed); throw new Exception("early start"); } catch(LoginIssue e) { Check(e.Retry,"startup delay is recoverable"); }
Set(lifecycle,"_hostStarted",true);
using var bridge = new LoginBridge(exposed);
var fake = new Fake();
bridge.Bind(new FileLane("test", fake));
Check(bridge.Matches(exposed) && Token()!=stock && Socket()!=stock && Health()!=stock, "all three scoped adapters bound");
Check(Token().DefaultRequestHeaders.UserAgent.ToString() == stock.DefaultRequestHeaders.UserAgent.ToString(), "preserved client headers");
var readPublic = client.GetType("LightlessSync.WebAPI.Routing.GatewayDiscovery", true)!
    .GetMethod("ReadPublicAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
await (Task<byte[]>)readPublic.Invoke(null, [Health(), new Uri(LoginRoute.Ready), 4096, CancellationToken.None])!;
using var response = await Token().PostAsync("https://sync.lightless-sync.org/test", new StringContent("fixture"));
Check(fake.Count == 2 && bridge.Session!.InUse, "ready then single POST on same lane");
using var ws = new ClientWebSocket();
try { await ws.ConnectAsync(new Uri("wss://sync.lightless-sync.org/fixture"), Socket(), default); }
catch (WebSocketException) { } // stub intentionally returns 200, not 101
Check(fake.Count == 3 && fake.Upgrade, "real ClientWebSocket handshake request uses pinned lane");
Set(local, "instance", Empty(client, "LightlessSync.Plugin"));
Check(!bridge.Matches(exposed), "reloaded Lightless instance invalidates bridge");
Set(local, "instance", plugin);
bridge.Dispose();
Check(Token()==stock && Socket()==stock && Health()==stock, "all native references restored");
using var other = new HttpClient();
using var retry = new LoginBridge(exposed);
Set(hub, "<serviceHttpClient>P", other);
try { retry.Bind(new FileLane("test", new Fake())); throw new Exception("expected binding failure"); }
catch (InvalidOperationException) { }
Check(Token()==stock && Socket()==other && Health()==stock, "partial install rolled back without overwriting new owner");
Console.WriteLine($"PASS {api.GetName().Version} / {client.GetName().Version}");

sealed class Services(params object[] services) : IServiceProvider
{
    public object? GetService(Type t) => services.SingleOrDefault(x => x.GetType() == t);
}
sealed class Fake : HttpMessageHandler
{
    public int Count;
    public bool Upgrade;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Count++;
        Upgrade = req.Headers.Upgrade.Any();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content = new StringContent("ok")});
    }
}
