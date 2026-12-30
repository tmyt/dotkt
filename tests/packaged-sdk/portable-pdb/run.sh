#!/usr/bin/env bash
# Real packaged compiler + SDK; a metadata reader checks physical PE/PDB identity and source maps.
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
feed="$(realpath "$1")"; version="$2"
mkdir "$3"
ws="$(realpath "$3")"; app="$ws/app"
mkdir "$app" "$ws/inspect"
cp "$fixture/"*.kt "$app/"
cp "$fixture/"*.cs "$fixture/"*.csproj "$ws/inspect/"
cat > "$ws/nuget.config" <<EOF
<configuration>
  <config><add key="globalPackagesFolder" value="$ws/packages" /></config>
  <packageSources><clear /><add key="local" value="$feed" /></packageSources>
</configuration>
EOF
cat > "$app/Probe.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$version">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
    <ProduceReferenceAssembly>true</ProduceReferenceAssembly>
    <DotKtCirFormat>json</DotKtCirFormat>
  </PropertyGroup>
  <Target Name="RecordPdbParityReferences" BeforeTargets="DotKtPrepareBackend" DependsOnTargets="DotKtResolveReferenceSets">
    <WriteLinesToFile File="\$(IntermediateOutputPath)pdb-compile-refs.txt"
                      Lines="@(_DotKtCompileReference->'%(FullPath)')" Overwrite="true" />
    <WriteLinesToFile File="\$(IntermediateOutputPath)pdb-runtime-refs.txt"
                      Lines="@(_DotKtRuntimeReference->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
EOF
logged() {
    local stage="$1"; shift
    if ! "$@" > "$ws/$stage.log" 2>&1; then
        tail -60 "$ws/$stage.log" >&2
        return 1
    fi
}
project="$app/Probe.ktproj"
build() {
    local stage="$1"; shift
    logged "$stage" dotnet build "$project" -c Debug --nologo \
        -p:CscToolExe=dotkt-csc-must-not-run -p:UseSharedCompilation=false "$@"
}
inspect() { dotnet "$ws/inspector/DotKt.PdbInspector.dll" "$@"; }
obj="$app/obj/Debug/net10.0"; bin="$app/bin/Debug/net10.0"
impl="$bin/Probe.dll"; pdb="$bin/Probe.pdb"
verify_symbols() {
    cmp "$pdb" "$obj/Probe.pdb"
    inspect "$impl" "$pdb" "$app/Sample.kt" "$app/Inline.kt" "$app/SourceCases.kt" "${1:---deterministic}"
    inspect "$obj/ref/Probe.dll" "${1:---deterministic}"
    [[ "$(dotnet "$impl")" == 42 ]]
}
emit_state() { stat -c '%y' "$obj/Probe.dll" "$obj/Probe.pdb" "$obj/dotkt-backend.stamp"; }
frontend_state() { stat -c '%y' "$obj/bir/.stamp"; }
emitter="$ws/packages/dotkt.toolchain/$version/tools/ilemit/ilemit.dll"
reemit() {
    local output="$1"; shift
    local options="$obj/dotkt-resolved-emit-options.json"
    local pdb_flags=() cir=()
    [[ ! -f "$obj/Probe.pdb" ]] || pdb_flags=(--portable-pdb "$output/Probe.pdb")
    mapfile -t cir < "$obj/dotkt-cir-outputs.txt"
    dotnet "$emitter" "$output" Probe \
        --compile-refs "$(paste -sd ';' "$obj/pdb-compile-refs.txt")" \
        --runtime-refs "$(paste -sd ';' "$obj/pdb-runtime-refs.txt")" \
        --target-framework-moniker '.NETCoreApp,Version=v10.0' \
        --jit-debugging "$(jq -er '.jitDebugging | select(type == "boolean") | tostring' "$obj/dotkt-emit-options.txt")" \
        --assembly-options "$options" --reference-assembly "$output/ref/Probe.dll" \
        "${pdb_flags[@]}" "${cir[@]}" "$@"
}
repeat_emission() {
    local stage="$1" stable="$2" policy="--deterministic"
    [[ "$stable" == true ]] || policy="--non-deterministic"
    local baseline="$obj" reference="$obj/refint/Probe.dll" output="$ws/$stage-cli"
    # Re-emit the exported graph with the retained CLI, in separate output
    # paths so verification cannot touch the SDK's incremental outputs.
    if [[ "${3:-sdk}" == cli ]]; then
        baseline="$ws/$stage-cli-first"
        logged "$stage-first" reemit "$baseline"
        reference="$baseline/ref/Probe.dll"
    fi
    sleep 2
    logged "$stage-repeat" reemit "$output"
    for relative in Probe.dll ref/Probe.dll; do
        local image="$output/$relative" before="$baseline/Probe.dll"
        [[ "$relative" != ref/Probe.dll ]] || before="$reference"
        if [[ "$stable" == true ]]; then cmp "$before" "$image"
        elif cmp -s "$before" "$image"; then
            echo "Non-deterministic emission reused identical $image" >&2; return 1
        fi
    done
    inspect "$output/ref/Probe.dll" "$policy"
    if [[ -f "$obj/Probe.pdb" ]]; then
        if [[ "$stable" == true ]]; then cmp "$baseline/Probe.pdb" "$output/Probe.pdb"
        elif cmp -s "$baseline/Probe.pdb" "$output/Probe.pdb"; then
            echo "Non-deterministic emission reused an identical PDB" >&2; return 1
        fi
        inspect "$output/Probe.dll" "$output/Probe.pdb" "$app/Sample.kt" "$app/Inline.kt" "$app/SourceCases.kt" "$policy"
    else
        inspect "$output/Probe.dll" "$policy"
    fi
}

