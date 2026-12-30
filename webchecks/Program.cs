// Local smoke test for the built DLL, its embedded assets and loopback server.
// Run from the project root with the client folder (CN or Global) and its API folder.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Net;
using System.Text.Json;

var context=AssemblyLoadContext.Default;
context.Resolving+=(c,n)=>{
    var location=Path.GetFullPath(Path.Combine(args[1],n.Name+".dll"));
    return File.Exists(location)?c.LoadFromAssemblyPath(location):null;
};
var plugin=context.LoadFromAssemblyPath(Path.GetFullPath($"dist/{args[0]}/SyncFlow.dll"));
var type=plugin.GetType("SyncFlow.Plugin",true)!;
var instance=RuntimeHelpers.GetUninitializedObject(type);
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
FieldInfo Field(string key)=>type.GetField(key,flags)!;
void Invoke(string method,params object[] values)=>type.GetMethod(method,flags)!.Invoke(instance,values);
foreach(string key in new[]{"uiQueue","savedSources","nodes"})Field(key).SetValue(instance,Activator.CreateInstance(Field(key).FieldType));
Field("webUiPort").SetValue(instance,26712);
var sources=(System.Collections.IList)Field("savedSources").GetValue(instance)!;
var source=plugin.GetType("SyncFlow.SavedSource",true)!;
sources.Add(JsonSerializer.Deserialize("""{"Name":"test","Url":"https://example.invalid/secret-token","Content":"secret-data"}""",source));
Invoke("StartWebUi",false);
try{
    var url=(string)type.GetProperty("WebUiUrl",flags)!.GetValue(instance)!;
    using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(url)};
    var html=await http.GetStringAsync("/");
    if(!html.Contains("src=\"/icon.png\"")||!html.Contains("href=\"/icon.png\""))throw new Exception("markup");
    foreach(string path in new[]{"/icon.png","/favicon.ico"}){
        var bytes=await http.GetByteArrayAsync(path);
        if(!File.ReadAllBytes("assets/icon.png").SequenceEqual(bytes))throw new Exception("embedded image");
    }
    async Task<string> Pump(Task<HttpResponseMessage> task){
        while(!task.IsCompleted){Invoke("DrainUiQueue");await Task.Delay(5);}
        return await (await task).EnsureSuccessStatusCode().Content.ReadAsStringAsync();
    }
    var json=await Pump(http.GetAsync("/api/state"));
    if(json.Contains("secret-")||!json.Contains("\"remember\":true"))throw new Exception("state");
    var res=await http.PostAsync("/api/direct",new StringContent("{}"));
    if(res.StatusCode!=HttpStatusCode.Forbidden)throw new Exception("Origin");
    http.DefaultRequestHeaders.Add("Origin",url.TrimEnd('/'));
    if(!(await Pump(http.PostAsync("/api/direct",new StringContent("{\"enabled\":true}")))).Contains("\"addDirect\":true"))throw new Exception("same origin");
    var settings=await Pump(http.PostAsync("/api/routing",new StringContent("""{"adaptive":true,"seconds":600}""")));
    if(!html.Contains("按下载主机自动选路")||!settings.Contains("\"adaptive\":true")||!settings.Contains("\"refreshSeconds\":600")||!settings.Contains("\"hosts\":[]"))throw new Exception("routing");
    var laneType=plugin.GetType("SyncFlow.FileLane",true)!;
    var lanes=Array.CreateInstance(laneType,2);
    for(int i=0;i<2;i++)lanes.SetValue(Activator.CreateInstance(laneType,"lane"+i,new LocalContent()),i);
    using var origin=new LocalContent();
    using var router=(HttpMessageHandler)Activator.CreateInstance(Field("stats").FieldType,origin,lanes,null,null)!;
    using var invoker=new HttpMessageInvoker(router,false);
    using var req=new HttpRequestMessage(HttpMethod.Get,"https://cdn.syncflow.test/private?sig=secret-query");
    req.Headers.AcceptEncoding.ParseAdd("identity");
    using var response=await invoker.SendAsync(req,default);
    await response.Content.ReadAsByteArrayAsync();
    var fake=RuntimeHelpers.GetUninitializedObject(Field("bridge").FieldType);
    fake.GetType().GetField("<Router>k__BackingField",flags)!.SetValue(fake,router);
    Field("routingSession").SetValue(instance,"current");
    Field("bridge").SetValue(instance,fake);
    Field("stats").SetValue(instance,router);
    foreach(var (action,policy) in new[]{("pin",1),("reset",1),("stock",-2),("auto",-1)}){
        var post=JsonSerializer.Serialize(new {session="current",host="cdn.syncflow.test",action,index=1});
        var result=await Pump(http.PostAsync("/api/host",new StringContent(post)));
        using var parsed=JsonDocument.Parse(result);
        var row=parsed.RootElement.GetProperty("state").GetProperty("hosts")[0];
        if(result.Contains("secret-")||result.Contains("private")||row.GetProperty("Policy").GetInt32()!=policy||
            row.GetProperty("Lanes")[0].GetProperty("Samples").GetInt32()!=(action=="pin"?1:0))throw new Exception("host action "+action);
    }
    Console.WriteLine("PASS host snapshots, pin, reset, stock and auto, routing settings, "+args[0]+" WebUI, embedded PNG, tab icon, legacy saved group, redacted state, local POST");
}finally{Invoke("StopWebUi",false);}

sealed class LocalContent : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        =>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[65536])});
}
