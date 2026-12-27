#!/usr/bin/env bash
# Exercise package selection and application compile references independently.
set -euo pipefail
root="$(cd "$(dirname "$0")/../../.." && pwd)"
config="$1" version="$2" work="$3"
mkdir -p "$work"
work="$(realpath "$work")"
cp "$config" "$work/nuget.config"
cd "$work"
cat > global.json <<EOF
{"sdk":{"version":"11.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$version"}}
EOF

# Keep NuGet's wildcard import directory outside the delimiter-bearing project
# spelling so the Unix probe reaches kotc's classpath transport.
project="$work/Mixed"
[[ "${OS:-}" == Windows_NT ]] || project+=":family"
mkdir -p "$project"
extensions="-p:MSBuildProjectExtensionsPath=$work/extensions/"
cat > "$project/App.ktproj" <<EOF
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <UseAppHost>false</UseAppHost>
    <TargetFrameworks>net8.0;net9.0;net10.0;net11.0</TargetFrameworks>
  </PropertyGroup>
  <ItemGroup Condition="'\$(TargetFramework)' == 'net8.0'">
    <KotlinCompile Remove="NativeOrdered.kt" />
  </ItemGroup>
  <ItemGroup Condition="'\$(TargetFramework)' != 'net8.0'">
    <KotlinCompile Remove="NoNativeOrdered.kt" />
  </ItemGroup>
  <ItemGroup Condition="'\$(TargetFramework)' == 'net8.0' or '\$(TargetFramework)' == 'net9.0'">
    <KotlinCompile Remove="KotlinOrdered.kt" />
  </ItemGroup>
  <ItemGroup Condition="'\$(TargetFramework)' == 'net10.0' or '\$(TargetFramework)' == 'net11.0'">
    <KotlinCompile Remove="NoKotlinOrdered.kt" />
  </ItemGroup>
  <Target Name="CaptureOuterClasspath" DependsOnTargets="DotKtResolveFrontendClasspath">
    <WriteLinesToFile File="$work/classpath.txt"
        Lines="@(DotKtResolvedFrontendClasspath->'%(TargetFramework)|%(RuntimeIdentifier)|%(Kind)|%(Identity)|%(SourceAssembly)')"
        Overwrite="true" />
  </Target>
  <Target Name="CaptureInnerCompileReferences" BeforeTargets="KotlinCompile" DependsOnTargets="DotKtResolveReferenceSets">
    <WriteLinesToFile File="\$(IntermediateOutputPath)selected-refs.txt"
        Lines="@(_DotKtCompileReference->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
EOF
cat > "$project/App.kt" <<'EOF'
fun main() {
    val runtime = System.Environment.Version.Major
    check(System.AppContext.TargetFrameworkName == ".NETCoreApp,Version=v${runtime}.0")
    val deque = ArrayDeque<Int>()
    deque.addLast(20)
    check(deque.removeFirst() == 20 && arrayOf(1, 2, 3).copyOfRange(1, 3).contentEquals(arrayOf(2, 3)))
    check(mapOf("k" to 42).toClrDictionary().Count == 1)
    nativeOrdered()
    kotlinOrdered()
    println("stdlib family CLR $runtime")
}
EOF
cat > "$project/NativeOrdered.kt" <<'EOF'
fun nativeOrdered() {
    val map = System.Collections.Generic.OrderedDictionary<String, Int>()
    map.Add("native", 42)
    check(map.Count == 1)
}
EOF
printf 'fun nativeOrdered() {}\n' > "$project/NoNativeOrdered.kt"
cat > "$project/KotlinOrdered.kt" <<'EOF'
fun kotlinOrdered() {
    val map = linkedMapOf("first" to 1, "second" to 2).toClrOrderedDictionary()
    check(map.Count == 2)
}
EOF
printf 'fun kotlinOrdered() {}\n' > "$project/NoKotlinOrdered.kt"

