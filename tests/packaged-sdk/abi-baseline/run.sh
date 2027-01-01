#!/usr/bin/env bash
# Build one candidate and exercise its reader and runtime against a snapshot.
set -euo pipefail
if (( $# < 3 )); then
    echo "usage: $0 FEED VERSION WORK [PREVIOUS_DIR ...]" >&2
    exit 2
fi

fixture="$(cd "$(dirname "$0")" && pwd)"
export DOTKT_ABI_BASELINE_FEED="$(realpath "$1")"
version="$2"
mkdir -p "$3"
work="$(realpath "$3")"
current="$work/current"
export DOTKT_ABI_BASELINE_FIXTURE_FEED="$current/packages"
shift 3
previous=("$current")
for snapshot in "$@"; do previous+=("$(realpath "$snapshot")"); done
mkdir "$current" "$work/reader" "$work/replay" "$work/results" "$work/tmp"
mkdir "$DOTKT_ABI_BASELINE_FIXTURE_FEED"
cp -R "$fixture/fixture" "$work/projects"
cp "$fixture/nuget.config" "$work/"
cp "$fixture/fixture/Directory.Build.props" "$work/reader/"
# Keep only source in the snapshot; use the current SDK project and targets.
cp "$fixture/fixture/kotlin/Client.kt" "$current/"
jq -n --arg version "$version" '{"msbuild-sdks":{"DotKt.Sdk":$version}}' > "$work/global.json"

export DOTNET_CLI_HOME="$work/dotnet" NUGET_PACKAGES="$work/packages" TMPDIR="$work/tmp"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
cd "$work"

build() {
    local project="$1"; shift
    dotnet build "$project" -c Release -p:PackageVersion="$version" -m:1 --disable-build-servers --nologo "$@"
}

compare_output() {
    local directory="$1" app="$2" expected="$3" phase="$4"
    local output="$work/results/$tfm-$phase-$app.txt"
    dotnet "$directory/$app.dll" > "$output"
    diff -u "$expected" "$output"
}

# Build the two libraries once through the middle's project reference; clients
# consume only the resulting packages, not this source graph.
build projects/middle/AbiMiddle.ktproj
for project in producer/AbiProducer middle/AbiMiddle; do
    dotnet pack "projects/$project.ktproj" -c Release --no-build -p:PackageVersion="$version" \
        --output "$DOTKT_ABI_BASELINE_FIXTURE_FEED" -m:1 --disable-build-servers --nologo
done
build projects/kotlin/AbiKotlinClient.ktproj
build projects/csharp/AbiClrClient.csproj
build projects/dispatch/AbiDispatchDriver.ktproj

check_package_closure() {
    local project="$1" assets="projects/$1/obj/project.assets.json"
    if ! jq -e --arg tfm "$tfm" --arg project "$project" '
        def has_dll($id; $compile_dir):
            .type == "package"
            and ((.compile // {}) | has($compile_dir + "/" + $tfm + "/" + $id + ".dll"))
            and ((.runtime // {}) | has("lib/" + $tfm + "/" + $id + ".dll"));
        (.targets[$tfm] | with_entries(.key |= split("/")[0])) as $graph
        | .project.frameworks[$tfm].dependencies as $direct
        | ($direct | has("AbiMiddle") and (has("AbiProducer") | not))
          and ($graph.AbiMiddle.dependencies | has("AbiProducer"))
          and all("AbiProducer", "AbiMiddle"; . as $id | $graph[$id] | has_dll($id; "ref"))
          and ($graph["DotKt.Stdlib"] | has_dll("DotKt.Stdlib"; "lib"))
          and (if $project == "csharp" then
              ($direct | has("DotKt.Stdlib") | not)
              and (any($graph | keys[]; test("^DotKt\\.(Toolchain|Sdk)(\\.|$)"; "i")) | not)
          else true end)
    ' "$assets" >/dev/null; then
        echo "Unexpected ABI package closure for $project ($tfm): $assets" >&2
        return 1
    fi
}

for tfm in net8.0 net10.0; do
    echo "ABI fixture: $tfm"
    check_package_closure kotlin
    check_package_closure csharp
    images="$current/$tfm"
    mkdir -p "$images/ref" "$images/expected"
    for owner in producer middle; do
        case "$owner" in producer) library=AbiProducer ;; middle) library=AbiMiddle ;; esac
        cp "projects/$owner/bin/Release/$tfm/$library.dll" "$images/"
        cp "projects/$owner/obj/Release/$tfm/ref/$library.dll" "$images/ref/"
    done
    kotlin="projects/kotlin/bin/Release/$tfm"
    csharp="projects/csharp/bin/Release/$tfm"
    driver="projects/dispatch/bin/Release/$tfm"
    cp "$kotlin/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json,DotKt.Stdlib.dll} "$images/"
    cp "$csharp/"{AbiClrClient.dll,AbiClrClient.runtimeconfig.json} "$images/"
    cp "$fixture/expected/"*.txt "$images/expected/"
    # The packaged builds must deploy the same images that the replay supplies.
    for client in "$kotlin" "$csharp"; do
        for dll in AbiProducer.dll AbiMiddle.dll DotKt.Stdlib.dll; do
            cmp "$images/$dll" "$client/$dll"
        done
    done

    for i in "${!previous[@]}"; do
        # A newly supported target has no obligations in an earlier cohort.
        if (( i > 0 )) && [[ -f "${previous[i]}/manifest.json" ]]; then
            targets="$(jq -er '.targets[]' "${previous[i]}/manifest.json")"
            grep -Fxq "$tfm" <<< "$targets" || continue
        fi
        frozen="${previous[i]}/$tfm"
        echo "  snapshot $i: $frozen"
        # First admit the producer and middle as originally shipped. Then
        # swap only the producer at compile time: links carried by the
        # frozen middle must survive renumbering before it can be spliced.
        producers=("$frozen")
        [[ "$frozen" == "$images" ]] || producers+=("$images")
        for j in "${!producers[@]}"; do
            for kind in ref impl; do
                suffix=""
                [[ "$kind" != ref ]] || suffix="/ref"
                reader="$work/reader/$i/$j/$kind"
                refs="$reader/inputs/$tfm"
                readrun="$reader/$tfm"
                mkdir -p "$refs" "$readrun" "$reader/kotlin"
                cp "$fixture/fixture/kotlin/AbiKotlinClient.ktproj" "${previous[i]}/Client.kt" "$reader/kotlin/"
                cp "${producers[j]}$suffix/AbiProducer.dll" "$frozen$suffix/AbiMiddle.dll" "$refs/"
                build "$reader/kotlin/AbiKotlinClient.ktproj" -f "$tfm" -p:BaselineRefs="$refs"
                cp "$reader/kotlin/bin/Release/$tfm/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json} "$readrun/"
                cp "$images/"{AbiProducer.dll,DotKt.Stdlib.dll} "$frozen/AbiMiddle.dll" "$readrun/"
                compare_output "$readrun" AbiKotlinClient "$frozen/expected/kotlin.txt" "reader-$kind-$i-$j"
            done
        done

        # Keep the clients frozen while replacing stdlib, then the producer,
        # then the middle. Every invocation gets a separate process.
        phases=(middle)
        [[ "$frozen" == "$images" ]] || phases=(stdlib producer middle)
        for phase in "${phases[@]}"; do
            replay="$work/replay/$i/$tfm/$phase"
            mkdir -p "$replay"
            cp "$frozen/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json,AbiClrClient.dll,AbiClrClient.runtimeconfig.json} "$replay/"
            producer="$images"
            [[ "$phase" != stdlib ]] || producer="$frozen"
            middle="$frozen"
            [[ "$phase" != middle ]] || middle="$images"
            cp "$producer/AbiProducer.dll" "$middle/AbiMiddle.dll" "$images/DotKt.Stdlib.dll" "$replay/"
            compare_output "$replay" AbiKotlinClient "$frozen/expected/kotlin.txt" "replay-$phase-$i"
            compare_output "$replay" AbiClrClient "$frozen/expected/csharp.txt" "replay-$phase-$i"
            if [[ "$phase" == middle ]]; then
                # Compile against the current public C# classes, but execute
                # the candidate Kotlin calls on the exact frozen implementer.
                for input in "$images/"{AbiProducer.dll,AbiMiddle.dll,DotKt.Stdlib.dll} "$frozen/AbiClrClient.dll"; do
                    cmp "$input" "$replay/${input##*/}"
                done
                cp "$driver/"{AbiDispatchDriver.dll,AbiDispatchDriver.runtimeconfig.json} "$replay/"
                compare_output "$replay" AbiDispatchDriver "$frozen/expected/dispatch.txt" "replay-$phase-$i"
            fi
        done
    done
done
