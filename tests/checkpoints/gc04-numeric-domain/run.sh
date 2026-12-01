#!/usr/bin/env bash
set -euo pipefail
# Execute only after B PASS / Root C launch. Distinct writable run dir outside signed source.
role="$1" sdk="$(realpath "$2")" engine="$(realpath "$3")" out="$(realpath -m "$4")"
D="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
case "$out/" in "$D/"*) exit 2;; esac
test ! -e "$out"
mkdir -p "$out/"{src,tmp,home,cli,pkg,cache,data,state,config,run}
export HOME="$out/home" DOTNET_CLI_HOME="$out/cli" TMPDIR="$out/tmp" TMP="$out/tmp" TEMP="$out/tmp"
export XDG_CACHE_HOME="$out/cache" XDG_DATA_HOME="$out/data" XDG_STATE_HOME="$out/state" XDG_CONFIG_HOME="$out/config" XDG_RUNTIME_DIR="$out/run"
export NUGET_PACKAGES="$out/pkg/" NUGET_SCRATCH="$out/tmp/NuGetScratch" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 MSBUILDDISABLENODEREUSE=1 LC_ALL=C TZ=Etc/UTC
[[ "$("$sdk" --version)" == "9.0.321" ]]
cd "$D"
cp Harness.csproj Program.cs NuGet.Config "$out/src/"
inventory() { (cd "$engine"; find . -maxdepth 1 -type f -print0 | sort -z | xargs -0 sha256sum); }
inventory > "$out/before.all17"; test "$(wc -l < "$out/before.all17")" -eq 17
"$sdk" restore "$out/src/Harness.csproj" --configfile "$out/src/NuGet.Config" --disable-parallel -p:EngineDir="$engine" > "$out/restore.log" 2>&1
"$sdk" build "$out/src/Harness.csproj" --no-restore -m:1 -c Debug -p:EngineDir="$engine" > "$out/build.log" 2>&1
runner="$out/src/bin/Debug/net9.0/Harness.dll"
invoke() {
  local fixture="$1" mode="$2" group="$3"
  "$sdk" "$runner" "$engine" "$D/$fixture" "$mode" > "$out/$group.log" 2>&1
  python3 check.py "$group" "$out/$group.log"
}
case "$role" in
 stock) invoke compiler.ts absent absent; invoke compiler.ts compiler stock;;
 candidate)
  invoke compiler.ts compiler candidate
  invoke precision.ts compiler precision.ts
  invoke projection32.ts projection projection32.ts
  invoke projection-id.ts projection projection-id.ts;;
 *) exit 2;;
esac
inventory > "$out/after.all17"; cmp "$out/before.all17" "$out/after.all17"
