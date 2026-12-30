using System.Reflection;
using static SyncFlow.LightlessBridge;
namespace SyncFlow;

// Bind only these three consumers. Never mutate the shared service handler,
// the system proxy, a gateway preference, or an authentication delegate.
internal sealed class LoginBridge : IDisposable
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private sealed record Slot(object Owner, FieldInfo Field, LoginRoute.Role Role)
    {
        internal HttpClient? Replacement;
        internal object? Current => Field.GetValue(Owner);
    }
    private readonly Slot[] slots;
    private readonly object plugin;
    private readonly HttpClient original;
    internal SocketsHttpHandler Stock { get; }
    internal LoginRoute? Session { get; private set; }
    internal bool Matches(object exposed) => ReferenceEquals(Instance(exposed), plugin)
        && slots.All(s => ReferenceEquals(s.Current, s.Replacement ?? original));

    internal static bool Recognized(Version? version, Guid id)
        => Compatibility.Legacy331(version, id) || (version?.ToString(), id.ToString()) is
            ("3.3.3.0", "9c8d9242-c6f4-4787-b500-31b5931a6664") or
            ("3.3.3.7", "4bde49cb-1f1e-4509-8336-e70de6a18449");

    internal static bool CompatibleProfile(string profile) => profile is
        "1725085A7B3AA95CA8E635CCF3A5F46370BA439893B3D856801C6511C1A03156" or
        "6722BCF03039EF3D6E3E17B81AEA08FDFCA98C1708E9D8ED60787A48534B30CB";

    private static bool Accept(Type type, object exposed)
    {
        var asm = type.Assembly;
        if (type.FullName != "LightlessSync.Plugin" || asm.GetName().Name != "LightlessSync" ||
            asm.GetName().Version is not { Major: 3, Minor: 3, Build: 3 } v) return false;
        if (Recognized(v, type.Module.ModuleVersionId)) return true;
        try
        {
            var local = Get(exposed, "<plugin>P");
            var file = local.GetType().GetProperty("DllFile", Flags)?.GetValue(local) as FileInfo;
            return CompatibleProfile(Compatibility.LoginProfile(asm, file?.FullName));
        }
        catch { return false; }
    }

    internal LoginBridge(object exposed)
    {
        plugin = Instance(exposed);
        var type = plugin.GetType();
        var asm = type.Assembly;
        if (!Accept(type, exposed))
            throw new LoginIssue($"L02 · 月海 {asm.GetName().Version} 构建 {type.Module.ModuleVersionId.ToString()[..8]} 的登录逻辑尚未匹配，保留原线路。");
        var lifecycle = Get(plugin, "_lifecycle");
        if (Get(lifecycle, "_hostStarted") is not true || Get(lifecycle, "_disposeStarted") is not 0)
            throw new LoginIssue("L03 · 月海服务尚未就绪，请稍后重试。", true);
        var host = Get(lifecycle, "_host");
        var services = (IServiceProvider)host.GetType().GetProperty("Services", Flags)!.GetValue(host)!;
        Slot Resolve(string name, string field, LoginRoute.Role role)
        {
            var t = asm.GetType("LightlessSync.WebAPI." + name) ?? throw new LoginIssue($"L04 · 未找到 {name} 组件。");
            var owner = services.GetService(t) ?? throw new LoginIssue($"L05 · {name} 服务未就绪。", true);
            var f = t.GetField(field, Flags);
            if (owner.GetType() != t || f == null || f.FieldType != typeof(HttpClient))
                throw new LoginIssue($"L06 · {name} 客户端结构不同，已保留原线路。");
            return new(owner, f, role);
        }
        // Publish the readiness hook last. Until then all facades are pass-through.
        slots = [
            Resolve("SignalR.TokenProvider", "_httpClient", LoginRoute.Role.Token),
            Resolve("SignalR.HubFactory", "<serviceHttpClient>P", LoginRoute.Role.Socket),
            Resolve("Routing.GatewayRouteService", "_http", LoginRoute.Role.Health)
        ];
        original = (HttpClient)slots[0].Current!;
        if (original == null || original.GetType() != typeof(HttpClient) || !Matches(exposed))
            throw new LoginIssue("L07 · 月海客户端已被替换或不再共享。请重载月海后重试。");
        if (
            Get(original, "_handler") is not SocketsHttpHandler h || h.AllowAutoRedirect || h.UseCookies ||
            original.DefaultRequestHeaders.NonValidated.Any(x => !x.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
            throw new LoginIssue("L08 · 网络处理器或请求头与已验证配置不同，已保留原线路。");
        Stock = h;
    }

    internal void Bind(FileLane winner)
    {
        if (Session != null) throw new InvalidOperationException();
        Session = new(Stock, winner);
        try
        {
            foreach (var slot in slots)
            {
                var facade = new HttpClient(new LoginRoute.Handler(Session, slot.Role)) {
                    Timeout = original.Timeout, DefaultRequestVersion = original.DefaultRequestVersion,
                    DefaultVersionPolicy = original.DefaultVersionPolicy,
                    MaxResponseContentBufferSize = original.MaxResponseContentBufferSize
                };
                foreach (var header in original.DefaultRequestHeaders.NonValidated)
                    facade.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
                if (!ReferenceEquals(slot.Current, original)) throw new InvalidOperationException();
                slot.Replacement = facade;
                slot.Field.SetValue(slot.Owner, facade);
            }
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        Session?.Dispose();
        // An in-flight caller may still hold a facade. Leave it usable on the native path.
        foreach (var slot in slots.Reverse())
            if (slot.Replacement != null && ReferenceEquals(slot.Current, slot.Replacement))
                slot.Field.SetValue(slot.Owner, original);
    }
}

internal sealed class LoginIssue(string message, bool retry = false) : Exception(message)
{
    internal bool Retry { get; } = retry;
}
