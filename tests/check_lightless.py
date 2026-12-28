"""Read an unpacked Lightless source tree, with no network requests or code execution."""
import re, sys
from pathlib import Path

root = Path(sys.argv[1]) / "LightlessSync"
if not (root/"LightlessSync.csproj").is_file():
    raise SystemExit("Pass the source root containing LightlessSync/LightlessSync.csproj")
version = re.search(r"<Version>([^<]+)</Version>", (root/"LightlessSync.csproj").read_text(encoding="utf-8-sig"))
print("Version:",version[1] if version else "unknown")
hits=[]
for src in sorted(root.rglob("*.cs")):
    for n,line in enumerate(src.read_text(encoding="utf-8-sig",errors="replace").splitlines(),1):
        if re.search(r'GetIpcProvider[<(]|RegisterFunc.*"LightlessSync\.|\bIWebProxy\b|GetIpcSubscriber.*(Download|Route|Transport)',line):
            hits.append((src.relative_to(root),n,line.strip()))
for path,n,s in hits:
    print(f"{path}:{n} {s}")
print("Text search only. Verify each result and the installed build. No adapter is enabled.")
