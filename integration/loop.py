"""No outbound traffic. Two loopback test endpoints exclusively forward to this fixture's TLS origin."""
import ipaddress
import asyncio as a, hashlib, os, ssl, subprocess, pathlib, tempfile
root=pathlib.Path(__file__).resolve().parent
def port(s):return s.sockets[0].getsockname()[1]
async def run(tmp,dal,encrypted,family):
    node="127.0.0.1" if family=="ipv4" else "::1"
    literal=family=="literal6"
    ip=ipaddress.ip_address("2001:db8::12").packed
    print(dal,family,encrypted,flush=True)
    crt=tmp+"/crt.pem"; key=tmp+"/key.pem"
    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-keyout",key,"-out",crt,
         "-days","1","-subj","/CN=cdn.syncflow.test","-addext","subjectAltName=DNS:cdn.syncflow.test,DNS:other.syncflow.test,IP:2001:db8::12"],stderr=subprocess.DEVNULL,check=True)
    sslctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    sslctx.load_cert_chain(crt,key)
    files=[os.urandom(1572864),os.urandom(1572864)]
    hashes=[hashlib.sha256(f).hexdigest().upper() for f in files]
    ready=a.Event();started=set();routes=set();sockets=[];errors=[];requests=[]
    async def origin(r,w):
        try:
            while await one(r,w):pass
        except a.IncompleteReadError as ex:
            if ex.partial:errors.append("partial request")
        except ConnectionResetError: pass
        finally:w.close()
    async def one(r,w):
        try:
            h=await r.readuntil(b'\r\n\r\n')
            path=h.split(b' ')[1]
            requests.append(path)
            if path in (b'/a.tex?sig=fixture',b'/b.mdl?sig=fixture',b'/drain'):
                assert b'authorization:' not in h.lower()
                if path!=b'/drain':
                    started.add(path)
                    if len(started)==2:ready.set()
                    await a.wait_for(ready.wait(),12)
                data=files[int(path.startswith(b'/b.'))]
                w.write(b'HTTP/1.1 200 OK\r\nETag: "file-v1"\r\nContent-Length: 1572864\r\nConnection: keep-alive\r\n\r\n')
                for i in range(0,len(data),32768):
                    await a.sleep(0.002);w.write(data[i:i+32768]);await w.drain()
                return True
            elif path==b'/fail':
                w.write(b'HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n')
            else:
                if path==b'/auth':assert b'Authorization: Bearer test-only' in h
                if path==b'/range':assert b'Range: bytes=12-' in h
                if path==b'/upload':assert await r.readexactly(6)==b'sample'
                w.write(b'HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n')
            if path not in (b"/a.tex?sig=fixture",b"/b.mdl?sig=fixture",b"/drain"):await w.drain()
        except a.IncompleteReadError:raise
        except Exception as ex:errors.append(repr(ex))
    src=await a.start_server(origin,"127.0.0.1",0,ssl=sslctx)
    async def pump(r,w):
        try:
            while b:=await r.read(32768):
                w.write(b);await w.drain()
        except OSError:pass
        finally:w.close()
    async def tunnel(r,w,kind):
        try:
            if kind=="Trojan":
                prefix=hashlib.sha224(b"local-fixture").hexdigest().encode()+b"\r\n\1\3\x11cdn.syncflow.test\1\xbb\r\n"
                assert await r.readexactly(len(prefix))==prefix
            elif kind=="VLESS":
                prefix=b"\0"+bytes.fromhex("3e5362bde53c4a0db3b68814aec7d0cf")+b"\0\1\1\xbb\2\x11cdn.syncflow.test"
                assert await r.readexactly(len(prefix))==prefix
                w.write(b"\0\0")
            elif kind=="HTTP":
                data=await r.readuntil(b'\r\n\r\n')
                assert data.startswith(b'CONNECT [2001:db8::12]:443 ' if literal else (b'CONNECT cdn.syncflow.test:443 ',b'CONNECT other.syncflow.test:443 ')),data[:60]
                if b'other.syncflow.test' in data:await a.sleep(.5)
                assert b'fixture' not in data
                w.write(b'HTTP/1.1 200 Connection Established\r\n\r\n')
            else:
                async def field():return await r.readexactly((await r.readexactly(1))[0])
                assert await r.readexactly(1)==b'\5' and 0 in await field()
                w.write(b'\5\0')
                assert await r.readexactly(4)==(b'\5\1\0\4' if literal else b'\5\1\0\3')
                if literal:assert await r.readexactly(16)==ip
                else:
                    dest=await field()
                    assert dest in [b'cdn.syncflow.test',b'other.syncflow.test']
                    if family=="ipv4" and dest==b'cdn.syncflow.test':await a.sleep(.5)
                assert await r.readexactly(2)==b'\1\xbb'
                w.write(b'\5\0\0\1\x7f\0\0\1\0\0')
            routes.add(kind);sockets.append(kind);x,y=await a.open_connection("127.0.0.1",port(src))
            await a.gather(pump(r,y),pump(x,w))
        except Exception as ex:errors.append(repr(ex))
        finally:w.close()
    h=await a.start_server(lambda r,w:tunnel(r,w,"Trojan" if encrypted else "HTTP"),node,0,ssl=sslctx if encrypted else None)
    s=await a.start_server(lambda r,w:tunnel(r,w,"VLESS" if encrypted else "SOCKS5"),node,0,ssl=sslctx if encrypted else None)
    async with src,h,s:
        proc=await a.create_subprocess_exec("dotnet",str(root/"bin/Debug/net10.0/BridgeChecks.dll"),os.environ[dal],os.environ['LL_STOCK'],os.environ['SYNCFLOW_ENGINE'],*(str(port(k)) for k in [src,h,s]),*hashes,"tls" if encrypted else "basic",family,env=dict(os.environ,SSL_CERT_FILE=crt))
        try:rc=await a.wait_for(proc.wait(),45)
        except TimeoutError:proc.kill();raise
        print(dal,sorted(routes),len(requests),"origin requests",len(sockets),"connections",errors)
        assert not errors and rc==0 and len(routes)==2 and requests.count(b'/fail')==1
if __name__=="__main__":
    subprocess.run(["dotnet","build",str(root)],check=True)
    for dal in ["DALAMUD_CN","DALAMUD_GLOBAL"]:
        for mode in [False,True]:
            for family in (["ipv4","ipv6"] if mode else ["ipv4","ipv6","literal6","dns6"]):
                with tempfile.TemporaryDirectory() as d:a.run(run(d,dal,mode,family))
