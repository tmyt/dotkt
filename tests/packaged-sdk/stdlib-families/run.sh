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
# Only the colon-bearing app redirects its imports. Its ProjectReference needs its own restore state.
cat > Directory.Build.props <<EOF
<Project>
  <PropertyGroup Condition="'\$(MSBuildProjectName)' == 'App'">
    <MSBuildProjectExtensionsPath>$work/extensions/</MSBuildProjectExtensionsPath>
  </PropertyGroup>
</Project>
EOF
producer="$work/producer"
mkdir "$producer"
cat > "$producer/FamilyProducer.ktproj" <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
</Project>
EOF
cat > "$producer/References.kt" <<'EOF'
package familyrefs

class FamilyHost
companion val FamilyHost.answer: Int get() = 42

fun intText(): (Int) -> String = Int::toString
fun anyText(): (Any) -> String = Any::toString
fun trimText(): (String) -> String = String::trim

fun countByLength(words: List<String>): Map<Int, Int> = words.groupingBy { it.length }.eachCount()
fun wrapSequence(values: List<Int>): Sequence<Int> = Sequence { values.iterator() }

private fun counter() = object { var value = 0 }
fun statementObjectCount(): Int {
    val state = counter()
    object { init { state.value++ } }
    return state.value
}

// The exported body carries a selected stdlib binding into the consuming family.
inline fun regexMatches(hook: () -> Unit): (Regex, CharSequence) -> Boolean {
    hook()
    return Regex::matches
}

interface Ready { fun isInitialized(): Boolean }
interface Both : Lazy<String>, Ready

class State(private val initialized: Boolean) : Both {
    override val value: String get() = "sample"
    override fun isInitialized(): Boolean = initialized
}

inline fun probeReady(state: Both, transform: (Boolean) -> Boolean): Boolean =
    transform(state.isInitialized())
EOF
cat > "$producer/Generic.kt" <<'EOF'
package System.Runtime.CompilerServices

// Its CLR name includes arity, unlike the embedded C# extension marker.
class ExtensionMarkerAttribute<T>(val value: T)
EOF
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
  <ItemGroup Condition="'\$(TargetFramework)' == 'net8.0' or '\$(TargetFramework)' == 'net10.0'">
    <ProjectReference Include="../producer/FamilyProducer.ktproj" />
    <KotlinCompile Remove="NoCrossFamily.kt" />
  </ItemGroup>
  <ItemGroup Condition="'\$(TargetFramework)' != 'net8.0' and '\$(TargetFramework)' != 'net10.0'">
    <KotlinCompile Remove="CrossFamily.kt" />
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
  <!-- A direct reference can win conflict resolution independently on either side. -->
  <Target Name="SwapStdlibAsset" AfterTargets="FindReferenceAssembliesForReferences" Condition="'\$(SwapRole)' != ''">
    <ItemGroup Condition="'\$(SwapRole)' == 'compile'">
      <ReferencePathWithRefAssemblies Remove="@(ReferencePathWithRefAssemblies)" Condition="'%(Filename)' == 'DotKt.Stdlib'" />
      <ReferencePathWithRefAssemblies Include="\$(SwapPath)" />
    </ItemGroup>
    <ItemGroup Condition="'\$(SwapRole)' == 'runtime'">
      <ReferenceCopyLocalPaths Remove="@(ReferenceCopyLocalPaths)" Condition="'%(Filename)' == 'DotKt.Stdlib'" />
      <ReferenceCopyLocalPaths Include="\$(SwapPath)" />
    </ItemGroup>
  </Target>
</Project>
EOF
cat > "$project/App.kt" <<'EOF'
class LocalHost
private companion fun LocalHost.answer() = 42

