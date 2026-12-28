"""Two fixed local endpoints for a test TLS origin. No forwarding to external addresses."""
import asyncio as a, ssl, tempfile, subprocess, os, json, hashlib, uuid
async def run(tmp):
    key,crt=tmp+"/key.pem",tmp+"/cert.pem"
    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-keyout",key,"-out",crt,
        "-days","1","-subj","/CN=localhost","-addext","subjectAltName=DNS:localhost"],check=True,stderr=subprocess.DEVNULL)
    tls=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(crt,key)
    async def origin(r,w):
        try:
            line=await r.readuntil(b"\r\n\r\n")
            assert line.startswith(b"GET /sample ")
            data=b'X'*65536
            w.write(b"HTTP/1.1 200 OK\r\nContent-Length: 65536\r\nConnection: close\r\n\r\n"+data)
            await w.drain()
        finally: w.close()
    def port(server):return server.sockets[0].getsockname()[1]
    src=await a.start_server(origin,"127.0.0.1",0,ssl=tls)
    async def copy(r,w):
        try:
            while data:=await r.read(32768):
                w.write(data)
                await w.drain()
        except OSError:pass
        finally:w.close()
    user=uuid.uuid4()
    async def relay(r,w,protocol):
        try:
            if protocol=="trojan":
                header=hashlib.sha224(b"local-fixture").hexdigest().encode()+b"\r\n\1\3\x09localhost\x01\xbb\r\n"
                assert await r.readexactly(len(header))==header
            else:
                header=b"\0"+user.bytes+b"\0\1\1\xbb\2\x09localhost"
                assert await r.readexactly(len(header))==header
                w.write(b"\0\0")
            x,y=await a.open_connection("127.0.0.1",port(src))
            await a.gather(copy(r,y),copy(x,w))
        except (OSError,a.IncompleteReadError):pass
        finally:w.close()
    trojan=await a.start_server(lambda r,w:relay(r,w,"trojan"),"127.0.0.1",0,ssl=tls)
    vless=await a.start_server(lambda r,w:relay(r,w,"vless"),"127.0.0.1",0,ssl=tls)
    async with src,trojan,vless:
        data=f"""proxies:
 - {{name: local-a, type: trojan, server: 127.0.0.1, sni: localhost, password: local-fixture, port: {port(trojan)}}}
 - {{name: local-b, type: vless, server: 127.0.0.1, servername: localhost, uuid: {user}, port: {port(vless)}, network: tcp, tls: true}}
"""
        req=json.dumps(dict(Body=data,Ids=[0,1],Target="https://localhost/sample"))
        proc=await a.create_subprocess_exec(os.environ["SYNCFLOW_ENGINE"],stdin=-1,stdout=-1,env=dict(os.environ,SSL_CERT_FILE=crt))
        out,_=await proc.communicate(req.encode())
        results=json.loads(out)["Samples"]
        print(results)
        assert len(results)==2 and all(row["Bytes"]==65536 for row in results)
        print("PASS Trojan TLS and VLESS TCP+TLS (loopback)")
if __name__=="__main__":
    with tempfile.TemporaryDirectory() as d:a.run(run(d))
