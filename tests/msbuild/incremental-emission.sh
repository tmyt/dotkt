#!/usr/bin/env bash
# The dev import owns the stateful matrix. The packaged SDK runs only the entry-point smoke.
set -Eeuo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
work="${1:?scratch directory required}"
sdk="${2:-Microsoft.NET.Sdk}"
nuget_config="${3:-}"
trap 'echo "FAIL incremental-emission at line $LINENO; logs: $work" >&2' ERR
rm -f "$work/producer/fail-hook"
mkdir -p "$work/producer" "$work/kotlin-consumer" "$work/csharp-consumer"

write_kotlin_project() {
	local path="$1" reference="$2"
	cat > "$path" <<EOF
<Project Sdk="$sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
    <ProduceReferenceAssembly Condition="'$reference' == ''">true</ProduceReferenceAssembly>
    <TargetsTriggeredByCompilation>AssertExistingCompilationHook</TargetsTriggeredByCompilation>
  </PropertyGroup>
EOF
	if [[ "$sdk" == Microsoft.NET.Sdk ]]; then
		printf '  <Import Project="%s/eng/KotlinClr.targets" />\n' "$ROOT" >> "$path"
	fi
	if [[ -n "$reference" ]]; then
		printf '  <ItemGroup><ProjectReference Include="%s" /></ItemGroup>\n' "$reference" >> "$path"
	fi
	cat >> "$path" <<'EOF'
  <Target Name="AddRuntimeOnlyInput" BeforeTargets="DotKtResolveReferenceSets" Condition="'$(TestRuntimeOnlyRef)' != ''">
    <ItemGroup>
      <ReferenceCopyLocalPaths Include="$(TestRuntimeOnlyRef)" />
    </ItemGroup>
  </Target>
  <Target Name="AssertExistingCompilationHook">
    <GetAssemblyIdentity AssemblyFiles="@(IntermediateAssembly)" />
    <Message Importance="high" Text="Incremental probe compilation hook observed $(TargetName)$(TargetExt)" />
    <Error Condition="Exists('$(MSBuildProjectDirectory)/fail-hook')" Text="Intentional existing hook failure" />
  </Target>
</Project>
EOF
}
write_kotlin_project "$work/producer/Probe.ktproj" ""
write_kotlin_project "$work/kotlin-consumer/Consumer.ktproj" "../producer/Probe.ktproj"
cat > "$work/producer/Probe.kt" <<'EOF'
package incremental
class Api { fun value(): Int = 42 }
fun answer(): Int = Api().value()
fun main() { println("PASS incremental Kotlin entry point: ${answer()}") }
EOF
cat > "$work/kotlin-consumer/Main.kt" <<'EOF'
import incremental.answer
fun main() { check(answer() == 42); println("PASS incremental Kotlin metadata consumer") }
EOF
cat > "$work/csharp-consumer/Consumer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><ProjectReference Include="../producer/Probe.ktproj" /></ItemGroup>
</Project>
EOF
cat > "$work/csharp-consumer/Program.cs" <<'EOF'
if (new incremental.Api().value() != 42) throw new System.Exception("Kotlin body lost");
System.Console.WriteLine("PASS incremental C# consumer");
EOF

if [[ "$sdk" != Microsoft.NET.Sdk || -n "$nuget_config" ]]; then
	cp "${nuget_config:?packaged SDK smoke requires an isolated NuGet config}" "$work/nuget.config"
fi
producer="$work/producer/Probe.ktproj"
kotlin_consumer="$work/kotlin-consumer/Consumer.ktproj"
csharp_consumer="$work/csharp-consumer/Consumer.csproj"
obj="$work/producer/obj/Debug/net10.0"
producer_dll="$work/producer/bin/Debug/net10.0/Probe.dll"
kotlin_dll="$work/kotlin-consumer/bin/Debug/net10.0/Consumer.dll"
csharp_dll="$work/csharp-consumer/bin/Debug/net10.0/Consumer.dll"

build() {
	local project="$1" log="$2" revision="$3"
	shift 3
	dotnet build "$project" -m:1 -v:n --nologo -p:SourceRevisionId="$revision" "$@" > "$work/$log.log" 2>&1 \
		|| { tail -40 "$work/$log.log"; return 1; }
}
assert_output() {
	local dll="$1" expected="$2" actual
	actual="$(dotnet "$dll")"
	[[ "$actual" == "$expected" ]] || { echo "Unexpected output from $dll: '$actual'"; return 1; }
}
assert_runtime() {
	assert_output "$producer_dll" "PASS incremental Kotlin entry point: 42"
	assert_output "$kotlin_dll" "PASS incremental Kotlin metadata consumer"
	assert_output "$csharp_dll" "PASS incremental C# consumer"
}
file_state() { stat -c '%y|%s' "$1"; sha256sum "$1"; }
backend_stamp="$obj/dotkt-backend.stamp"
assert_backend() { grep -q 'DotKt: lowering BIR and emitting CIL' "$work/$1.log"; }
assert_bir_unchanged() { [[ "$(file_state "$obj/bir/.stamp")" == "$bir_state" ]]; }

