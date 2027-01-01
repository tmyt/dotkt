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
shift 3
previous=()
for snapshot in "$@"; do previous+=("$(realpath "$snapshot")"); done
(( ${#previous[@]} != 0 )) || previous=("$current")
mkdir "$current" "$work/reader" "$work/replay" "$work/results" "$work/tmp"
cp -R "$fixture/fixture" "$work/projects"
cp "$fixture/nuget.config" "$work/"
cp "$fixture/fixture/Directory.Build.props" "$work/reader/"
for i in "${!previous[@]}"; do
    mkdir "$work/reader/$i" "$work/replay/$i"
    for kind in ref impl; do
        mkdir "$work/reader/$i/$kind"
        cp -R "$fixture/fixture/kotlin" "$work/reader/$i/$kind/"
    done
done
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

build projects/kotlin/AbiKotlinClient.ktproj
build projects/csharp/AbiClrClient.csproj
for project in producer/AbiProducer middle/AbiMiddle; do
    dotnet pack "projects/$project.ktproj" -c Release --no-build -p:PackageVersion="$version" \
        --output "$current/packages" -m:1 --disable-build-servers --nologo
done

for tfm in net8.0 net10.0; do
    echo "ABI fixture: $tfm"
    images="$current/$tfm"
    mkdir -p "$images/ref" "$images/expected"
    for owner in producer middle; do
        case "$owner" in producer) library=AbiProducer ;; middle) library=AbiMiddle ;; esac
        cp "projects/$owner/bin/Release/$tfm/$library.dll" "$images/"
        cp "projects/$owner/obj/Release/$tfm/ref/$library.dll" "$images/ref/"
    done
    kotlin="projects/kotlin/bin/Release/$tfm"
    csharp="projects/csharp/bin/Release/$tfm"
    cp "$kotlin/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json,DotKt.Stdlib.dll} "$images/"
    cp "$csharp/"{AbiClrClient.dll,AbiClrClient.runtimeconfig.json} "$images/"
    cp "$fixture/expected/"*.txt "$images/expected/"
    if (( $# != 0 )); then
        compare_output "$images" AbiKotlinClient "$images/expected/kotlin.txt" current
        compare_output "$images" AbiClrClient "$images/expected/csharp.txt" current
    fi

    for i in "${!previous[@]}"; do
        frozen="${previous[i]}/$tfm"
        echo "  snapshot $i: $frozen"
        # Compile independently from both kinds of frozen image. Copy just
        # the libraries so resolution cannot pick up the frozen stdlib.
        for kind in ref impl; do
            source="$frozen"
            [[ "$kind" != ref ]] || source="$frozen/ref"
            reader="$work/reader/$i/$kind"
            refs="$reader/inputs/$tfm"
            readrun="$reader/$tfm"
            mkdir -p "$refs" "$readrun"
            cp "$source/"{AbiProducer.dll,AbiMiddle.dll} "$refs/"
            build "$reader/kotlin/AbiKotlinClient.ktproj" -f "$tfm" -p:BaselineRefs="$refs"
            cp "$reader/kotlin/bin/Release/$tfm/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json} "$readrun/"
            cp "$images/"{AbiProducer.dll,DotKt.Stdlib.dll} "$readrun/"
            cp "$frozen/AbiMiddle.dll" "$readrun/"
            compare_output "$readrun" AbiKotlinClient "$images/expected/kotlin.txt" "reader-$kind-$i"
        done

        # Reuse the frozen clients and middle. Start a fresh process for each
        # combination so an already-loaded assembly cannot satisfy a swap.
        phases=(producer)
        [[ "$frozen" == "$images" ]] || phases=(stdlib producer)
        for phase in "${phases[@]}"; do
            replay="$work/replay/$i/$tfm/$phase"
            mkdir -p "$replay"
            cp "$frozen/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json,AbiClrClient.dll,AbiClrClient.runtimeconfig.json,AbiMiddle.dll} "$replay/"
            producer="$images"
            [[ "$phase" != stdlib ]] || producer="$frozen"
            cp "$producer/AbiProducer.dll" "$images/DotKt.Stdlib.dll" "$replay/"
            compare_output "$replay" AbiKotlinClient "$frozen/expected/kotlin.txt" "replay-$phase-$i"
            compare_output "$replay" AbiClrClient "$frozen/expected/csharp.txt" "replay-$phase-$i"
        done
    done
done
