#!/usr/bin/env bash
# Use the real development imports and query with no native references or installed 8/9 targeting packs.
source "$(dirname "$0")/../../scripts/lib.sh"

work="$(mktemp -d "$1/stdlib-family.XXXXXXXX")"
project="$work/Probe.ktproj"
cat > "$project" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net8.0;net9.0</TargetFrameworks>
    <DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>
    <KotlinClrStdlibRef>false</KotlinClrStdlibRef>
  </PropertyGroup>
  <Import Project="$ROOT/eng/KotlinClr.targets" />
  <Target Name="RecordClasspath" DependsOnTargets="DotKtResolveFrontendClasspath">
    <WriteLinesToFile File="$work/classpath.txt" Overwrite="true"
        Lines="@(DotKtResolvedFrontendClasspath->'%(TargetFramework)|%(Kind)|%(Identity)')" />
  </Target>
</Project>
EOF

for pair in net8.0:net8.0 net9.0:net8.0 net9.0-windows:net8.0 net10.0:net10.0 net11.0:net10.0; do
    tfm="${pair%:*}"; expected="${pair#*:}"
    actual="$(dotnet msbuild "$project" -nologo "-p:TargetFramework=$tfm" -getProperty:_DotKtStdlibFamily)"
    [[ "$actual" == "$expected" ]] || die "$tfm selected '$actual', expected $expected"
done

override="-p:_DotKtStdlibBuildRoot=$work/unprepared"
if dotnet msbuild "$project" -nologo -p:TargetFramework=net9.0 "$override" \
    -t:EnsureDotKtStdlib > "$work/unprepared.log" 2>&1; then
    die "cold development build silently accepted a missing family"
fi
grep -Fq 'make stdlib DOTKT_STDLIB_FAMILY=net8.0' "$work/unprepared.log"

klib="$work/unprepared/clr-stdlib-frontend-klib/kotlin-stdlib-clr-frontend.klib"
mkdir -p "$(dirname "$klib")"
touch "$klib"  # This query returns identities only; there are no assemblies to pass to kotc or to project.
dotnet restore "$project" -v:q
dotnet msbuild "$project" -nologo -m:1 -p:BuildInParallel=false "$override" -t:RecordClasspath
diff -u <(printf '%s\n' "net8.0|Stdlib|$klib" "net9.0|Stdlib|$klib") "$work/classpath.txt"
echo "PASS  development stdlib family selection and outer classpath"
