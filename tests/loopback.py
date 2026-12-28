"""Local-only fixture. Requires Python 3, OpenSSL, .NET 10. Does not modify OS trust."""
import asyncio as a, os, ssl, subprocess as sp, tempfile, pathlib
root=pathlib.Path(__file__).resolve().parent
async def run(tmp):
    key,crt=tmp+"/key.pem",tmp+"/cert.pem"
    sp.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-keyout",key,"-out",crt,
        "-days","1","-subj","/CN=localhost","-addext","subjectAltName=DNS:localhost"],check=True,stderr=sp.DEVNULL)
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(crt,key)
    async def origin(r,w):
        try:
            line=await r.readuntil(b"\r\n\r\n")
            assert b"Proxy-Authorization" not in line
            if b"GET /move " in line:
                w.write(b"HTTP/1.1 302 Found\r\nLocation: /sample\r\nContent-Length: 0\r\n\r\n")
            else:
                size=0 if b"GET /empty " in line else 1100000
                w.write(f"HTTP/1.1 200 OK\r\nContent-Length: {size}\r\n\r\n".encode()+b"x"*size)
            await w.drain()
        except (OSError,a.IncompleteReadError): pass
        finally: w.close()
    def port(server): return server.sockets[0].getsockname()[1]
    src=await a.start_server(origin,"127.0.0.1",0,ssl=ctx)
    async def copy(r,w):
        try:
            while data:=await r.read(32768):
                w.write(data)
                await w.drain()
        except OSError: pass
        finally: w.close()
    seen=set()
    async def relay(r,w,kind):
        try:
            if kind=="http":
                data=await r.readuntil(b"\r\n\r\n")
                assert data.startswith((f"CONNECT localhost:{port(src)} ".encode(),b"CONNECT localhost:443 "))
                if b"proxy-authorization: basic bg9jyww6dgvzda==" not in data.lower():
                    w.write(b'HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm="fixture"\r\nConnection: close\r\nContent-Length: 0\r\n\r\n')
                    await w.drain()
                    return
                w.write(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            else:
                async def field(): return await r.readexactly((await r.readexactly(1))[0])
                assert await r.readexactly(1)==b'\5'
                assert 2 in await field()
                w.write(b'\5\2')
                assert await r.readexactly(1)==b'\1'
                if (await field(),await field())!=(b'local',b'test'):
                    w.write(b'\1\1'); await w.drain(); return
                w.write(b'\1\0')
                assert await r.readexactly(4)==b'\5\1\0\3'
                assert await field()==b'localhost' and int.from_bytes(await r.readexactly(2),'big')in (443,port(src))
                w.write(b'\5\0\0\1\x7f\0\0\1\0\0')
            seen.add(kind)
            x,y=await a.open_connection("127.0.0.1",port(src))
            await a.gather(copy(r,y),copy(x,w))
        except (OSError,a.IncompleteReadError): pass
        finally: w.close()
    h=await a.start_server(lambda r,w:relay(r,w,"http"),"127.0.0.1",0)
    s=await a.start_server(lambda r,w:relay(r,w,"socks"),"127.0.0.1",0)
    async with src,h,s:
        proc=await a.create_subprocess_exec("dotnet","run","--project",str(root),"--no-build","--",
            *(str(port(k)) for k in (src,h,s)),env=dict(os.environ,SSL_CERT_FILE=crt))
        assert await proc.wait()==0 and len(seen)==2
if __name__=="__main__":
    sp.run(["dotnet","build",str(root)],check=True)
    with tempfile.TemporaryDirectory() as d: a.run(run(d))
