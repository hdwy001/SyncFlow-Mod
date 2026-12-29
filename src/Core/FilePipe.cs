using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SyncFlow;

// One anonymous pipe pair per pooled connection. TLS runs above this stream,
// so the worker receives only the selected endpoint and encrypted application bytes.
public sealed class FilePipe : Stream
{
    private readonly Process process;
    private readonly Stream input, output;
    private readonly SemaphoreSlim capacity;
    private int closed;
    private FilePipe(Process p,SemaphoreSlim slots)
    {
        process=p; capacity=slots;
        output=p.StandardInput.BaseStream;
        input=p.StandardOutput.BaseStream;
        _=p.StandardError.BaseStream.CopyToAsync(Stream.Null).ContinueWith(t=>{_=t.Exception;},TaskScheduler.Default);
    }
    public static async ValueTask<Stream> Open(string file,string hash,string body,int id,
        SemaphoreSlim slots,SocketsHttpConnectionContext endpoint,CancellationToken ct)
    {
        if (endpoint.DnsEndPoint.Port!=443) throw new IOException("HTTPS only");
        await slots.WaitAsync(ct).ConfigureAwait(false);
        FilePipe? pipe=null;
        Process? proc=null;
        try
        {
            await using var binary=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            var digest=await SHA256.HashDataAsync(binary,ct).ConfigureAwait(false);
            if(!hash.Equals(Convert.ToHexString(digest),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Component mismatch");
            var utf=new UTF8Encoding(false);
            proc=new Process{StartInfo=new ProcessStartInfo{
                FileName=file, Arguments="file-pipe",WorkingDirectory=Path.GetDirectoryName(file)!,
                UseShellExecute=false, CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                RedirectStandardError=true,StandardInputEncoding=utf,StandardOutputEncoding=utf,StandardErrorEncoding=utf
            }};
            proc.Start();
            pipe=new FilePipe(proc,slots);
            var hello=JsonSerializer.SerializeToUtf8Bytes(new{Body=body,Id=id,Host=endpoint.InitialRequestMessage.RequestUri!.IdnHost});
            byte[] length=new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length,hello.Length);
            await pipe.WriteAsync(length,ct).ConfigureAwait(false);
            await pipe.WriteAsync(hello,ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
            byte[] ack=new byte[1];
            if(await pipe.ReadAsync(ack,ct).ConfigureAwait(false)!=1 || ack[0]!=1)
                throw new IOException("Proxy unavailable");
            return pipe;
        }
        catch
        {
            if(pipe!=null)pipe.Dispose();
            else {try{proc?.Kill();}catch{} proc?.Dispose();slots.Release();}
            throw;
        }
    }
    void Stop(){try{if(!process.HasExited)process.Kill();}catch{}}
    protected override void Dispose(bool disposing)
    {
        if(disposing && Interlocked.Exchange(ref closed,1)==0)
        {
            Stop();
            try{output.Dispose();}catch{}
            try{input.Dispose();}catch{}
            process.Dispose();
            capacity.Release();
        }
        base.Dispose(disposing);
    }
    public override bool CanRead=>true;
    public override bool CanWrite=>true;
    public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush()=>output.Flush();
    public override Task FlushAsync(CancellationToken ct)=>output.FlushAsync(ct);
    public override int Read(byte[] buffer,int offset,int count)=>input.Read(buffer,offset,count);
    public override void Write(byte[] buffer,int offset,int count)=>output.Write(buffer,offset,count);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
    {
        using var cancel=ct.UnsafeRegister(static o=>((FilePipe)o!).Stop(),this);
        return await input.ReadAsync(buffer,ct).ConfigureAwait(false);
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default)
    {
        using var cancel=ct.UnsafeRegister(static o=>((FilePipe)o!).Stop(),this);
        await output.WriteAsync(b,ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }
    public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken c)=>ReadAsync(b.AsMemory(o,n),c).AsTask();
    public override Task WriteAsync(byte[] b,int o,int n,CancellationToken c)=>WriteAsync(b.AsMemory(o,n),c).AsTask();
    public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();
    public override void SetLength(long n)=>throw new NotSupportedException();
}
