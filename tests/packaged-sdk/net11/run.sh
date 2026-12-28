#!/usr/bin/env bash
# Use the packaged gate's isolated NuGet config and select an 11 SDK only for this consumer.
set -euo pipefail
scenario="$(cd "$(dirname "$0")" && pwd)"
config=$1 version=$2 work=$3
mkdir -p "$work"
cp "$config" "$work/nuget.config"
cd "$work"
cat > global.json <<EOF
{"sdk":{"version":"11.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF
cat > App.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>
</Project>
EOF
cat > App.kt <<'EOF'
fun main() {
    // TargetFrameworkName reads the entry assembly's TargetFrameworkAttribute.
    check(System.AppContext.TargetFrameworkName == ".NETCoreApp,Version=v11.0")
    check(System.Environment.Version.Major == 11)
}
EOF
dotnet build App.ktproj --nologo
# The metadata and runtime checks alone cannot distinguish compiling against the .NET 10 ref pack.
dotnet msbuild App.ktproj -nologo -t:DotKtResolveReferenceSets -getItem:_DotKtCompileReference \
    | jq -er '.Items._DotKtCompileReference[].FullPath' | grep -F '/ref/net11.0/System.Runtime.dll' >/dev/null
dotnet bin/Debug/net11.0/App.dll
if dotnet msbuild App.ktproj -t:DotKtValidateTargetFramework -p:TargetFramework=net7.0 > unsupported.log 2>&1; then
    echo 'Unexpectedly accepted net7.0' >&2; exit 1
fi
grep -F 'DOTKTSDK001' unsupported.log
bash "$scenario/closed-hierarchy.sh" "$PWD/obj/closed-hierarchy"
bash "$scenario/extension-indexers.sh" "$PWD/obj/extension-indexers"
bash "$scenario/export-extension-indexers.sh" "$PWD/obj/export-extension-indexers"
