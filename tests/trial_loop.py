"""Serve one fixed-length and one chunked sample through a local CONNECT proxy."""
import asyncio as a
import os, pathlib, ssl, subprocess, tempfile

async def main(folder):
    crt, key = folder+"/local.crt", folder+"/local.key"
    name = "speed.cloudflare.com"
    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1",
        "-subj","/CN="+name,"-addext","subjectAltName=DNS:"+name,"-keyout",key,"-out",crt],
        check=True,stderr=subprocess.DEVNULL)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(crt,key)
    seen = []
    async def handle(reader, writer):
        try:
            header = await reader.readuntil(b"\r\n\r\n")
            assert header.startswith(f"CONNECT {name}:443 ".encode())
            writer.write(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            await writer.drain()
            await writer.start_tls(ctx)
            head = await reader.readuntil(b"\r\n\r\n")
            assert head.startswith(b"GET /__down?bytes=524288 ")
            assert b"authorization:" not in head.lower() and b"cookie:" not in head.lower()
            seen.append(head)
            writer.write(b"HTTP/1.1 200 OK\r\nConnection: close\r\n")
            data = b"a"*524288
            if len(seen)==1:
                writer.write(b"Content-Length: 524288\r\n\r\n"+data)
            else:
                writer.write(b"Transfer-Encoding: chunked\r\n\r\n80000\r\n"+data+b"\r\n0\r\n\r\n")
            await writer.drain()
        finally:
            writer.close()
    async with await a.start_server(handle,"127.0.0.1",0) as server:
        port = server.sockets[0].getsockname()[1]
        dll = pathlib.Path(__file__).resolve().parent / "bin/Release/net10.0/CoreChecks.dll"
        proc = await a.create_subprocess_exec("dotnet",str(dll),"trial-loop",f"http://127.0.0.1:{port}",
            env=dict(os.environ,SSL_CERT_FILE=crt))
        assert await proc.wait()==0 and len(seen)==2
        print("PASS loopback TLS proxy, fixed-length and chunked 512 KiB, anonymous samples")
with tempfile.TemporaryDirectory() as folder:
    a.run(main(folder))
