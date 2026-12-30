using SyncFlow;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class IPv6Import
{
    internal static async Task Run(string helper, string sha, int port,Action<bool,string> check)
    {
        // Dial an IPv6-only fixture in place of the documentation address. Keep TLS
        // verification, the actual URI parser and the production importer enabled.
        var url=Subscription.Link($"https://[2001:db8::22]:{port}/subscription")!;
        using var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,
            ConnectCallback=async (ctx,ct)=>{
                var client=new TcpClient(AddressFamily.InterNetworkV6);
                try { await client.ConnectAsync(IPAddress.IPv6Loopback,ctx.DnsEndPoint.Port,ct);return client.GetStream(); }
                catch {client.Dispose();throw;}
            }};
        string yaml=await Subscription.FetchFrom(handler,url,default);
        var links="http://[2001:db8::20]:8888#v6-http\nsocks5://[2001:db8::21]:1080#v6-socks\ntrojan://test@[2001:db8::2]:443?sni=cdn.example#v6-trojan\nvless://3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf@[2001:db8::3]:443?security=tls&sni=cdn.example#v6-vless";
        foreach(var body in new[]{yaml,links})
        foreach(bool encoded in new[]{false,true}){
            var data=encoded?Convert.ToBase64String(Encoding.UTF8.GetBytes(body)):body;
            var import=await Subscription.Run(helper,sha,data,"",[],default);
            check(import.Rejected==0 && import.Entries?.Length==4 &&
                import.Entries.All(n=>n.Reason=="" && n.Name.StartsWith("v6-")),
                $"IPv6 {(body==yaml?"HTTPS YAML":"URI list")} base64={encoded} HTTP SOCKS5 Trojan VLESS");
        }
    }
}
