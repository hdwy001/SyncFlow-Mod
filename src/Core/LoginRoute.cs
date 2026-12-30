using System.Diagnostics;
using System.Net;

namespace SyncFlow;

// Only public readiness checks run in parallel. A real request has exactly one owner.
internal sealed class LoginRoute : IDisposable
{
    internal const string MainHost = "sync.lightless-sync.org";
    internal const string Ready = "https://" + MainHost + "/health/ready";
    internal enum Role { Health, Token, Socket }
    internal sealed record Latency(string Name, int Success, int MedianMs, int SpreadMs, bool Chosen);
    internal sealed record Result(FileLane? Winner, string Message, Latency[] Results);
    private sealed record Observation(double Score, int Success, int MedianMs, int SpreadMs);
    internal static bool Matches(HttpRequestMessage request, Role role)
    {
        if (request.RequestUri is not { Port: 443, UserInfo: "", Fragment: "" } u ||
            u.Scheme != (role == Role.Socket ? "wss" : "https") || u.IdnHost != MainHost || request.Headers.Host is { } h &&
            !h.Equals(MainHost, StringComparison.OrdinalIgnoreCase) &&
            !h.Equals(MainHost + ":443", StringComparison.OrdinalIgnoreCase)) return false;
        return role switch
        {
            Role.Health => request.Method == HttpMethod.Get && u.AbsoluteUri == Ready && request.Content == null,
            Role.Token => request.Method == HttpMethod.Post || request.Method == HttpMethod.Get,
            Role.Socket => request.Method == HttpMethod.Get && request.Headers.Upgrade.Any(
                x => x.Name.Equals("websocket", StringComparison.OrdinalIgnoreCase)),
            _ => false
        };
    }

    // Include the cold connection and penalize variance. Don't trade a working
    // stock path for a small difference or an intermittent proxy.
    internal static double Score(double[] samples)
    {
        if (samples.Length != 3 || samples.Any(x => !double.IsFinite(x) || x < 0 || x >= 1800))
            return double.PositiveInfinity;
        double spread = samples.Max() - samples.Min();
        return samples.Order().ElementAt(1) + .4 * spread;
    }

    private static async Task<Observation> Probe(HttpMessageInvoker transport, CancellationToken stop)
    {
        var samples = new List<double>(3);
        for (int i = 0; i < 3; i++)
        {
            stop.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(1800);
            using var request = new HttpRequestMessage(HttpMethod.Get, Ready);
            request.Headers.CacheControl = new() { NoCache = true };
            try
            {
                long start = Stopwatch.GetTimestamp();
                using var response = await transport.SendAsync(request, deadline.Token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK) break;
                await response.Content.LoadIntoBufferAsync(4096, deadline.Token).ConfigureAwait(false);
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            catch (Exception) when (!stop.IsCancellationRequested) { break; }
            if (i < 2) await Task.Delay(140, stop).ConfigureAwait(false);
        }
        return samples.Count < 3 ? new(double.PositiveInfinity, samples.Count, 0, 0)
            : new(Score(samples.ToArray()), 3, (int)Math.Round(samples.Order().ElementAt(1)),
                  (int)Math.Round(samples.Max() - samples.Min()));
    }

    // Takes ownership of candidates including on cancellation. Stock is borrowed.
    internal static async Task<Result> Choose(HttpMessageHandler stock, FileLane[] candidates, CancellationToken stop)
    {
        FileLane? winner = null;
        try
        {
            using var original = new HttpMessageInvoker(stock, false);
            var observed = await Task.WhenAll(candidates.Select(c => Probe(c.Transport, stop))
                .Prepend(Probe(original, stop))).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            var scores = observed.Select(o => o.Score).ToArray();
            double best = scores.Skip(1).DefaultIfEmpty(double.PositiveInfinity).Min();
            string message;
            if (!double.IsFinite(best)) message = "没有节点连续通过三轮检查，沿用月海原线路。";
            else if (double.IsFinite(scores[0]) && best + Math.Max(30, scores[0] * .15) >= scores[0])
                message = "节点优势不足，保留月海原线路。";
            else
            {
                winner = candidates[Array.IndexOf(scores, best, 1) - 1];
                message = $"已固定 {winner.Name} · 三轮检查通过";
            }
            return new(winner, message, observed.Select((o,i) => new Latency(
                i == 0 ? "月海原线路" : candidates[i-1].Name, o.Success, o.MedianMs, o.SpreadMs,
                i == 0 ? winner == null : candidates[i-1] == winner)).ToArray());
        }
        finally { foreach (var lane in candidates) if (lane != winner) lane.Release(); }
    }

    private readonly FileLane lane;
    private readonly HttpMessageInvoker origin;
    private readonly object gate = new();
    private int active;
    private bool stopped, armed;
    internal bool Stopped { get { lock (gate) return stopped; } }
    internal bool InUse { get { lock (gate) return armed && !stopped; } }
    internal LoginRoute(HttpMessageHandler stock, FileLane lane)
    {
        origin = new(stock, false);
        this.lane = lane;
    }
    internal sealed class Handler(LoginRoute route, Role role) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => route.Send(request, role, ct);
    }
    private Task<HttpResponseMessage> Send(HttpRequestMessage request, Role role, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool use = false;
        lock (gate)
        {
            if (!stopped && Matches(request, role))
            {
                // Wait for Lightless's next main-server selection. Installing
                // the bridge must not move an existing session's token refresh.
                if (role == Role.Health) armed = true;
                if (armed) { active++; use = true; }
            }
        }
        return use ? ThroughLane(request, role, ct) : origin.SendAsync(request, ct);
    }
    private async Task<HttpResponseMessage> ThroughLane(HttpRequestMessage request, Role role, CancellationToken ct)
    {
        try
        {
            var response = await lane.Transport.SendAsync(request, ct).ConfigureAwait(false);
            // Never retry an auth request. Preserve server responses, including throttling.
            if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout or HttpStatusCode.ProxyAuthenticationRequired ||
                (role == Role.Health && response.StatusCode != HttpStatusCode.OK) ||
                (role == Role.Socket && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound))
                Dispose();
            return response;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && role != Role.Health) { throw; }
        catch { Dispose(); throw; }
        finally
        {
            lock (gate) if (--active == 0 && stopped) lane.Release();
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            if (active == 0) lane.Release();
        }
    }
}