# Observe the POSIX launcher on builds this suite already needs. The batch
# launcher requires java.exe, so keep the original builds on that host.
build_with_java_probe() (
	local mode="$1"; shift
	if [[ ${OS:-} == Windows_NT ]]; then build "$@"; return; fi
	local base; base="$(cd "$work" && pwd)"
	local home_probe="$base/selected; java"
	if [[ -n "${JAVA_HOME:-}" ]]; then DOTKT_TEST_REAL_JAVA="$JAVA_HOME/bin/java"; else DOTKT_TEST_REAL_JAVA="$(command -v java)"; fi
	export DOTKT_TEST_REAL_JAVA DOTKT_TEST_JAVA_LOG="$base/$mode-java.log"
	: > "$DOTKT_TEST_JAVA_LOG"
	mkdir -p "$home_probe/bin"
	cat > "$home_probe/bin/java" <<'EOF'
#!/bin/sh
printf '%s\n' "$JAVA_HOME" > "$DOTKT_TEST_JAVA_LOG"
exec "$DOTKT_TEST_REAL_JAVA" "$@"
EOF
	chmod +x "$home_probe/bin/java"
	if [[ $mode == inherited ]]; then export JAVA_HOME="$home_probe" DotKtJavaHome=
	else export JAVA_HOME="$base/missing-java" DotKtJavaHome="$home_probe"; fi
	build "$@"
	[[ "$(cat "$DOTKT_TEST_JAVA_LOG")" == "$home_probe" ]]
)
build_with_java_probe inherited "$producer" initial first
assert_backend initial
grep -Fq 'Incremental probe compilation hook observed Probe.dll' "$work/initial.log"
bir_state="$(file_state "$obj/bir/.stamp")"
[[ -f "$backend_stamp" && ! -e "$obj/cir" && ! -e "$obj/dotkt-cir-outputs.txt" ]]
[[ -s "$obj/Probe.pdb" && -s "$obj/ref/Probe.dll" ]]
if grep -Eq 'dotnet .*[/\\](bir2cir|ilemit)\.dll' "$work/initial.log"; then
	echo "Default backend launched a standalone compiler"; exit 1
fi
# Populate both consumers before the revision changes so the next builds exercise
# their incremental reference and projection paths, not just a fresh import.
build_with_java_probe configured "$kotlin_consumer" initial-kotlin first
build "$csharp_consumer" initial-csharp first
assert_runtime
if [[ "$sdk" != Microsoft.NET.Sdk ]]; then
	echo "PASS incremental-emission:packaged SDK wiring, hosted output, Java and separate consumers"
	exit 0
fi

# A revision change must refresh emission, not the frontend. Compile both consumers against the refreshed
# producer: Kotlin resolves the top-level declaration from metadata; C# binds the CLR signature.
build "$producer" revision second
assert_bir_unchanged
assert_backend revision
if grep -q 'DotKt: compiling' "$work/revision.log"; then
	echo "Revision-only change reran Kotlin compilation"; exit 1
fi
build "$kotlin_consumer" revision-kotlin second
build "$csharp_consumer" revision-csharp second
assert_runtime
echo "PASS incremental-emission:revision (metadata and runtime)"

# Toggling a C#-only option must leave the same producer images for those consumers. One C# graph
# revisit proves both the producer and native consumer skip compilation with no further input changes.
dll_state="$(file_state "$obj/Probe.dll")"
bin_state="$(file_state "$producer_dll")"
ref_state="$(file_state "$obj/ref/Probe.dll")"
cs_state="$(file_state "$csharp_dll")"
assert_producer_images() {
	[[ "$(file_state "$obj/Probe.dll")" == "$dll_state" ]]
	[[ "$(file_state "$producer_dll")" == "$bin_state" ]]
	[[ "$(file_state "$obj/ref/Probe.dll")" == "$ref_state" ]]
}
assert_no_compiler() {
	if grep -Eq 'DotKt: (projecting|compiling|lowering|emitting)|/csc\.dll' "$work/$1.log"; then
		echo "$1 invoked a compiler stage"; exit 1
	fi
}
sed -i 's/<Nullable>disable<\//<Nullable>enable<\//' "$producer"
build "$producer" nullable second
assert_bir_unchanged
assert_producer_images
assert_no_compiler nullable
build "$csharp_consumer" nullable-noop second
assert_producer_images
[[ "$(file_state "$csharp_dll")" == "$cs_state" ]]
assert_no_compiler nullable-noop
grep -q 'Skipping target "DotKtIlEmit"' "$work/nullable-noop.log"
assert_runtime
echo "PASS incremental-emission:nullable (unchanged producer images, C# no-op and runtime)"

# A failed existing compilation hook must leave emission incomplete, and an unchanged retry must recover.
touch "$work/producer/fail-hook"
if build "$producer" failed-hook third > "$work/failed-hook-expected.log" 2>&1; then
	echo "Expected existing compilation hook to fail"; exit 1
