using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace SyncFlow;

// Every sample belongs to a synthetic public request. Never replay a signed URL.
internal sealed class NodeTrial
{
    internal const int Size = 524288;
    internal const string Endpoint = "https://speed.cloudflare.com/__down?bytes=524288";
    internal sealed record Candidate(string Name, Func<FileLane> Open);
    internal sealed record Row(int Index, string Name, int Passed, int HeaderMs, double Speed,
        double Score, string Status, bool Picked = false, string Host = "");
    internal static bool Expensive(string name) => Regex.IsMatch(name,
        @"(?i)(?<![\d.])(?:[5-9]|[1-9]\d+)(?:\.\d+)?\s*(?:[x×倍]|倍率)|(?:倍率\s*[:：]?|[×x])\s*(?:[5-9]|[1-9]\d+)(?:\.\d+)?(?!\d)",
        RegexOptions.CultureInvariant);
    private int completed;
    public int Completed => Volatile.Read(ref completed);
    internal static Row Evaluate(int index, string name, double[] seconds, double[] headers, string status)
    {
        if (seconds.Length != 2 || headers.Length != 2 || seconds.Any(s => !double.IsFinite(s) || s <= 0))
            return new(index, name, seconds.Length, 0, 0, 0, status);
        var header = (int)Math.Round(headers.Average());
        double throughput = 1.0 / seconds.Sum();
        // Favor repeatable performance over a single fast burst.
        double score = 0.5 / (0.75 * seconds.Max() + 0.25 * seconds.Min());
        return new(index, name, 2, header, Math.Round(throughput, 3), score, "通过");
    }
    internal static Row[] Rank(IEnumerable<Row> rows, int limit)
    {
        var sorted = rows.OrderByDescending(r => r.Score).ThenBy(r => r.HeaderMs).ThenBy(r => r.Index).ToArray();
        if (sorted.Length == 0) return sorted;
        double minimum = sorted[0].Score * 0.5;
        return sorted.Select((row, i) => row with {
            Picked = i < limit && row.Passed == 2 && row.Score > 0 && row.Score >= minimum
        }).ToArray();
    }
    private static async Task<Row> Measure(int index, Candidate candidate, CancellationToken stop, MoonTrial? moon, Uri? server)
    {
        var times = new List<double>(2);
        var headers = new List<double>(2);
        var reason = "连接失败";
        FileLane? lane = null;
        try
        {
            lane = candidate.Open();
            for (int round = 0; round < 2; round++)
            {
                stop.ThrowIfCancellationRequested();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.CacheControl = new() { NoCache = true };
                long t = Stopwatch.GetTimestamp();
                using var r = moon==null ? await lane.Transport.SendAsync(request, timeout.Token).ConfigureAwait(false)
                    : await moon.Sample(lane,server!,timeout.Token).ConfigureAwait(false);
                if (r.StatusCode != HttpStatusCode.OK) { reason = "HTTP " + (int)r.StatusCode; break; }
                var latency = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                if (r.Content.Headers.ContentLength is long n && (n < Size || (moon==null && n!=Size)))
                { reason = "样本大小错误"; break; }
                if (moon==null)
                {
                    await r.Content.LoadIntoBufferAsync(Size, timeout.Token).ConfigureAwait(false);
                    if ((await r.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false)).Length != Size)
                    { reason = "样本不完整"; break; }
                }
                else
                {
                    if (r.Content.Headers.ContentType?.MediaType is string type &&
                        (type.StartsWith("text/",StringComparison.OrdinalIgnoreCase) || type.Contains("json",StringComparison.OrdinalIgnoreCase)))
                    { reason="非测速数据"; break; }
                    await using var body=await r.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    var buffer=new byte[32768];
                    for(int left=Size;left>0;left-=buffer.Length)
                        await body.ReadExactlyAsync(buffer,timeout.Token).ConfigureAwait(false);
                }
                times.Add(Math.Max(.001, Stopwatch.GetElapsedTime(t).TotalSeconds));
                headers.Add(latency);
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { reason = "超时"; }
        catch (Exception) when (!stop.IsCancellationRequested) { reason = "连接失败"; }
        finally { lane?.Release(); }
        stop.ThrowIfCancellationRequested();
        return Evaluate(index, candidate.Name, times.ToArray(), headers.ToArray(), reason);
    }
    internal async Task<Row[]> Run(Candidate[] candidates, int limit, CancellationToken ct, MoonTrial? moon=null)
    {
        if(moon==null)return await Batch(candidates,limit,ct,null,null).ConfigureAwait(false);
        var results=new List<Row>();
        foreach(var server in moon.Servers){
            ct.ThrowIfCancellationRequested();
            if(!moon.CurrentSession)throw new InvalidOperationException();
            var batch=await Batch(candidates,1,ct,moon,server).ConfigureAwait(false);
            results.AddRange(batch.Select(row=>row with { Host=server.IdnHost }));
        }
        return results.ToArray();
    }
    private async Task<Row[]> Batch(Candidate[] candidates,int limit,CancellationToken ct,MoonTrial? moon,Uri? server)
    {
        var rows = new Row[candidates.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Length), options, async (i, token) =>
        {
            rows[i] = await Measure(i, candidates[i], token,moon,server).ConfigureAwait(false);
            Interlocked.Increment(ref completed);
        }).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Rank(rows, limit);
    }
}
