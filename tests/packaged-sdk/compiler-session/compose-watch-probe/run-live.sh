#!/usr/bin/env bash
set -euo pipefail

if (( $# != 4 )); then
    echo "Usage: bash run-live.sh <offline NuGet.Config> <seed package cache> <new output directory> <Compose runtime version>" >&2
    exit 2
fi
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../../../.." && pwd)"
config="$(realpath -e "$1")"
seed="$(realpath -e "$2")"
out="$(realpath -m "$3")"
runtime="$4"
version="$(jq -er '."msbuild-sdks"."DotKt.Sdk.Mpp"' "$root/global.json")"
if [[ "${DOTKT_COMPOSE_LAYOUT_PROBE:-}" == 1 ]] && {
    [[ "${DOTKT_COMPOSE_CACHE_PROBE:-}" == 1 || "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 || -n "${DOTKT_COMPOSE_NETCOREDBG:-}" ]];
}; then
    echo 'Select the ordinary layout probe by itself.' >&2
    exit 2
fi
case "$out/" in
    "$here/"*|"$seed/"*) echo 'Use an output directory outside the probe source and seed cache.' >&2; exit 2;;
esac
test -d "$seed/dotkt.toolchain/$version/tools"
mkdir -- "$out"
fixture="$out/tests/packaged-sdk/compiler-session/compose-watch-probe"
watch_sources="$out/toolchain/watch"
mkdir -p -- "$fixture/driver" "$watch_sources/agent" "$out/packages" "$out/inputs" "$out/plan"
for id in dotkt.sdk dotkt.sdk.mpp dotkt.toolchain dotkt.stdlib; do
    mkdir -- "$out/packages/$id"
    cp -a --reflink=auto "$seed/$id/$version" "$out/packages/$id/"
done
cp -- "$root/global.json" "$out/"
cp -- "$here/ComposeWatchProbe.ktproj" "$fixture/"
cp -- "$here/driver/"{Driver.csproj,HostDispatcher.cs} "$fixture/driver/"
cp -- "$root/toolchain/watch/Protocol.cs" "$watch_sources/"
cp -- "$root/toolchain/watch/agent/UpdateHandlers.cs" "$watch_sources/agent/"
for input in Main.kt Panel.kt; do
    cp -- "$here/live/$input.in" "$fixture/$input"
done

export NUGET_PACKAGES="$out/packages" DOTNET_CLI_HOME="$out/dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 MSBUILDDISABLENODEREUSE=1
export RestoreConfigFile="$config" NuGetAudit=false
cd "$out"
app="$fixture/ComposeWatchProbe.ktproj"
panel="$fixture/Panel.kt"
tools="$NUGET_PACKAGES/dotkt.toolchain/$version/tools"
opts=("-p:DotKtVersion=$version" "-p:DotKtComposeRuntimeVersion=$runtime")
if [[ "${DOTKT_COMPOSE_CACHE_PROBE:-}" == 1 ]]; then
    cp -- "$here/cache/Panel.kt.in" "$panel"
elif [[ "${DOTKT_COMPOSE_LAYOUT_PROBE:-}" == 1 ]]; then
    cp -- "$here/layout/Panel.kt.in" "$panel"
    # Compile the effect helper after the edited panel to check that inserting
    # a row does not renumber its unchanged, materialized onDispose closure.
    cp -- "$here/layout/Grid.kt.in" "$fixture/Rows.kt"
elif [[ -n "${DOTKT_COMPOSE_NETCOREDBG:-}" ]]; then
    cp -- "$here/debugger/Panel.kt.in" "$panel"
elif [[ "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 ]]; then
    for input in Main.kt Panel.kt Children.kt PairCollision.kt; do
        cp -- "$here/keyed/$input.in" "$fixture/$input"
    done
    case "${DOTKT_COMPOSE_KEYED_SYNTAX:-trailing}" in
        trailing) ;;
        parenthesized) sed -i -e 's/KeyedEditRegion {/KeyedEditRegion({/' -e '/^    }$/s/$/)/' "$panel";;
        named) sed -i -e 's/KeyedEditRegion {/dotkt.compose.KeyedEditRegion(content = {/' -e '/^    }$/s/$/)/' "$panel";;
        indirect)
            cp -- "$here/keyed/IndirectPanel.kt.in" "$panel"
            panel="$fixture/IndirectRegistration.kt"
            cp -- "$here/keyed/IndirectRegistration.kt.in" "$panel";;
        *) echo 'Unknown registration syntax for the keyed Compose probe.' >&2; exit 2;;
    esac
    opts+=(-p:DotKtComposeKeyedRegions=true)