fi
grep -q 'Intentional existing hook failure' "$work/failed-hook.log"
[[ -f "$obj/Probe.dll" && ! -e "$backend_stamp" ]]
rm "$work/producer/fail-hook"
build "$producer" hook-retry third
assert_backend hook-retry
assert_output "$producer_dll" "PASS incremental Kotlin entry point: 42"
assert_bir_unchanged
echo "PASS incremental-emission:failed-hook-retry"

# Each missing requested artifact invalidates the backend without recompiling Kotlin.
for missing in Probe.dll Probe.pdb refint/Probe.dll; do
	artifact="$obj/$missing"
	[[ -f "$artifact" ]]
	rm "$artifact"
	log="deleted-output-$(basename "$(dirname "$missing")")-$(basename "$missing")"
	build "$producer" "$log" third
	assert_backend "$log"
	assert_bir_unchanged
	[[ -f "$artifact" ]]
done
assert_output "$producer_dll" "PASS incremental Kotlin entry point: 42"

# Runtime-only reference changes do not alter the input to kotc or dll2klib.
build "$producer" runtime-add third "-p:TestRuntimeOnlyRef=$csharp_dll"
assert_backend runtime-add
assert_bir_unchanged
build "$producer" runtime-noop third "-p:TestRuntimeOnlyRef=$csharp_dll"
grep -q 'Skipping target "DotKtIlEmit"' "$work/runtime-noop.log"
build "$producer" runtime-remove third
assert_backend runtime-remove
assert_bir_unchanged

# target-universe owns codec switches and disabling export with otherwise unchanged inputs.
# Keep the externally located export, loss/recovery and source/clean lifecycle here.
export_dir="$work/shared exports"
mkdir -p "$export_dir"
printf '%s\n' 'Unrelated CIR' > "$export_dir/unowned.cir.json"
export_options=(-p:DotKtCirFormat=json "-p:DotKtIntermediateCirPath=$export_dir")
assert_unowned_export() { grep -Fxq 'Unrelated CIR' "$export_dir/unowned.cir.json"; }
build "$producer" export-json third "${export_options[@]}"
assert_backend export-json
assert_bir_unchanged
[[ -s "$export_dir/Probe.cir.json" ]]
assert_unowned_export
rm "$export_dir/Probe.cir.json"
build "$producer" deleted-export third "${export_options[@]}"
assert_backend deleted-export
assert_bir_unchanged
[[ -s "$export_dir/Probe.cir.json" ]]
assert_unowned_export

# Repair partial and total BIR loss from the exact frontend receipt, including a semicolon in the path.
extra="$work/producer/Extra;Case.kt"
printf '%s\n' 'package incremental' 'fun repairMarker(): String = "extra BIR survived"' > "$extra"
build "$producer" add-source third
[[ ! -e "$export_dir/Probe.cir.json" && ! -e "$obj/dotkt-cir-outputs.txt" ]]
assert_unowned_export
for loss in partial total; do
	rm "$obj/bir/Extra;Case.bir.msgpack"
	if [[ "$loss" == total ]]; then rm "$obj/bir/Probe.bir.msgpack"; fi
	build "$producer" "recover-bir-$loss" third
	grep -q 'DotKt: compiling' "$work/recover-bir-$loss.log"
	[[ -f "$obj/bir/Extra;Case.bir.msgpack" && -f "$obj/bir/Probe.bir.msgpack" ]]
	[[ "$(LC_ALL=C strings -a -el "$obj/Probe.dll" | grep -Fx 'extra BIR survived')" == 'extra BIR survived' ]]
done

# An old frontend stamp in A must not be reused with an inventory written in B.
build "$producer" bir-elsewhere third "-p:DotKtIntermediateBirPath=$work/other bir"
build "$producer" bir-return third
grep -q 'DotKt: compiling' "$work/bir-return.log"
grep -Fx "$obj/bir/Extra;Case.bir.msgpack" "$obj/dotkt-bir-outputs.txt" >/dev/null

# Remove the final Kotlin source too: the empty build must replace the old assembly.
rm "$extra"
mv "$work/producer/Probe.kt" "$work/Probe.kt.saved"
build "$producer" no-kotlin-source third "${export_options[@]}"
assert_backend no-kotlin-source
[[ ! -e "$obj/bir/Probe.bir.msgpack" && ! -e "$export_dir/Probe.cir.json" ]]
[[ -f "$obj/Probe.dll" ]]
assert_unowned_export
empty_image_strings="$(LC_ALL=C strings -a -el "$obj/Probe.dll")"
[[ "$empty_image_strings" != *'PASS incremental Kotlin entry point'* ]]
mv "$work/Probe.kt.saved" "$work/producer/Probe.kt"
dotnet clean "$producer" -v:q --nologo > "$work/clean.log" 2>&1
[[ ! -e "$obj/Probe.dll" && ! -e "$obj/bir" && ! -e "$backend_stamp" && ! -e "$obj/dotkt-cir-outputs.txt" ]]
assert_unowned_export
build_with_java_probe configured "$producer" after-clean third
assert_output "$producer_dll" "PASS incremental Kotlin entry point: 42"
echo "PASS incremental-emission:missing-artifacts, runtime-only refs, export repair, source removal and clean"