dotnet restore "$project/App.ktproj" --configfile "$work/nuget.config" "$extensions" --nologo
dotnet msbuild "$project/App.ktproj" "$extensions" -m:1 -p:BuildInParallel=false -t:CaptureOuterClasspath -nologo
dotnet build "$project/App.ktproj" --no-restore "$extensions" -m:1 -p:BuildInParallel=false --nologo
packages="$(jq -er '.packageFolders | keys[0]' "$work/extensions/project.assets.json")"
packages="${packages%/}"
toolchain="$packages/dotkt.toolchain/$version/tools"
classpath_args=()
for tfm in net8.0 net9.0 net10.0 net11.0; do
    case "$tfm" in
        net8.0|net9.0) family=net8.0 ;;
        *) family=net10.0 ;;
    esac
    runtime="${tfm#net}"; runtime="${runtime%.0}"
    obj="$project/obj/Debug/$tfm"
    bin="$project/bin/Debug/$tfm"
    classpath_args+=("$tfm" "$obj/dotkt-kotc.rsp")
    grep -Fxq "$tfm||Stdlib|$toolchain/stdlib/$family/kotlin-stdlib-clr-frontend.klib|" "$work/classpath.txt"
    grep -Fxq "$toolchain/stdlib/$family/DotKt.Private.Stdlib.dll" "$obj/selected-refs.txt"
    grep -Fq "/ref/$tfm/System.Runtime.dll" "$obj/selected-refs.txt"
    test -s "$toolchain/stdlib/$family/DotKt.Private.Stdlib.dll.links"
    cmp "$bin/DotKt.Stdlib.dll" "$packages/dotkt.stdlib/$version/lib/$family/DotKt.Stdlib.dll"
    # The colon tests kotc's classpath transport, but is also CoreCLR's path-list separator.
    runnable="$work/runnable-$tfm"; mkdir -p "$runnable"; cp -a "$bin/." "$runnable/"
    test "$(dotnet "$runnable/App.dll")" = "stdlib family CLR $runtime"
    DOTKT_ILVERIFY_RUNTIME_VERSION="$runtime.0" bash "$root/tests/run-ilverify.sh" --strict "$runnable/App.dll"
done
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$project" "$work/classpath.txt" "${classpath_args[@]}"

# The v9 app can use its native OrderedDictionary but must not see the Kotlin extension from v10.
mkdir "$work/absence"
cat > "$work/absence/Absent.ktproj" <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>
</Project>
EOF
printf 'fun absent() = mapOf("key" to 1).toClrOrderedDictionary()\n' > "$work/absence/Absent.kt"
if dotnet build "$work/absence/Absent.ktproj" --nologo >"$work/absence.log" 2>&1; then
    echo "net9.0 unexpectedly imported the net10.0 stdlib extension" >&2
    exit 1
fi
grep -Eq 'UNRESOLVED_REFERENCE.*toClrOrderedDictionary' "$work/absence.log"

# A RID-specific classpath can legally contain only the stdlib KLIB. Design mode uses the same target,
# and incremental compilation must see a switch to identical KLIB content at an older path.
empty="$work/stdlib-only"
mkdir "$empty"
cat > "$empty/Empty.ktproj" <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework><RuntimeIdentifier>linux-x64</RuntimeIdentifier>
    <DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences><KotlinClrStdlibRef>false</KotlinClrStdlibRef>
  </PropertyGroup>
  <Target Name="CaptureClasspath" DependsOnTargets="DotKtResolveFrontendClasspath">
    <WriteLinesToFile File="$(IntermediateOutputPath)classpath.txt"
        Lines="@(DotKtResolvedFrontendClasspath->'%(TargetFramework)|%(RuntimeIdentifier)|%(Kind)|%(Identity)|%(SourceAssembly)')"
        Overwrite="true" />
  </Target>
</Project>
EOF
dotnet restore "$empty/Empty.ktproj" --configfile "$work/nuget.config" --nologo
compile_empty() {
    dotnet msbuild "$empty/Empty.ktproj" -t:'CaptureClasspath;KotlinCompile' -p:DesignTimeBuild=true -nologo "$@"
}
empty_obj="$empty/obj/Debug/net8.0/linux-x64"
compile_empty
before="$(stat -c %y "$empty_obj/bir/.stamp")"
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$empty" "$empty_obj/classpath.txt" \
    net8.0@linux-x64 "$empty_obj/dotkt-kotc.rsp"
test "$(wc -l < "$empty_obj/classpath.txt")" -eq 1
compile_empty
test "$(stat -c %y "$empty_obj/bir/.stamp")" = "$before"
older="$work/older frontend.klib"
cp "$toolchain/stdlib/net8.0/kotlin-stdlib-clr-frontend.klib" "$older"
touch -t 200001010000 "$older"
compile_empty "-p:_DotKtFrontendStdlibKlib=$older"
test "$(stat -c %y "$empty_obj/bir/.stamp")" != "$before"
grep -Fxq "net8.0|linux-x64|Stdlib|$older|" "$empty_obj/classpath.txt"
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$empty" "$empty_obj/classpath.txt" \
    net8.0@linux-x64 "$empty_obj/dotkt-kotc.rsp"
echo "Matched stdlib families, target-specific reference packs and runtime execution verified"