build portable
logged inspect dotnet build "$ws/inspect/Inspect.csproj" --nologo -o "$ws/inspector" \
    -p:DotKtDll2KlibDirectory="$ws/packages/dotkt.toolchain/$version/tools/dll2klib"
verify_symbols
frontend="$(frontend_state)"; before="$(emit_state)"
build no-op
[[ "$before" == "$(emit_state)" ]]

# The SDK Debug PE/PDB include authored edit records and source checksums
# which bare CIR does not carry. Repeat each emitter with identical inputs.
cp "$obj/Probe.dll" "$ws/deterministic-portable-before.dll"
cp "$obj/Probe.pdb" "$ws/deterministic-portable-before.pdb"
cp "$obj/refint/Probe.dll" "$ws/deterministic-portable-before-ref.dll"
rm "$obj/dotkt-backend.stamp"
build deterministic-portable-sdk-repeat
[[ "$frontend" == "$(frontend_state)" && "$before" != "$(emit_state)" ]]
cmp "$ws/deterministic-portable-before.dll" "$obj/Probe.dll"
cmp "$ws/deterministic-portable-before.pdb" "$obj/Probe.pdb"
cmp "$ws/deterministic-portable-before-ref.dll" "$obj/refint/Probe.dll"
verify_symbols
repeat_emission deterministic-portable true cli

# Identical concatenated IL, row counts and source points can still map MethodDefs to different bodies.
# Reuse the SDK export and change only that physical input; no second frontend build is needed.
inspect --shift-body-map "$fixture/BodyMap.cir.json" "$ws/shifted-body-map.cir.json"
logged body-map-first reemit "$ws/body-map-first" "$fixture/BodyMap.cir.json"
logged body-map-second reemit "$ws/body-map-second" "$ws/shifted-body-map.cir.json"
inspect --different-pdb "$ws/body-map-first/Probe.pdb" "$ws/body-map-second/Probe.pdb"
inspect "$ws/body-map-second/Probe.dll" "$ws/body-map-second/Probe.pdb" "$app/Sample.kt" "$app/Inline.kt" "$app/SourceCases.kt" --deterministic

build disabled -p:DebugType=none
[[ ! -e "$pdb" && ! -e "$obj/Probe.pdb" ]]
inspect "$impl" --deterministic
[[ "$frontend" == "$(frontend_state)" ]]
repeat_emission deterministic-disabled true

build optimized -p:Optimize=true
verify_symbols
[[ "$frontend" == "$(frontend_state)" ]]
inspect "$obj/Probe.dll" --different-mvid "$ws/deterministic-portable-before.dll"
repeat_emission deterministic-optimized true
mv "$obj/Probe.pdb" "$ws/removed.pdb"
build recovered -p:Optimize=true
verify_symbols
[[ "$frontend" == "$(frontend_state)" ]]

logged publish dotnet publish "$project" --no-build -c Debug -p:Optimize=true -o "$ws/published"
cmp "$impl" "$ws/published/Probe.dll"
cmp "$pdb" "$ws/published/Probe.pdb"
build non-deterministic -p:Optimize=true -p:Deterministic=false
verify_symbols --non-deterministic
[[ "$frontend" == "$(frontend_state)" ]]
repeat_emission non-deterministic-portable false
build non-deterministic-disabled -p:Optimize=true -p:Deterministic=false -p:DebugType=none
[[ ! -e "$pdb" && ! -e "$obj/Probe.pdb" ]]
[[ "$frontend" == "$(frontend_state)" ]]
repeat_emission non-deterministic-disabled false
logged clean dotnet clean "$project" -c Debug -p:Optimize=true --nologo
[[ ! -e "$pdb" && ! -e "$obj/Probe.pdb" ]]
