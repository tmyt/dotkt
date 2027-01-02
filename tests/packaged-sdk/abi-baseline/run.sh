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
mkdir "$current" "$work/reader" "$work/replay" "$work/results" "$work/tmp" "$work/runtime-feed"
mkdir "$DOTKT_ABI_BASELINE_FIXTURE_FEED"
cp "$DOTKT_ABI_BASELINE_FEED/DotKt.Stdlib.$version.nupkg" "$work/runtime-feed/"
cp -R "$fixture/fixture" "$work/projects"
cp "$fixture/nuget.config" "$work/"
cp "$fixture/fixture/Directory.Build.props" "$work/reader/"
# Keep only source in the snapshot; use the current SDK project and targets.
cp "$fixture/fixture/kotlin/Client.kt" "$current/"
cp "$fixture/fixture/csharp/Program.cs" "$current/"
cp "$fixture/fixture/dispatch/Driver.kt" "$current/"
jq -n --arg version "$version" '{"msbuild-sdks":{"DotKt.Sdk":$version}}' > "$work/global.json"

export DOTNET_CLI_HOME="$work/dotnet" NUGET_PACKAGES="$work/packages" TMPDIR="$work/tmp"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
# Run each app on its target major/minor even if the caller allows major roll-forward.
export DOTNET_ROLL_FORWARD=LatestPatch
cd "$work"

build() {
    local project="$1"; shift
    dotnet build "$project" -c Release -p:PackageVersion="${fixture_version:-$version}" -m:1 --disable-build-servers --nologo "$@"
}

compare_output() {
    local directory="$1" app="$2" expected="$3" phase="$4"
    shift 4
    local output="$work/results/$tfm-$phase-$app.txt"
    dotnet "$directory/$app.dll" "$@" > "$output"
    diff -u "$expected" "$output"
}

