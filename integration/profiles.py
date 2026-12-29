"""Build only synthetic code. Vary a patch version, table indexes, and finally the GET operation."""
import pathlib, subprocess, tempfile, shutil
root=pathlib.Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory() as tmp:
    work=pathlib.Path(tmp)
    def build(where,program,version,exe=False):
        d=work/where
        d.mkdir()
        output="Exe" if exe else "Library"
        (d/"fixture.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
        <PropertyGroup><OutputType>{output}</OutputType><TargetFramework>net10.0</TargetFramework>
        <AssemblyVersion>{version}</AssemblyVersion><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>""")
        (d/"Fixture.cs").write_text(program)
        if exe:shutil.copyfile(root/"src/Core/Compatibility.cs",d/"Compatibility.cs")
        subprocess.run(["dotnet","build","-c","Release","-v","quiet"],cwd=d,check=True,stdout=subprocess.DEVNULL)
        return d/"bin/Release/net10.0/fixture.dll"
    source="""namespace LightlessSync.WebAPI.Files;
    class FileTransferOrchestrator {
        public async Task<HttpResponseMessage> SendRequestInternalAsync(HttpClient c, Uri u) {
            var request = new HttpRequestMessage(HttpMethod.Get,u);
            return await c.SendAsync(request);
        }
    }"""
    patch=source.replace("class FileTransfer", "class NewUi { public string Title()=>DateTime.Now.ToString(); } class FileTransfer")
    files=[build("first",source,"3.0.0.1"),build("patch",patch,"3.0.0.2"),
        build("drift",patch.replace("HttpMethod.Get","HttpMethod.Head"),"3.0.0.3")]
    checker=build("checker",'''using SyncFlow;
    using System.Runtime.Loader;
    var profiles=args.Select(path=>{
        using var file=File.OpenRead(path);
        var assembly=new AssemblyLoadContext(null,true).LoadFromStream(file);
        return Compatibility.Profile(assembly,path);
    }).ToArray();
    if(profiles[0]!=profiles[1]||profiles[1]==profiles[2]||profiles.Any(Compatibility.Known))throw new Exception("unexpected profile");
    Console.WriteLine("PASS synthetic assembly version / unrelated UI change kept profile, HTTP change differed, unknown profiles refused");
    ''',"1.0.0.0",True)
    subprocess.run(["dotnet",checker,*files],check=True)
