#!/usr/bin/env bash
# Build a packaged consumer with an SDK installation that cannot see the .NET 10 runtime.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../../.." && pwd)"
scenario="$(cd "$(dirname "$0")" && pwd)"
config=$1 version=$2 work=$3
mkdir -p "$work"
cp "$config" "$work/nuget.config"
cd "$work"
cat > global.json <<EOF
{"sdk":{"version":"11.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF

sdk="$(dotnet --version)"
[[ "$sdk" == 11.* ]]
sdk_dir="$(dotnet --list-sdks | awk -v version="$sdk" '$1 == version { sub(/^[^[]*\[/, ""); sub(/\]$/, ""); print }')"
[[ -d "$sdk_dir/$sdk" ]]
dotnet_root="${sdk_dir%/sdk}"

make_host() {
    local host=$1 major=$2 entry
    mkdir -p "$host/host/fxr" "$host/shared/Microsoft.NETCore.App"
    # Copy the muxer: invoking a symlink to it would use the original installation.
    cp "$dotnet_root/dotnet" "$host/dotnet"
    for entry in "$dotnet_root"/host/fxr/"$major".*; do
        if [[ -d "$entry" ]]; then ln -sfn "$entry" "$host/host/fxr/${entry##*/}"; fi
    done
    for entry in "$dotnet_root"/shared/Microsoft.NETCore.App/"$major".*; do
        if [[ -d "$entry" ]]; then ln -sfn "$entry" "$host/shared/Microsoft.NETCore.App/${entry##*/}"; fi
    done
}

use_host() {
    local host=$1 major=$2 runtimes
    unset DOTNET_HOST_PATH DOTNET_ROLL_FORWARD DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX DOTNET_ROLL_FORWARD_TO_PRERELEASE
    export DOTNET_ROOT="$host" PATH="$host:$PATH"
    runtimes="$(dotnet --list-runtimes)"
    printf '%s\n' "$runtimes"
    awk -v major="$major" '$1 != "Microsoft.NETCore.App" || $2 !~ ("^" major "[.]") { exit 1 }' <<<"$runtimes"
}

check_tool_launches() {
    local tools=$1 tool output status expected floor
    for tool in dll2klib bir2cir ilemit; do
        floor=10.0.0
        if [[ "$tool" == ilemit ]]; then floor=10.0.12; fi
        jq -e --arg floor "$floor" '.runtimeOptions |
            .tfm == "net10.0" and .rollForward == "Major" and .framework.version == $floor' \
            "$tools/$tool/$tool.runtimeconfig.json" >/dev/null
        # These CLIs report usage on missing arguments, after starting managed Main.
        expected=1
        if [[ "$tool" == dll2klib ]]; then expected=2; fi
        status=0
        output="$(dotnet "$tools/$tool/$tool.dll" 2>&1)" || status=$?
        if [[ "$status" != "$expected" || "$output" != *usage:* ]]; then
            printf '%s did not reach its usage handler (exit %s):\n%s\n' "$tool" "$status" "$output" >&2
            return 1
        fi
    done
}

host11="$PWD/dotnet11"
host10="$PWD/dotnet10"
make_host "$host11" 11
make_host "$host10" 10
mkdir -p "$host11/sdk"
ln -sfn "$sdk_dir/$sdk" "$host11/sdk/$sdk"
ln -sfn "$dotnet_root/packs" "$host11/packs"

mkdir -p native
cat > native/Native.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
</Project>
EOF
cat > native/Probe.cs <<'EOF'
namespace HostProbe;
public static class Native
{
    public static int Code() => 42;
}
EOF
cat > App.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ApplicationManifest>probe.manifest</ApplicationManifest>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="native/Native.csproj" /></ItemGroup>
</Project>
EOF
cat > probe.manifest <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <assemblyIdentity name="DotKt.Net11.HostSmoke" version="1.0.0.0" type="win32" />
</assembly>
EOF
cat > App.kt <<'EOF'
import HostProbe.Native

fun main() {
    check(System.AppContext.TargetFrameworkName == ".NETCoreApp,Version=v11.0")
    check(System.Environment.Version.Major == 11)
    check(Native.Code() == 42)
}
EOF

intermediate="obj/Debug/net11.0"
app="bin/Debug/net11.0/App.dll"
(
    use_host "$host11" 11
    [[ "$(dotnet --version)" == "$sdk" ]]
    dotnet build App.ktproj --nologo
    # The target attribute alone does not establish which compile-time reference pack was used.
    dotnet msbuild App.ktproj -nologo -t:DotKtResolveReferenceSets \
        -getItem:_DotKtCompileReference -getProperty:DotKtToolchainDir > selected.json
    jq -e 'any(.Items._DotKtCompileReference[]; .FullPath | endswith("/ref/net11.0/System.Runtime.dll"))' selected.json
    [[ -s "$intermediate/klib/Native.klib" ]]
    roslyn="$(jq -er '.NativeResourceSdkAssembly' "$intermediate/dotkt-resolved-emit-options.json")"
    roslyn="$(realpath "$roslyn")"
    [[ "$roslyn" == "$(realpath "$sdk_dir/$sdk")/"* && "${roslyn##*/}" == Microsoft.CodeAnalysis.dll ]]
    grep -aFq 'DotKt.Net11.HostSmoke' "$app"
    jq -e '(.runtimeOptions.rollForward // "Minor") == "Minor"' "bin/Debug/net11.0/App.runtimeconfig.json" >/dev/null
    dotnet "$app"
    check_tool_launches "$(jq -er '.Properties.DotKtToolchainDir' selected.json)"
    if dotnet msbuild App.ktproj -t:DotKtValidateTargetFramework -p:TargetFramework=net7.0 > unsupported.log 2>&1; then
        echo 'Unexpectedly accepted net7.0' >&2; exit 1
    fi
    grep -F 'DOTKTSDK001' unsupported.log
)
(
    use_host "$host10" 10
    check_tool_launches "$(jq -er '.Properties.DotKtToolchainDir' selected.json)"
)
# ILVerify itself is a separate .NET 10 tool; verify against the application's .NET 11 runtime assemblies.
DOTKT_ILVERIFY_RUNTIME_VERSION=11.0 bash "$repo/tests/run-ilverify.sh" --strict "$app"
bash "$scenario/closed-hierarchy.sh" "$PWD/obj/closed-hierarchy"
