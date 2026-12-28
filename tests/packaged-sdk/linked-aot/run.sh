#!/usr/bin/env bash
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
feed="$(realpath "$1")" version="$2"
native_feed=https://api.nuget.org/v3/index.json
if (( $# == 4 )); then native_feed="$(realpath "$4")"; fi
mkdir "$3" # Require a fresh workspace for restore and both publishes.
work="$(realpath "$3")"
cd "$work"
ulimit -c 0
export NUGET_PACKAGES="$work/packages"
unset NUGET_FALLBACK_PACKAGES
export NUGET_HTTP_CACHE_PATH="$work/http-cache"
cat > nuget.config <<EOF
<configuration>
  <config><add key="globalPackagesFolder" value="./packages" /></config>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSources><clear /><add key="dotkt" value="$feed" /><add key="native" value="$native_feed" /></packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="dotkt"><package pattern="DotKt.*" /></packageSource>
    <packageSource key="native">
      <package pattern="Microsoft.NETCore.App.*" />
      <package pattern="Microsoft.AspNetCore.App.*" />
      <package pattern="Microsoft.NET.ILLink.Tasks" />
      <package pattern="Microsoft.DotNet.ILCompiler" />
      <package pattern="runtime.linux-x64.Microsoft.DotNet.ILCompiler" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF
cat > global.json <<EOF
{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF
mkdir lib linked ordinary direct
cp "$fixture"/lib/{Lib.ktproj,Lib.kt} lib/
for host in linked ordinary; do
  cp "$fixture"/host/{Host.csproj,Program.cs} "$host/"
done
cp "$fixture/host/Host.csproj" direct/

logged() {
  local log="$1"; shift
  if ! "$@" > "$log" 2>&1; then
    tail -40 "$log" >&2
    return 1
  fi
}
publish() {
  local host="$1"; shift
  logged "$host.publish.log" dotnet publish "$host/Host.csproj" -c Release -r linux-x64 --nologo "$@"
  logged "$host.run.log" "$host/bin/Release/net10.0/linux-x64/publish/Host"
  diff -u <(printf '2\n9\n') "$host.run.log"
}
publish linked -p:RunILLink=true
# Verify the test exercised the linked input, not the ordinary NativeAOT path.
grep -Fx 'obj/Release/net10.0/linux-x64/linked/Host.dll' linked/obj/Release/net10.0/linux-x64/native/Host.ilc.rsp
publish ordinary

# A direct package consumer uses the same hook. Exercise the SDK's actual
# preparation target without another native build or a project reference.
# Only this copy consumes the package directly. Pin the actual feed version in
# the project itself so project discovery never resolves an unspecified version.
logged direct.add.log dotnet add direct/Host.csproj package DotKt.Stdlib --version "$version" --no-restore
args=(-p:DirectStdlib=true -p:RuntimeIdentifier=linux-x64
      -p:SelfContained=true -p:SuppressTrimAnalysisWarnings=true)
check_args() {
  local name="$1" expected="$2" actual; shift 2
  logged "$name.restore.log" dotnet restore direct/Host.csproj "${args[@]}" "$@"
  logged "$name.args.log" dotnet msbuild direct/Host.csproj -nologo -t:ReadTrimmerArgs -getProperty:_ExtraTrimmerArgs \
    "${args[@]}" "$@"
  read -r actual < "$name.args.log"
  if [[ "$actual" != "$expected" ]]; then
    printf 'Unexpected linker arguments (%s): %s (expected %s)\n' "$name" "$actual" "$expected" >&2
    return 1
  fi
}
check_args direct '--keep-dep-attributes true --notrimwarn' -p:RunILLink=true
check_args explicit '--keep-dep-attributes true --keep-dep-attributes false --notrimwarn' -p:RunILLink=true -p:TestKeepDeps=false
check_args quoted '--keep-dep-attributes true "--keep-dep-attributes" false' -p:RunILLink=true '-p:_ExtraTrimmerArgs=%22--keep-dep-attributes%22 false'
check_args data '--keep-dep-attributes true --custom-data "note=use --keep-dep-attributes here"' -p:RunILLink=true '-p:_ExtraTrimmerArgs=--custom-data %22note=use --keep-dep-attributes here%22'
check_args no-link '--notrimwarn' -p:RunILLink=false
check_args trim-only '--notrimwarn' -p:PublishAot=false -p:PublishTrimmed=true
