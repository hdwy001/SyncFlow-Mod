using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace SyncFlow;

public sealed class ImportError(string message): Exception(message);
public sealed record Listing(int Id,string Name,string Kind,string Reason);
public sealed record Reading(int Id,long Bytes,long Millis,string Status);
public sealed record Reply(string Error,string Format,Listing[]? Entries,Reading[]? Samples,int Rejected);

public static class Subscription
{
    public const int Limit = 4 * 1024 * 1024;
    public const string PublicTest = "https://speed.cloudflare.com/__down?bytes=1048576";
    public static Uri? Link(string s)
    {
        s=s.Trim();
        if (s.Length>8192 || s.Contains('#') || s.Contains('\\') || s.Any(char.IsControl)
            || !Uri.TryCreate(s,UriKind.Absolute,out var uri) || uri.Scheme!="https"
            || uri.UserInfo!="" || uri.Host=="" || uri.IsLoopback) return null;
        return uri;
    }
    public static async Task<string> Fetch(Uri url,CancellationToken ct)
    {
        using var handler=new SocketsHttpHandler {
            AllowAutoRedirect=false, UseCookies=false, UseProxy=false, ConnectTimeout=TimeSpan.FromSeconds(8),
            MaxResponseDrainSize=0, AutomaticDecompression=DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        return await FetchFrom(handler,url,ct).ConfigureAwait(false);
    }
    internal static async Task<string> FetchFrom(HttpMessageHandler transport,Uri url,CancellationToken ct)
    {
        if(Link(url.AbsoluteUri)==null) throw new ImportError("请使用 HTTPS 订阅链接。");
        using var http=new HttpClient(transport,false);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("clash.meta/1.19.36 SyncFlow/0.3");
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromSeconds(24));
        var token=timer.Token;
        for(int hop=0;hop<=3;hop++)
        {
            using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is {} loc)
            {
                var next=new Uri(url,loc);
                if (Link(next.AbsoluteUri)==null || !next.IdnHost.Equals(url.IdnHost,StringComparison.OrdinalIgnoreCase) || next.Port!=url.Port)
                    throw new ImportError("已拦截跨站跳转。请使用服务商提供的最终 HTTPS 地址。");
                url=next; continue;
            }
            if (!response.IsSuccessStatusCode) throw new ImportError($"订阅返回 HTTP {(int)response.StatusCode}，请核对链接或到期时间。");
            if(response.Content.Headers.ContentLength>Limit) throw new ImportError("订阅大于 4 MiB。");
            using var raw = new MemoryStream();
            await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var chunk = new byte[16384];
            int read;
            while ((read=await body.ReadAsync(chunk,token).ConfigureAwait(false))!=0)
            {
                if(raw.Length+read>Limit)throw new ImportError("订阅大于 4 MiB。");
                raw.Write(chunk,0,read);
            }
            var text=new UTF8Encoding(false,true).GetString(raw.GetBuffer(),0,(int)raw.Length).TrimStart('\ufeff').Trim();
            if(text=="" || text.StartsWith('<')) throw new ImportError("返回空内容或网页，请复制客户端订阅地址。");
            return text;
        }
        throw new ImportError("订阅跳转次数过多。");
    }

    public static async Task<Reply> Run(string file,string expectedHash,string body,string target,int[] ids,CancellationToken ct)
    {
        if (!File.Exists(file)) throw new ImportError("缺少 SyncFlow.Check.exe，请完整解压对应版本文件夹。");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(ids.Length==0?14:23));
        var token=deadline.Token;
        await using var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        var actual=Convert.ToHexString(await SHA256.HashDataAsync(locked,token).ConfigureAwait(false));
        if(!actual.Equals(expectedHash,StringComparison.OrdinalIgnoreCase))throw new ImportError("检测组件版本不匹配，请重新解压同一套文件。");
        var utf8=new UTF8Encoding(false);
        using var p=new Process{StartInfo=new ProcessStartInfo {
            FileName=file, UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true, StandardInputEncoding=utf8, StandardOutputEncoding=utf8,StandardErrorEncoding=utf8,
            WorkingDirectory=Path.GetDirectoryName(file)!
        }};
        p.Start();
        try
        {
            using var cancel=token.Register(()=>{try{ if(!p.HasExited)p.Kill(); }catch{}});
            var output=p.StandardOutput.ReadToEndAsync(token);
            var discard=p.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
            await JsonSerializer.SerializeAsync(p.StandardInput.BaseStream,new{Body=body,Target=target,Ids=ids},cancellationToken:token).ConfigureAwait(false);
            p.StandardInput.Close();
            await p.WaitForExitAsync(token).ConfigureAwait(false);
            await discard.ConfigureAwait(false);
            var json=await output.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(p.ExitCode!=0 || json.Length>6*Limit)throw new ImportError("组件执行失败，请检查文件是否完整。");
            Reply reply=JsonSerializer.Deserialize<Reply>(json)??throw new ImportError("组件没有返回结果。");
            if(reply.Error!="")throw new ImportError(reply.Error);
            return reply;
        }
        finally{try{if(!p.HasExited)p.Kill();}catch{}}
    }
}
