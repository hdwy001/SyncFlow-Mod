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

    internal LoginBridge(object exposed)
    {
        plugin = Instance(exposed);
        var type = plugin.GetType();
        var asm = type.Assembly;
        if (type.FullName != "LightlessSync.Plugin" || asm.GetName().Name != "LightlessSync" ||
            (asm.GetName().Version?.ToString(), type.Module.ModuleVersionId.ToString()) is not
            (("3.3.3.0", "9c8d9242-c6f4-4787-b500-31b5931a6664") or
             ("3.3.3.7", "4bde49cb-1f1e-4509-8336-e70de6a18449"))) throw new NotSupportedException();
        var lifecycle = Get(plugin, "_lifecycle");
        if (Get(lifecycle, "_hostStarted") is not true || Get(lifecycle, "_disposeStarted") is not 0)
            throw new InvalidOperationException();
        var host = Get(lifecycle, "_host");
        var services = (IServiceProvider)host.GetType().GetProperty("Services", Flags)!.GetValue(host)!;
        Slot Resolve(string name, string field, LoginRoute.Role role)
        {
            var t = asm.GetType("LightlessSync.WebAPI." + name, true)!;
            var owner = services.GetService(t) ?? throw new InvalidOperationException();
            var f = t.GetField(field, Flags);
            if (owner.GetType() != t || f == null || f.FieldType != typeof(HttpClient))
                throw new NotSupportedException();
            return new(owner, f, role);
        }
        // Publish the readiness hook last. Until then all facades are pass-through.
        slots = [
            Resolve("SignalR.TokenProvider", "_httpClient", LoginRoute.Role.Token),
            Resolve("SignalR.HubFactory", "<serviceHttpClient>P", LoginRoute.Role.Socket),
            Resolve("Routing.GatewayRouteService", "_http", LoginRoute.Role.Health)
        ];
        original = (HttpClient)slots[0].Current!;
        if (original.GetType() != typeof(HttpClient) || !Matches(exposed) ||
            Get(original, "_handler") is not SocketsHttpHandler h || h.AllowAutoRedirect || h.UseCookies ||
            original.DefaultRequestHeaders.NonValidated.Any(x => !x.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException();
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
