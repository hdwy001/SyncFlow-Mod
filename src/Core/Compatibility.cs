using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SyncFlow;

// Inspect the installed assembly read-only, never executing plugin methods.
// Decode table indexes into names and signatures so unrelated edits can move tokens.
internal sealed class Compatibility(MetadataReader md) : ISignatureTypeProvider<string,object?>
{
    private static readonly Dictionary<ushort,OpCode> Codes=typeof(OpCodes).GetFields(BindingFlags.Static|BindingFlags.Public)
        .Where(f=>f.FieldType==typeof(OpCode)).Select(f=>(OpCode)f.GetValue(null)!).ToDictionary(o=>unchecked((ushort)o.Value));
    private static string Normalize(string s)=>Regex.Replace(s,@"(d__|DisplayClass|>b__)\d+","$1#");
    private string Name(StringHandle h)=>Normalize(md.GetString(h));
    private string TypeName(TypeDefinition t)=>(t.IsNested?Symbol(t.GetDeclaringType())+"+":Name(t.Namespace)+".")+Name(t.Name);
    private static string Sig(MethodSignature<string> s)=>$"{s.Header.RawValue}:{s.GenericParameterCount}:{s.ReturnType}({string.Join(",",s.ParameterTypes)})";
    private string Symbol(EntityHandle h)
    {
        switch(h.Kind){
            case HandleKind.TypeDefinition:return TypeName(md.GetTypeDefinition((TypeDefinitionHandle)h));
            case HandleKind.TypeReference:
                var t=md.GetTypeReference((TypeReferenceHandle)h);
                return (t.ResolutionScope.Kind==HandleKind.TypeReference?Symbol(t.ResolutionScope)+"+":Name(t.Namespace)+".")+Name(t.Name);
            case HandleKind.TypeSpecification:return md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(this,null);
            case HandleKind.FieldDefinition:
                var f=md.GetFieldDefinition((FieldDefinitionHandle)h);
                return Symbol(f.GetDeclaringType())+"::"+Name(f.Name)+":"+f.DecodeSignature(this,null);
            case HandleKind.MethodDefinition:
                var m=md.GetMethodDefinition((MethodDefinitionHandle)h);
                return Symbol(m.GetDeclaringType())+"::"+Name(m.Name)+Sig(m.DecodeSignature(this,null));
            case HandleKind.MemberReference:
                var r=md.GetMemberReference((MemberReferenceHandle)h);
                return Symbol(r.Parent)+"::"+Name(r.Name)+(r.GetKind()==MemberReferenceKind.Field?":"+r.DecodeFieldSignature(this,null):Sig(r.DecodeMethodSignature(this,null)));
            case HandleKind.MethodSpecification:
                var g=md.GetMethodSpecification((MethodSpecificationHandle)h);
                return Symbol(g.Method)+"<"+string.Join(",",g.DecodeSignature(this,null))+">";
            default:throw new NotSupportedException();
        }
    }
    public string GetTypeFromDefinition(MetadataReader r,TypeDefinitionHandle h,byte k)=>Symbol(h);
    public string GetTypeFromReference(MetadataReader r,TypeReferenceHandle h,byte k)=>Symbol(h);
    public string GetTypeFromSpecification(MetadataReader r,object? ctx,TypeSpecificationHandle h,byte k)=>Symbol(h);
    public string GetArrayType(string s,ArrayShape shape)=>s+"["+shape.Rank+"]";
    public string GetByReferenceType(string s)=>s+"&";
    public string GetGenericInstantiation(string s,ImmutableArray<string> args)=>s+"<"+string.Join(",",args)+">";
    public string GetGenericMethodParameter(object? ctx,int i)=>"!!"+i;
    public string GetGenericTypeParameter(object? ctx,int i)=>"!"+i;
    public string GetModifiedType(string mod,string s,bool req)=>s+":"+req+mod;
    public string GetPinnedType(string s)=>s+" pinned";
    public string GetPointerType(string s)=>s+"*";
    public string GetPrimitiveType(PrimitiveTypeCode code)=>code.ToString();
    public string GetSZArrayType(string s)=>s+"[]";
    public string GetFunctionPointerType(MethodSignature<string> s)=>Sig(s);
    private string Digest(PEReader pe,MethodDefinitionHandle handle)
    {
        using var bytes=new MemoryStream();
        using var w=new BinaryWriter(bytes,Encoding.UTF8,true);
        w.Write(Symbol(handle));
        var body=pe.GetMethodBody(md.GetMethodDefinition(handle).RelativeVirtualAddress);
        if(!body.LocalSignature.IsNil)
            foreach(var l in md.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(this,null))w.Write(l);
        foreach(var c in body.ExceptionRegions){
            w.Write((int)c.Kind);w.Write(c.TryOffset);w.Write(c.TryLength);w.Write(c.HandlerOffset);w.Write(c.HandlerLength);
            if(c.Kind==ExceptionRegionKind.Catch)w.Write(Symbol(c.CatchType));
            if(c.Kind==ExceptionRegionKind.Filter)w.Write(c.FilterOffset);
        }
        var reader=body.GetILReader();
        while(reader.RemainingBytes>0){
            ushort id=reader.ReadByte();
            if(id==0xfe)id=(ushort)(0xfe00|reader.ReadByte());
            w.Write(id);
            switch(Codes[id].OperandType){
                case OperandType.InlineNone:break;
                case OperandType.ShortInlineBrTarget:case OperandType.ShortInlineI:case OperandType.ShortInlineVar:w.Write(reader.ReadByte());break;
                case OperandType.InlineVar:w.Write(reader.ReadUInt16());break;
                case OperandType.InlineI8:case OperandType.InlineR:w.Write(reader.ReadInt64());break;
                case OperandType.InlineBrTarget:case OperandType.InlineI:case OperandType.ShortInlineR:w.Write(reader.ReadInt32());break;
                case OperandType.InlineString:w.Write(md.GetUserString(MetadataTokens.UserStringHandle(reader.ReadInt32()&0xffffff)));break;
                case OperandType.InlineSwitch:
                    var n=reader.ReadInt32();w.Write(n);
                    for(int i=0;i<n;i++)w.Write(reader.ReadInt32());
                    break;
                case OperandType.InlineField:case OperandType.InlineMethod:case OperandType.InlineType:case OperandType.InlineTok:
                    w.Write(Symbol(MetadataTokens.EntityHandle(reader.ReadInt32())));
                    break;
                default:throw new NotSupportedException();
            }
        }
        w.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }
    private string Compute(PEReader pe)
    {
        var rows=new List<string>();
        foreach(var h in md.TypeDefinitions){
            var t=md.GetTypeDefinition(h);
            if(!md.StringComparer.Equals(t.Name,"FileTransferOrchestrator")&&!md.StringComparer.Equals(t.Name,"FileDownloadManager"))continue;
            if(!md.StringComparer.Equals(t.Namespace,"LightlessSync.WebAPI.Files"))continue;
            string[] names=Name(t.Name)=="FileTransferOrchestrator"?
                ["SendDownloadRequestAsync","OpenDownloadBodyAsync","SendRequestAsync","SendRequestInternalAsync"]:
                ["DownloadFileThrottled","OpenDownloadResponseAsync","ConfigureIdentityDownload"];
            foreach(var type in t.GetNestedTypes().Prepend(h)){
                var td=md.GetTypeDefinition(type);
                foreach(var method in td.GetMethods()){
                    var name=Name(md.GetMethodDefinition(method).Name);
                    if(type==h?names.Contains(name):names.Any(x=>name.StartsWith("<"+x+">",StringComparison.Ordinal) ||
                        (name=="MoveNext"&&Name(td.Name).StartsWith("<"+x+">",StringComparison.Ordinal))))
                        rows.Add(Digest(pe,method));
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(rows.Order(StringComparer.Ordinal)))));
    }
    internal static string Profile(Assembly assembly,string? path=null)
    {
        using var input=File.OpenRead(string.IsNullOrEmpty(assembly.Location)?path!:assembly.Location);
        using var pe=new PEReader(input);
        var md=pe.GetMetadataReader();
        if(md.GetGuid(md.GetModuleDefinition().Mvid)!=assembly.ManifestModule.ModuleVersionId)throw new NotSupportedException();
        return new Compatibility(md).Compute(pe);
    }
    internal static bool Known(string profile)=>profile is "2D924347CF2E8103BD2834A359C3269F24B2967BF7F8AEA57510AD0EF7FE7849" // 3.3.3.0
        or "E2659419CDFA268C46C3058169E599D599EEE2D8E35730883411ADB7D40D22D0"; // 3.3.3.7
    // Keep login compatibility independent from the download method profile.
    // Include nested state machines, delegates and compiler-generated closures.
    internal static string LoginProfile(Assembly assembly, string? path = null)
    {
        using var input = File.OpenRead(string.IsNullOrEmpty(assembly.Location) ? path! : assembly.Location);
        using var pe = new PEReader(input);
        var reader = pe.GetMetadataReader();
        if (reader.GetGuid(reader.GetModuleDefinition().Mvid) != assembly.ManifestModule.ModuleVersionId)
            throw new NotSupportedException();
        var parser = new Compatibility(reader);
        var methods = new List<string>();
        void Append(TypeDefinitionHandle handle)
        {
            var type = reader.GetTypeDefinition(handle);
            foreach (var method in type.GetMethods())
                if (reader.GetMethodDefinition(method).RelativeVirtualAddress != 0)
                    methods.Add(parser.Digest(pe, method));
            foreach (var nested in type.GetNestedTypes()) Append(nested);
        }
        int found = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            var def = reader.GetTypeDefinition(handle);
            if (def.IsNested) continue;
            if (parser.TypeName(def) is "LightlessSync.WebAPI.SignalR.TokenProvider"
                or "LightlessSync.WebAPI.SignalR.HubFactory"
                or "LightlessSync.WebAPI.Routing.GatewayRouteService"
                or "LightlessSync.WebAPI.Routing.ServiceOriginHandler")
            {
                Append(handle);
                found++;
            }
        }
        if (found != 4 || methods.Count == 0) throw new NotSupportedException();
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            string.Concat(methods.Order(StringComparer.Ordinal)))));
    }

    internal static bool Legacy331(Version? version, Guid mvid)
        => version == new Version(3,3,3,1) && mvid == new Guid("8992dc8b-852e-4a6d-be74-5160de996d0d");

    internal static bool Accept(Type plugin,object local)
    {
        if(plugin.FullName!="LightlessSync.Plugin"||plugin.Assembly.GetName() is not {Name:"LightlessSync",Version.Major:3})return false;
        // Retain the exact legacy build previously supported by SyncFlow-Mod.
        if(Legacy331(plugin.Assembly.GetName().Version,plugin.Module.ModuleVersionId))return true;
        try{
            var path=local.GetType().GetProperty("DllFile",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(local) as FileInfo;
            return Known(Profile(plugin.Assembly,path?.FullName));
        }catch{return false;}
    }
}
