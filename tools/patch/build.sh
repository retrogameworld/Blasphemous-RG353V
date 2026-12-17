#!/bin/bash
# patch/build.sh (port.toml [build] commands, run by `pmu port package` in the port's folder, BUILD = its build folder):
# blas43, the port's 4:3 patch of Assembly-CSharp.dll, as a self-contained single file for an aarch64 handheld (no .NET
# there), published as tools/asmpatch/build.sh publishes asmpatch. -> $BUILD/blas43
set -euo pipefail
cd "$(dirname "$0")"
DOTNET=${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}
export DOTNET_ROOT=${DOTNET_ROOT:-$(dirname "$(readlink -f "$DOTNET")")} DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
OUT=${BUILD:?BUILD: the build folder}/blas43-arm64
rm -rf obj bin "$OUT"   # a trimmed obj/ from before keeps this machine's paths (see the check below)
"$DOTNET" publish blas43.csproj -c Release -r linux-arm64 --self-contained -p:PublishSingleFile=true \
  -p:PublishTrimmed=true -p:InvariantGlobalization=true -p:DebugType=none -p:TrimmerRemoveSymbols=true \
  -o "$OUT" -v q -nologo | grep -E "error|warn" || true
[ -f "$OUT/blas43" ] || { echo "blas43: linux-arm64 publish failed"; exit 1; }
# it goes into the port: it must not name this machine's folders
if LC_ALL=C grep -a -q -F "$PWD" "$OUT/blas43"; then echo "blas43: $OUT/blas43 names $PWD"; exit 1; fi
cp "$OUT/blas43" "$BUILD/blas43"
rm -rf obj bin
echo "built $BUILD/blas43"
