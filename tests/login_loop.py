"""Local TLS + WebSocket echo, reached only through a mock loopback CONNECT proxy.
Requires Python 3.11+, websockets 16, OpenSSL and a Release build of tests.
"""
import asyncio as a
import os, pathlib, ssl, subprocess, tempfile
from websockets.asyncio.server import serve

root = pathlib.Path(__file__).resolve().parent
async def main(folder):
    crt, key = folder+"/local.crt", folder+"/local.key"
    name = "sync.lightless-sync.org"
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
        "-subj", "/CN="+name, "-addext", "subjectAltName=DNS:"+name, "-keyout", key, "-out", crt],
        check=True, stderr=subprocess.DEVNULL)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(crt, key)
    seen = []
    async def echo(ws):
        async for msg in ws:
            await ws.send(msg)
    async def relay(reader, writer):
        try:
            header = await reader.readuntil(b"\r\n\r\n")
            assert header.startswith(f"CONNECT {name}:443 ".encode())
            writer.write(b"HTTP/1.1 200 Connection Established\r\n\r\n")
            await writer.drain()
            await writer.start_tls(ctx)
            head = await reader.readuntil(b"\r\n\r\n")
            path = head.split(b" ")[1]
            seen.append(path)
            if path != b'/socket':
                if path == b'/fixture':
                    assert head.startswith(b'POST ') and await reader.readexactly(4) == b'mock'
                else:
                    assert path == b'/health/ready' and b'authorization:' not in head.lower()
                writer.write(b"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: 2\r\n\r\nok")
                await writer.drain()
            else:
                r, w = await a.open_connection("127.0.0.1", port)
                w.write(head)
                async def pump(x,y):
                    try:
                        while data := await x.read(65536):
                            y.write(data)
                            await y.drain()
                    finally: y.close()
                await a.gather(pump(reader,w),pump(r,writer))
        finally: writer.close()
    async with serve(echo, "127.0.0.1", 0) as ws, await a.start_server(relay, "127.0.0.1", 0) as server:
        port = ws.sockets[0].getsockname()[1]
        proxy = "http://127.0.0.1:"+str(server.sockets[0].getsockname()[1])
        proc = await a.create_subprocess_exec("dotnet", str(root/"bin/Release/net10.0/CoreChecks.dll"),
            "login-loop", proxy, env=dict(os.environ, SSL_CERT_FILE=crt))
        assert await proc.wait() == 0
        assert seen == [b"/health/ready"] * 4 + [b"/fixture", b"/socket"], seen
with tempfile.TemporaryDirectory() as tmp:
    a.run(main(tmp))
