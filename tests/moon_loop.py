"""Loopback only. Emulate two server speed-test streams and inverse IPv6 proxy delays."""
import asyncio as a
import os, pathlib, ssl, subprocess, tempfile

async def main(folder):
    crt, key = folder+"/local.crt", folder+"/local.key"
    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1",
        "-subj","/CN=alpha.example","-addext","subjectAltName=DNS:alpha.example,DNS:beta.example",
        "-keyout",key,"-out",crt],check=True,stderr=subprocess.DEVNULL)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(crt,key)
    samples, files = [], []
    async def handle(index,reader,writer):
        try:
            header=await reader.readuntil(b"\r\n\r\n")
            host=header.split(b" ")[1]
            assert host in (b"alpha.example:443",b"beta.example:443")
            winner=int(host.startswith(b"beta"))
            writer.write(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            await writer.drain()
            await writer.start_tls(ctx)
            head=await reader.readuntil(b"\r\n\r\n")
            path=head.split(b" ")[1]
            if path==b"/real-file":
                files.append((host,index))
                data=str(index).encode()
            else:
                assert path==[b"/speedtest/run",b"/v2/speedtest/run"][winner]
                samples.append((host,index))
                if index!=winner: await a.sleep(.65)
                data=b"a"*550000
            writer.write(f"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nConnection: close\r\nContent-Length: {len(data)}\r\n\r\n".encode()+data)
            await writer.drain()
        finally:
            writer.close()
    async with await a.start_server(lambda r,w:handle(0,r,w),"::1",0) as first, await a.start_server(lambda r,w:handle(1,r,w),"::1",0) as second:
        urls=[f"http://[::1]:{s.sockets[0].getsockname()[1]}" for s in (first,second)]
        dll=pathlib.Path(__file__).resolve().parent/"bin/Release/net10.0/CoreChecks.dll"
        proc=await a.create_subprocess_exec("dotnet",str(dll),"moon-loop",*urls,env=dict(os.environ,SSL_CERT_FILE=crt))
        assert await proc.wait()==0 and len(samples)==8 and len(files)==4
        print("PASS 8 native-style HTTPS samples and 4 fixed downloads through two IPv6 proxies")
with tempfile.TemporaryDirectory() as folder:
    a.run(main(folder))
