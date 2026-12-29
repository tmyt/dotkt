# Sourced by run-live.sh. Drive only the debugger, never the watch update agent.
debugger="$(jq -er '.DebuggerHost' <<< "$launch")"
checkpoint="$(grep -nF 'println("debug-frame:' "$fixture/Main.kt" | cut -d: -f1)"
coproc DEBUG {
    cd "$working_directory"
    exec timeout --kill-after=5s 300s env -u DOTNET_STARTUP_HOOKS -u DOTNET_MODIFIABLE_ASSEMBLIES TMPDIR=/tmp \
        dotnet "$debugger" --trace-mi "$plan" "$DOTKT_COMPOSE_NETCOREDBG" click0 show show show stop 2>"$out/debugger-mi.log"
}
pid=$DEBUG_PID
exec {reader}<&"${DEBUG[0]}" {writer}>&"${DEBUG[1]}"
trap 'kill "$pid" 2>/dev/null || :; wait "$pid" 2>/dev/null || :' EXIT
send() { printf '%s\n' "$1" >&"$writer"; }
expect() {
    local line
    while IFS= read -r -t 90 -u "$reader" line; do
        echo "$line"
        [[ "$line" == "$1"* ]] && return
        case "$line" in 'edit refused:'*|'applied '*|'stopped '*|'OBS '*|'queued:'*|'exited '*|'unchanged') break;; esac
    done
    echo "Expected $1; see $out/debugger-mi.log" >&2
    exit 1
}

at_frame="stopped breakpoint-hit $fixture/Main.kt:$checkpoint"
expect "stopped entry-point-hit"
expect 'debugger ready'
send "break $fixture/Main.kt:$checkpoint"
send continue
expect 'watch: Compose recomposer registered.'
expect "$at_frame"
send continue
expect 'queued:0'
expect 'OBS 1:2:100002'
expect "$at_frame"

# Neither a failed build nor an edit to the nested callback can enqueue
# a refresh. Recover at the same stop using the last accepted generation.
sed -i 's/100001/missingValue/' "$panel"
send apply
expect 'edit refused: CompilationError'
sed -i 's/missingValue/100001/;s/+= 1/+= 2/' "$panel"
send apply
expect 'edit refused: The changed body is not a directly authored non-suspending method.'
send continue
expect 'queued:0'
expect 'OBS 1:2:100002'
expect "$at_frame"
sed -i 's/+= 2/+= 1/' "$panel"
for generation in 1 2; do
    sed -i "s/10000$generation/10000$((generation+1))/" "$panel"
    send apply
    expect "applied generation=$generation "
    send continue
    expect 'queued:1'
    expect "OBS 1:2:10000$((generation+2))"
    expect "$at_frame"
done
send continue
expect 'exited 0'
wait "$pid"
trap - EXIT
echo 'Live Compose debugger: retained node and state, two redraws: PASS'