fi
dotnet restore "$app" --configfile "$config" "${opts[@]}" --disable-build-servers -m:1
plan="$out/plan/watch.json"
dotnet msbuild "$app" -getTargetResult:DotKtGetHotReloadLaunch -p:Configuration=Debug "${opts[@]}" \
    "-p:DotKtCompilationPlanPath=$plan" -m:1 -nr:false -nologo -v:q > launch.json
launch="$(jq -er --arg plan "$plan" '.TargetResults.DotKtGetHotReloadLaunch.Items | select(length == 1) | .[0] |
    select(.Identity == $plan and .TargetFramework == "net10.0" and .SupportsDebuggerEdits == "true"
        and (.DebuggerEditUnsupportedReason // "") == "")' launch.json)"
host="$(jq -er '.Host' <<< "$launch")"
agent="$(jq -er '.UpdateAgent' <<< "$launch")"
working_directory="$(jq -er '.WorkingDirectory' <<< "$launch")"
test -f "$host"
test -f "$agent"
test -f "$(jq -er '.DebuggerHost' <<< "$launch")"
test -d "$working_directory"
adapter="$NUGET_PACKAGES/dotktx.androidx.compose.runtime/${runtime,,}/tools/hotreload/DotKtX.Compose.HotReload.dll"
jq -e --arg hook "$adapter" '.Adapter.StartupHook == $hook and .Adapter.Boundary and .Adapter.DebuggerNotifications
    and .InputFiles[$hook] and .CompilerPlugins == [.Adapter.CompilerPlugin]' "$plan" >/dev/null
test -f "$adapter"
test ! -e "$out/plan/run/DotKtX.Compose.HotReload.dll"
test ! -e "$out/plan/run/ComposeWatchProbe.dll"

if [[ "${DOTKT_COMPOSE_CACHE_PROBE:-}" == 1 ]]; then
    dotnet build "$here/../Probe.csproj" -c Release --artifacts-path "$out/cache-build" -o "$out/cache-host" \
        "-p:DotKtCompilerServicePath=$tools/hosting/DotKt.Service.dll" -m:1 -nr:false -v:q
    runtime_list="$(jq -er '.Backend.RuntimeReferences[]' "$plan")"
    mapfile -t runtime_references <<< "$runtime_list"
    DOTNET_MODIFIABLE_ASSEMBLIES=debug dotnet "$out/cache-host/Probe.dll" --callback-cache "$plan" "$panel" "${runtime_references[@]}"
    exit 0
fi

if [[ -n "${DOTKT_COMPOSE_NETCOREDBG:-}" ]]; then
    source "$here/debugger/cases.sh"
    exit 0
fi

if [[ "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 ]]; then
    source "$here/keyed/cases.sh"
elif [[ "${DOTKT_COMPOSE_LAYOUT_PROBE:-}" == 1 ]]; then
    source "$here/layout/cases.sh"
else
sed 's/onClick = rightClick/onClick = { right.intValue += 3 }/' "$panel" > inputs/terminal.kt
sed '/^    Button(right, /c\    val extra = remember { mutableIntStateOf(7) }\n    Button(extra, onClick = { extra.intValue++ })' \
    inputs/terminal.kt > inputs/local.kt
sed 's/onClick = leftClick/onClick = { left.intValue += 9 }/' inputs/terminal.kt > inputs/sibling.kt
sed '/^}$/i\    val added = remember { mutableIntStateOf(7) }\n    LabeledButton(added, onClick = { added.intValue++ }) { 100 + added.intValue }' \
    inputs/terminal.kt > inputs/append.kt
sed -e 's/added.intValue++/added.intValue += 3/' -e 's/100 + added.intValue/200 + added.intValue/' \
    -e '/^}$/i\    if (left.intValue > 0) {\n        val extra = remember { mutableIntStateOf(20) }\n        Button(extra, onClick = { extra.intValue++ })\n    } else {\n        Button(left, onClick = { left.intValue-- })\n    }' \
    inputs/append.kt > inputs/composite.kt
sed -e 's/added.intValue += 3/added.intValue += 300/' \
    -e '/^}$/i\    Button(count = right, onClick = { right.intValue *= 2 })' \
    inputs/composite.kt > inputs/shifted-group.kt
sed 's/200 + added.intValue/200 + added.intValue + 1/' inputs/composite.kt > inputs/content-syntax.kt
sed -e '/^    val left =/i\    val earlier = remember { mutableIntStateOf(42) }' \
    -e '/^}$/i\    RenderButton(earlier, leftClick, earlier.intValue)' inputs/terminal.kt > inputs/insert.kt
sed 's/Lifecycle(1)/Lifecycle(2)/' inputs/insert.kt > inputs/effect.kt
fi

# The real watch process inherits the probe's stdin. Keep the PID and
# descriptors of just this invocation; its app exits on the "stop" command.
watch_timeout=240
if [[ "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 ]]; then watch_timeout=480; fi
coproc WATCH {
    cd "$working_directory"
    exec timeout --kill-after=5s "${watch_timeout}s" env -u DOTNET_STARTUP_HOOKS -u DOTNET_MODIFIABLE_ASSEMBLIES TMPDIR=/tmp \
        DOTKT_WATCH_VERBOSE=1 dotnet exec "$host" --sdk "$plan" "$agent" 2>&1
}
pid=$WATCH_PID
exec {reader}<&"${WATCH[0]}" {writer}>&"${WATCH[1]}"
trap 'kill "$pid" 2>/dev/null || :; wait "$pid" 2>/dev/null || :' EXIT
die() { echo "$*; see $out/watch.log" >&2; exit 1; }

registrations=0
effect=
expected_hosts=2
if [[ "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 ]]; then expected_hosts=1; fi
receive() {
    local expected=$1 deadline=$((SECONDS + 90))
    while (( SECONDS < deadline )) && IFS= read -r -t "$((deadline - SECONDS))" -u "$reader" line; do
        printf '%s\n' "$line" >> watch.log
        # The child can attach before or after the watch host reports ready.
        case "$line" in
            'watch: Compose recomposer registered.')
                registrations=$((registrations + 1))
                continue;;
            'effect started:'*) effect=${line#*:}; continue;;
            'OBS '*)
                (( registrations == expected_hosts )) || die "Unexpected number of registered recomposers";;
        esac
        if [[ "$line" =~ $expected ]]; then return; fi
        case "$line" in 'watch: '*|'OBS '*) die "Expected $expected, got $line";; esac
    done
    die "Timed out or watch exited waiting for $expected"
}

if [[ "${DOTKT_COMPOSE_KEYED_PROBE:-}" == 1 ]]; then
    keyed_cases
    printf 'stop\n' >&"$writer"
    wait "$pid"
    trap - EXIT
    echo "Live Compose keyed regions: insertion, removal, movement, undo and refusals passed ($out/watch.log)"
    exit
fi

if [[ "${DOTKT_COMPOSE_LAYOUT_PROBE:-}" == 1 ]]; then
    layout_cases
    printf 'stop\n' >&"$writer"
    wait "$pid"
    trap - EXIT
    echo "Live Compose ordinary layout: insertion, movement, removal, captures, effects and recovery passed ($out/watch.log)"
    exit
fi

generation=0
save() {
    printf 'save %s\n' "$1" >> watch.log
    cp -- "inputs/$1.kt" "${panel}.saving"
    mv -f -- "${panel}.saving" "$panel"
    generation=$((generation + 1))
    receive "^watch: applied generation=$generation$"
    if [[ "${2:-}" == reset ]]; then
        receive '^watch: state recreation requested: Panel\.kt:[1-9][0-9]*: .+'
        prior_state=${original_states[0]:-${prior_state:-}}
        first_node=
        original_states=()
    fi
    receive '^watch: notification=Delivered[[:space:]]*$'
}

declare -a original_states=() observed_states=()
first_node=
local_replacement=false
observe() {
    local action=$1 i=0 value node state
    local -a snapshot
    shift
    printf '%s\n' "$action" >&"$writer"
    receive '^OBS '
    read -r -a snapshot <<< "${line#OBS }"
    (( ${#snapshot[@]} == $# )) || die "$action rendered the wrong number of buttons: $line"
    observed_states=()
    for value; do
        [[ "${snapshot[i]}" =~ ^([0-9]+):([0-9]+):([0-9]+)$ ]] || die "Malformed observation: $line"
        node=${BASH_REMATCH[1]} state=${BASH_REMATCH[2]}
        [[ "${BASH_REMATCH[3]}" == "$value" ]] || die "$action expected $* but got $line"
        observed_states[i]=$state
        if (( i < 2 )); then
            original_states[i]=${original_states[i]:-$state}
            if [[ "$i" == 1 && "$local_replacement" == true ]]; then
                [[ "$state" != "${original_states[i]}" ]] || die "The replacement reused the old right state"
            else
                [[ "$state" == "${original_states[i]}" ]] || die "Remembered state $i was replaced"
            fi
        fi
        if (( i == 0 )); then
            first_node=${first_node:-$node}
            [[ "$node" == "$first_node" ]] || die "Unedited sibling node was replaced"
        fi
        i=$((i + 1))
    done
}

receive '^watch: ready pid=[0-9]+$'
observe show 0 10
observe click1 0 11
save terminal
observe show 0 11
observe click1 0 14
save local
local_replacement=true
observe show 0 7
replacement_state=${observed_states[1]}
observe click1 0 8
[[ "${observed_states[1]}" == "$replacement_state" ]] || die "The local state was recreated on click"
save terminal
local_replacement=false
observe show 0 14
save sibling reset
observe show 0 10
[[ "${observed_states[0]}" != "$prior_state" ]] || die "Sibling reset did not recreate its state"
observe click0 9 10
save terminal reset
observe show 0 10
observe click1 0 13
# The UI does not pump its queue until "show". The old state must not
# move into the new slot, and only the final effect is started.
before=${effect%:*}
save insert reset
save effect
observe show 0 10 42
[[ "$effect" == "$((before + 1)):2" ]] || die "Expected one disposal and a fresh effect"
save insert
observe show 0 10 42
[[ "$effect" == "$((before + 2)):1" ]] || die "Effect key did not change"
save terminal reset
observe show 0 10
[[ "$effect" == "$((before + 3)):1" ]] || die "Undo did not start a fresh effect"

observe click1 0 13
observe click0 1 13
save append
observe show 1 13 107
added_state=${observed_states[2]}
observe click2 1 13 108
[[ "${observed_states[2]}" == "$added_state" ]] || die "The appended state was recreated on click"

save composite
observe show 1 13 208 20
extra_state=${observed_states[3]}
observe click2 1 13 211 20
observe click3 1 13 211 21
[[ "${observed_states[2]}" == "$added_state" && "${observed_states[3]}" == "$extra_state" ]] ||
    die "The composite edit did not preserve the remembered states"
save append
observe show 1 13 111
[[ "${observed_states[2]}" == "$added_state" ]] || die "Undo replaced the retained state"
old_content_states=("${observed_states[@]}")
save content-syntax reset
observe show 0 10 208 0
for old_state in "${old_content_states[@]}"; do
    for state in "${observed_states[@]}"; do
        [[ "$state" != "$old_state" ]] || die "Recreated content reused a retired state"
    done
done
[[ "${observed_states[3]}" == "${observed_states[0]}" ]] || die "The else branch did not use the new left state"
content_state=${observed_states[2]}
observe click2 0 10 211 0
[[ "${observed_states[2]}" == "$content_state" ]] || die "Clicking recreated content replaced its state"
observe click0 1 10 211 20
[[ "${observed_states[3]}" != "$extra_state" ]] || die "The conditional branch reused a retired state"
save append reset
observe show 0 10 107
[[ "${observed_states[2]}" != "$content_state" ]] || die "Undo reused the replaced content state"

# Append the conditional and then displace its groups before giving the
# recomposer a frame. Only the final layout should establish live state.
save composite
save shifted-group reset
observe show 0 10 207 0 10
[[ "${observed_states[0]}" != "$prior_state" ]] || die "A displaced group reused an occupied slot"
observe click2 0 10 507 0 10

printf 'stop\n' >&"$writer"
wait "$pid"
trap - EXIT
echo "Live Compose watch: terminal and composite edits, scoped content recreation and remembered-state undo passed ($out/watch.log)"
