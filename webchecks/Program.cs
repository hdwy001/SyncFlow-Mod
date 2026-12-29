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
    Console.WriteLine("PASS "+args[0]+" WebUI, embedded PNG, tab icon, legacy saved group, redacted state, local POST");
}finally{Invoke("StopWebUi",false);}