replay_clients() {
    local replay="$1" frozen="$2" producer="$3" middle="$4" stdlib="$5" phase="$6"
    local config="${7:-$frozen}"
    mkdir "$replay"
    cp "$frozen/"{AbiKotlinClient.dll,AbiClrClient.dll} \
        "$config/"{AbiKotlinClient.runtimeconfig.json,AbiClrClient.runtimeconfig.json} \
        "$producer/AbiProducer.dll" "$middle/AbiMiddle.dll" "$stdlib/DotKt.Stdlib.dll" "$replay/"
    compare_output "$replay" AbiKotlinClient "$frozen/expected/kotlin.txt" "$phase"
    compare_output "$replay" AbiClrClient "$frozen/expected/csharp.txt" "$phase"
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

check_package_closure() {
    local project="$1" assets="${2:-projects}/$1/obj/project.assets.json"
    if ! jq -e --arg tfm "$tfm" --arg project "$project" \
        --arg libraries "${fixture_version:-$version}" --arg stdlib "$version" --arg preview "${3:-}" '
        def has_dll($id; $compile_dir):
            .type == "package"
            and ((.compile // {}) | has($compile_dir + "/" + $tfm + "/" + $id + ".dll"))
            and ((.runtime // {}) | has("lib/" + $tfm + "/" + $id + ".dll"));
        (.targets[$tfm] | with_entries(.key |= ascii_downcase)) as $graph
        | def package($id; $version): $graph[($id + "/" + $version) | ascii_downcase];
        .project.frameworks[$tfm].dependencies as $direct
        | ($direct | has("AbiMiddle") and (has("AbiProducer") | not))
          and (package("AbiMiddle"; $libraries).dependencies | has("AbiProducer"))
          # Check the dependency range NuGet imported from each package,
          # not just the runtime version selected for this application.
          and all("AbiProducer", "AbiMiddle"; . as $id | package($id; $libraries)
              | has_dll($id; "ref") and .dependencies["DotKt.Stdlib"] == $libraries)
          and (package("DotKt.Stdlib"; $stdlib) | has_dll("DotKt.Stdlib"; "lib"))
          and (if $project == "csharp" then
              (($direct | has("DotKt.Stdlib")) == ($preview != ""))
              and (any($graph | keys[]; split("/")[0] | test("^dotkt\\.(toolchain|sdk)(\\.|$)")) | not)
          else package("DotKt.Toolchain"; $stdlib).type == "package" end)
    ' "$assets" >/dev/null; then
        echo "Unexpected ABI package closure for $project ($tfm): $assets" >&2
        return 1
    fi
}

restore_frozen_packages() (
    local i="$1" snapshot="${previous[$1]}" mixed="$work/mixed/$1" tfm client app extension bin dll
    local manifest_targets="" preview_stdlib=""
    local -a targets=() build_args=("-p:WarningsAsErrors=NU1608") middle=("$snapshot"/packages/AbiMiddle.*.nupkg)
    if [[ -f "$snapshot/manifest.json" ]]; then
        manifest_targets="$(jq -er '.targets[]' "$snapshot/manifest.json")"
    fi
    for tfm in net8.0 net10.0; do
        [[ -d "$snapshot/$tfm" ]] || continue
        [[ -z "$manifest_targets" ]] || grep -Fxq "$tfm" <<< "$manifest_targets" || continue
        targets+=("$tfm")
    done
    (( ${#targets[@]} > 0 )) || return 0
    if (( ${#middle[@]} != 1 )) || [[ ! -f "${middle[0]}" ]]; then
        echo "Expected one frozen AbiMiddle package in $snapshot/packages" >&2
        return 1
    fi
    local fixture_version="${middle[0]##*/}"
    fixture_version="${fixture_version#AbiMiddle.}"
    fixture_version="${fixture_version%.nupkg}"
    mkdir -p "$mixed/"{feed,packages,kotlin,csharp}
    cp "${middle[0]}" "$snapshot/packages/AbiProducer.$fixture_version.nupkg" "$mixed/feed/"
    export DOTKT_ABI_BASELINE_FIXTURE_FEED="$mixed/feed" NUGET_PACKAGES="$mixed/packages"
    cp "$fixture/fixture/Directory.Build.props" "$mixed/"
    cp "$fixture/fixture/kotlin/AbiKotlinClient.ktproj" "$snapshot/Client.kt" "$mixed/kotlin/"
    cp "$fixture/fixture/csharp/AbiClrClient.csproj" "$snapshot/Program.cs" "$mixed/csharp/"
    if (( ${#targets[@]} == 1 )); then build_args+=("-p:TargetFrameworks=${targets[0]}"); fi
    # Only opt in for mixed preview runs: frozen stable dependency ranges
    # do not admit a prerelease runtime unless this consumer requests it.
    if [[ "$version" == *-* ]]; then preview_stdlib="$version"; fi
    echo "ABI mixed restore: $snapshot (libraries $fixture_version, stdlib $version)"
    for client in kotlin csharp; do
        case "$client" in
            kotlin) app=AbiKotlinClient; extension=ktproj ;;
            csharp) app=AbiClrClient; extension=csproj ;;
        esac
        if [[ "$client" == csharp && -n "$preview_stdlib" ]]; then
            build_args+=("-p:AbiMixedPreviewStdlibVersion=$preview_stdlib")
        fi
        build "$mixed/$client/$app.$extension" "${build_args[@]}"
        for tfm in "${targets[@]}"; do
            check_package_closure "$client" "$mixed" "$preview_stdlib"
            bin="$mixed/$client/bin/Release/$tfm"
            cmp "$current/$tfm/DotKt.Stdlib.dll" "$bin/DotKt.Stdlib.dll"
            for dll in AbiProducer.dll AbiMiddle.dll; do
                cmp "$snapshot/$tfm/$dll" "$bin/$dll"
            done
            compare_output "$bin" "$app" "$snapshot/$tfm/expected/$client.txt" "mixed-$i"
        done
    done
)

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
        mkdir -p "$work/replay/$i/$tfm"
        for phase in "${phases[@]}"; do
            replay="$work/replay/$i/$tfm/$phase"
            producer="$images"
            [[ "$phase" != stdlib ]] || producer="$frozen"
            middle="$frozen"
            [[ "$phase" != middle ]] || middle="$images"
            replay_clients "$replay" "$frozen" "$producer" "$middle" "$images" "replay-$phase-$i"
            if [[ "$phase" == middle ]]; then
                # Recompile this cohort's calls against the candidate A/B
                # packages and the original, byte-for-byte C# implementer.
                # Newer cohorts can add calls without rewriting old expectations.
                dispatch="$work/reader/$i/dispatch/$tfm"
                mkdir -p "$dispatch"
                cp "$fixture/fixture/dispatch/AbiDispatchDriver.ktproj" "${previous[i]}/Driver.kt" "$dispatch/"
                build "$dispatch/AbiDispatchDriver.ktproj" -f "$tfm" -p:FrozenClrClient="$frozen/AbiClrClient.dll"
                driver="$dispatch/bin/Release/$tfm"
                for input in "$images/"{AbiProducer.dll,AbiMiddle.dll,DotKt.Stdlib.dll} "$frozen/AbiClrClient.dll"; do
                    cmp "$input" "$replay/${input##*/}"
                done
                cp "$driver/"{AbiDispatchDriver.dll,AbiDispatchDriver.runtimeconfig.json} "$replay/"
                compare_output "$replay" AbiDispatchDriver "$frozen/expected/dispatch.txt" "replay-$phase-$i"
            fi
        done
    done
done

# Each frozen middle selected A1's declarations. Build A2 once and
# compile the frozen clients with its reference image, retaining B.
tfm=net10.0
control="$work/reader/selected-targets"
images="$current/$tfm"
mkdir -p "$control/producer"
cp projects/producer/{AbiProducer.ktproj,*.kt} "$control/producer/"
cp projects/replacement/ReplayTargets.kt "$control/producer/"
build "$control/producer/AbiProducer.ktproj" -f "$tfm"
for i in "${!previous[@]}"; do
    frozen="${previous[i]}/$tfm"
    [[ -d "$frozen" ]] || continue
    reader="$control/$i"
    mkdir -p "$reader/"{kotlin,refs,run}
    cp "$control/producer/obj/Release/$tfm/ref/AbiProducer.dll" "$frozen/ref/AbiMiddle.dll" "$images/DotKt.Stdlib.dll" "$reader/refs/"
    cp projects/kotlin/AbiKotlinClient.ktproj "${previous[i]}/Client.kt" "$reader/kotlin/"
    build "$reader/kotlin/AbiKotlinClient.ktproj" -f "$tfm" -p:BaselineRefs="$reader/refs"
    cp "$reader/kotlin/bin/Release/$tfm/"{AbiKotlinClient.dll,AbiKotlinClient.runtimeconfig.json} "$reader/run/"
    cp "$control/producer/bin/Release/$tfm/AbiProducer.dll" "$frozen/AbiMiddle.dll" "$images/DotKt.Stdlib.dll" "$reader/run/"
    compare_output "$reader/run" AbiKotlinClient "$frozen/expected/kotlin.txt" "reader-selected-targets-$i" --selected-replacement
done

# Use the exact net8.0 client binaries on the .NET 10 runner, first retaining
# both net8.0 libraries and then substituting one library at a time.
# Run this for the candidate's own cohort as well as every pinned net8.0 cohort.
tfm=net8.0
higher="$current/net10.0"
for i in "${!previous[@]}"; do
    frozen="${previous[i]}/$tfm"
    [[ -d "$frozen" ]] || continue
    cross="$work/replay/$i/${tfm}-to-net10.0"
    mkdir -p "$cross"
    echo "ABI replay: $frozen on net10.0 (stdlib, producer, middle)"
    replay_clients "$cross/stdlib" "$frozen" "$frozen" "$frozen" "$higher" "replay-net10.0-stdlib-$i" "$higher"
    replay_clients "$cross/producer" "$frozen" "$higher" "$frozen" "$higher" "replay-net10.0-producer-$i" "$higher"
    replay_clients "$cross/libraries" "$frozen" "$higher" "$higher" "$higher" "replay-net10.0-libraries-$i" "$higher"
done

for i in "${!previous[@]}"; do
    (( i > 0 )) || continue
    restore_frozen_packages "$i"
done
