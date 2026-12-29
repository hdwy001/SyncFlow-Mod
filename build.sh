#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${DALAMUD_CN:?set DALAMUD_CN}" "${DALAMUD_GLOBAL:?set DALAMUD_GLOBAL}"
export CGO_ENABLED=0 GOARCH=amd64
mkdir -p dist/CN dist/Global
(cd engine
if [[ ! -f vendor/modules.txt ]]; then go mod vendor; fi
GOOS=windows go build -buildvcs=false -mod=vendor -trimpath -ldflags="-s -w" -o ../dist/CN/SyncFlow.Check.exe .
GOOS=linux go build -buildvcs=false -mod=vendor -trimpath -o ../dist/check-linux .)
cp dist/CN/SyncFlow.Check.exe dist/Global/
hash=$(sha256sum dist/CN/SyncFlow.Check.exe |cut -d' ' -f1)
echo "namespace SyncFlow; internal static class EngineHash { public const string Value = \"$hash\"; }" >src/SyncFlow/EngineHash.cs
DALAMUD_HOME="$DALAMUD_CN" dotnet build src/SyncFlow -t:Rebuild -c Release -o dist/CN
DALAMUD_HOME="$DALAMUD_GLOBAL" dotnet build src/SyncFlow -t:Rebuild -c Release -o dist/Global
