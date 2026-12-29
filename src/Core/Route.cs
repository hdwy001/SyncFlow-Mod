using System.Net;
using System.Diagnostics;

namespace SyncFlow;

public sealed class Route
{
    public Uri? Address { get; }
    public string Label => Address?.GetLeftPart(UriPartial.Authority) ?? "直连";
    public static readonly Route Direct = new(null);
    private Route(Uri? address) => Address = address;

    public static Route? Parse(string raw)
    {
        var s = raw.Trim();
        int i = s.IndexOf("://", StringComparison.Ordinal);
        if (i < 1 || s.Any(char.IsWhiteSpace) || s.Any(char.IsControl)) return null;
        var hostPort = s[(i + 3)..].TrimEnd('/');
        int colon = hostPort.LastIndexOf(':');
        if (colon < 1 || hostPort.IndexOfAny(['@', '?', '#', '/', '\\', '%']) >= 0 ||
            !int.TryParse(hostPort[(colon+1)..], out int port) || port is < 1 or > 65535 ||
            !Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "socks5") ||
            u.Port != port || u.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            u.UserInfo.Length != 0 || u.Query.Length != 0 || u.Fragment.Length != 0) return null;
        // Include the explicit port even when it is HTTP's default.
        return new Route(new Uri($"{u.Scheme}://{u.Host}:{port}"));
    }
    public string Persisted => Address == null ? "" : $"{Address.Scheme}://{Address.Host}:{Address.Port}";
}

public sealed record Sample(string Label, long Bytes, TimeSpan Duration, string Status, bool Cancelled = false)
{
    public bool Failed => !Cancelled && Status != "成功";
    public double Rate => Bytes / 1048576d / Math.Max(Duration.TotalSeconds, 0.001);
}

public static class Probe
{
    public const int Limit = 1024 * 1024;
    internal static bool DownloadHost(Uri u)
    {
        if(u.HostNameType==UriHostNameType.Dns)return u.Host.Contains('.');
        if(u.HostNameType!=UriHostNameType.IPv6 || u.IdnHost.Contains('%') ||
            !IPAddress.TryParse(u.IdnHost,out var address))return false;
        // Unscoped global unicast block only. Node addresses have separate rules.
        return (address.GetAddressBytes()[0]&0xe0)==0x20;
    }
    public static Uri? Target(string s)
    {
        if (s == Subscription.PublicTest) return new Uri(s);
        if (s.IndexOfAny(['?', '#', '@', '\\']) >= 0 || s.Any(char.IsControl) ||
            !Uri.TryCreate(s.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https" ||
            u.UserInfo.Length != 0 || u.IsLoopback || !DownloadHost(u) || u.Port != 443) return null;
        return u;
    }

    // Used strictly for requests created by SyncFlow. Never replace a process-wide handler.
    public static async Task<Sample> Measure(Route route, NetworkCredential? auth, Uri url, CancellationToken stop)
    {
        var timer = Stopwatch.StartNew();
        long bytes = 0;
        Sample Finish(string status, bool cancelled = false) => new(route.Label, bytes, timer.Elapsed, status, cancelled);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            using var handler = new SocketsHttpHandler
            {
                UseCookies = false, AllowAutoRedirect = false, UseProxy = route.Address != null,
                Proxy = route.Address == null ? null : new WebProxy(route.Address) { Credentials = auth },
                MaxResponseDrainSize = 0, ConnectTimeout = TimeSpan.FromSeconds(7),
            };
            using var client = new HttpClient(handler);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new(0, Limit - 1);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
                return Finish($"HTTP {(int)response.StatusCode}");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[32768];
            while (bytes < Limit)
            {
                int count = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, Limit - (int)bytes)), token).ConfigureAwait(false);
                if (count == 0) break;
                bytes += count;
            }
            return Finish(bytes > 0 ? "成功" : "空响应");
        }
        catch (OperationCanceledException) { return stop.IsCancellationRequested ? Finish("已取消", true) : Finish("超时"); }
        catch (HttpRequestException e) { return Finish(e.HttpRequestError switch
        {
            HttpRequestError.SecureConnectionError => "TLS 失败",
            HttpRequestError.ProxyTunnelError => "代理隧道失败",
            HttpRequestError.NameResolutionError => "解析失败",
            _ => "网络请求失败"
        }); }
        catch (Exception) { return Finish("连接或读取失败"); }
    }
}

// Legacy 0.2 scheduling model retained for regression tests only.
// The live router uses the measured response lifetime in ParallelFiles.
public sealed class RoutePool
{
    private readonly int[] busy;
    private int cursor;
    private readonly object gate = new();
    private bool active;
    public RoutePool(int proxyCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(proxyCount);
        busy = new int[proxyCount + 1];
    }
    public void Enable(bool verifiedFileProvider)
    {
        lock (gate) active = verifiedFileProvider && busy.Length > 1;
    }
    public Lease Acquire()
    {
        lock (gate)
        {
            if (!active) return new Lease(null,-1);
            int slot = cursor;
            for (int i=1;i<busy.Length;i++)
            {
                int n = (cursor+i)%busy.Length;
                if (busy[n] < busy[slot]) slot=n;
            }
            busy[slot]++;
            cursor=(slot+1)%busy.Length;
            return new Lease(this,slot);
        }
    }
    public sealed class Lease(RoutePool? owner,int slot) : IDisposable
    {
        private RoutePool? parent = owner;
        public int Slot { get; } = slot; // -1 returns control to the host, 0 direct, 1..N proxy
        public void Fail() => Release(true);
        public void Dispose() => Release(false);
        private void Release(bool failed)
        {
            var pool = Interlocked.Exchange(ref parent,null);
            if (pool == null) return;
            lock (pool.gate)
            {
                pool.busy[Slot]--;
                if (failed) pool.active=false;
            }
        }
    }
}