fun main() {
    check(LocalHost.answer() == 42)
    val runtime = System.Environment.Version.Major
    check(System.AppContext.TargetFrameworkName == ".NETCoreApp,Version=v${runtime}.0")
    val deque = ArrayDeque<Int>()
    deque.addLast(20)
    check(deque.removeFirst() == 20 && arrayOf(1, 2, 3).copyOfRange(1, 3).contentEquals(arrayOf(2, 3)))
    check(mapOf("k" to 42).toClrDictionary().Count == 1)
    nativeOrdered()
    kotlinOrdered()
    crossFamily()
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
cat > "$project/CrossFamily.kt" <<'EOF'
import familyrefs.*

fun crossFamily() {
    check(FamilyHost.answer == 42)
    // Both apps call these non-inline functions in the same net8.0 producer DLL.
    check(countByLength(listOf("a", "bb", "cc")) == mapOf(1 to 1, 2 to 2)) { "producer groupingBy" }
    check(wrapSequence(listOf(3, 1, 4)).toList() == listOf(3, 1, 4)) { "producer Sequence factory" }
    check(statementObjectCount() == 1) { "statement object initializer" }

    val importedInt = intText()
    val localInt: (Int) -> String = Int::toString
    val repeatedInt: (Int) -> String = Int::toString
    check(importedInt(42) == "42" && importedInt == localInt && localInt == repeatedInt)
    check(importedInt.hashCode() == localInt.hashCode())

    val importedAny = anyText()
    val localAny: (Any) -> String = Any::toString
    check(importedAny(42) == "42" && importedAny == localAny && importedAny.hashCode() == localAny.hashCode())
    check((importedInt as Any) != (localAny as Any))

    val importedTrim = trimText()
    val localTrim: (String) -> String = String::trim
    check(importedTrim(" Kotlin ") == "Kotlin" && importedTrim == localTrim)
    check(importedTrim.hashCode() == localTrim.hashCode())

    val matches = regexMatches { }
    val pattern = Regex("Kotlin")
    check(matches(pattern, "Kotlin") && !matches(pattern, "Kotlin!"))

    val ready: Both = State(true)
    val notReady: Both = State(false)
    check(ready.isInitialized() && !notReady.isInitialized()) { "direct inherited dispatch" }
    check(probeReady(ready) { it } && probeReady(notReady) { !it }) { "inlined inherited dispatch" }
}
EOF
printf 'fun crossFamily() {}\n' > "$project/NoCrossFamily.kt"

dotnet restore "$project/App.ktproj" --configfile "$work/nuget.config" --nologo
dotnet msbuild "$project/App.ktproj" -m:1 -p:BuildInParallel=false -t:CaptureOuterClasspath -nologo
dotnet build "$project/App.ktproj" --no-restore -m:1 -p:BuildInParallel=false --nologo
producer_dll="$producer/bin/Debug/net8.0/FamilyProducer.dll"
packages="$(jq -er '.packageFolders | keys[0]' "$work/extensions/project.assets.json")"
packages="${packages%/}"
toolchain="$packages/dotkt.toolchain/$version/tools"
# Use the inner build without a project reference. Same package and assembly
# version; only the selected image differs. No recompilation needed.
for role in compile runtime; do
    if dotnet msbuild "$project/App.ktproj" -nologo -t:DotKtResolveReferenceSets -p:TargetFramework=net11.0 \
        -p:SwapRole="$role" -p:SwapPath="$packages/dotkt.stdlib/$version/lib/net8.0/DotKt.Stdlib.dll" \
        >"$work/swap-$role.log" 2>&1; then
        echo "Accepted the wrong stdlib $role image" >&2
        exit 1
    fi
    grep -Fq "DOTKTSDK004" "$work/swap-$role.log"
    grep -Fq "$role selected" "$work/swap-$role.log"
done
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
    if [[ "$tfm" == net8.0 || "$tfm" == net10.0 ]]; then
        grep -Fxq "$tfm||Reference|$obj/klib/FamilyProducer.klib|$producer_dll" "$work/classpath.txt"
        cmp "$bin/FamilyProducer.dll" "$producer_dll"
    fi
    # The colon tests kotc's classpath transport, but is also CoreCLR's path-list separator.
    runnable="$work/runnable-$tfm"; mkdir -p "$runnable"; cp -a "$bin/." "$runnable/"
    test "$(dotnet "$runnable/App.dll")" = "stdlib family CLR $runtime"
    verify=("$runnable/App.dll")
    if [[ "$tfm" == net8.0 || "$tfm" == net10.0 ]]; then
        verify+=("$runnable/FamilyProducer.dll")
    fi
    DOTKT_ILVERIFY_RUNTIME_VERSION="$runtime.0" bash "$root/tests/run-ilverify.sh" --strict "${verify[@]}"
done
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$project" "$work/classpath.txt" "${classpath_args[@]}"

# Kotlin uses KLIB metadata. Only a C# consumer exercises the extension graph itself.
mkdir "$work/marker"
cat > "$work/marker/Marker.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><LangVersion>14</LangVersion></PropertyGroup>
  <ItemGroup><Reference Include="FamilyProducer" HintPath="../producer/bin/Debug/net8.0/FamilyProducer.dll" /></ItemGroup>
</Project>
EOF
cat > "$work/marker/Program.cs" <<'EOF'
using System;
using System.Linq;
using familyrefs;

if (FamilyHost.answer != 42) throw new Exception("Unexpected extension result");
var library = typeof(FamilyHost).Assembly;
var marker = library.GetType("System.Runtime.CompilerServices.ExtensionMarkerAttribute", throwOnError: true);
var property = library.GetTypes().SelectMany(t => t.GetProperties()).Single(p => p.IsDefined(marker, false));
var instance = property.GetCustomAttributes(marker, false).Single();
if (marker.GetProperty("Name").GetValue(instance) is not string { Length: > 0 })
    throw new Exception("Missing extension marker name");
EOF
dotnet run --project "$work/marker/Marker.csproj"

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
# Relocate the packaged tools together so both KLIB paths are within the selected SDK tool root.
empty_toolchain="$work/stdlib-only-tools"
cp -a --reflink=auto "$toolchain" "$empty_toolchain"
frontend="$empty_toolchain/stdlib/net8.0/kotlin-stdlib-clr-frontend.klib"
older="$empty_toolchain/older frontend.klib"
cp "$frontend" "$older"
touch -t 200001010000 "$older"
cmp "$frontend" "$older"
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
    dotnet msbuild "$empty/Empty.ktproj" -t:'CaptureClasspath;KotlinCompile' -p:DesignTimeBuild=true \
        -p:DotKtToolchainDir="$empty_toolchain/" -nologo "$@"
}
empty_obj="$empty/obj/Debug/net8.0/linux-x64"
compile_empty
before="$(stat -c %y "$empty_obj/bir/.stamp")"
grep -Fxq "net8.0|linux-x64|Stdlib|$frontend|" "$empty_obj/classpath.txt"
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$empty" "$empty_obj/classpath.txt" \
    net8.0@linux-x64 "$empty_obj/dotkt-kotc.rsp"
test "$(wc -l < "$empty_obj/classpath.txt")" -eq 1
compile_empty
test "$(stat -c %y "$empty_obj/bir/.stamp")" = "$before"
test "$older" -ot "$empty_obj/bir/.stamp"
compile_empty "-p:_DotKtFrontendStdlibKlib=$older"
test "$(stat -c %y "$empty_obj/bir/.stamp")" != "$before"
grep -Fxq "net8.0|linux-x64|Stdlib|$older|" "$empty_obj/classpath.txt"
python3 "$root/tests/packaged-sdk/assert-frontend-classpath.py" "$empty" "$empty_obj/classpath.txt" \
    net8.0@linux-x64 "$empty_obj/dotkt-kotc.rsp"
echo "Matched stdlib families, target-specific reference packs and runtime execution verified"
