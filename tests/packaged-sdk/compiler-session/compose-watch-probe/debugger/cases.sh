# Sourced by run-live.sh. Drive only the debugger, never the watch update agent.
debugger="$(jq -er '.DebuggerHost' <<< "$launch")"
checkpoint="$(grep -nF 'println("debug-frame:' "$fixture/Main.kt" | cut -d: -f1)"
coproc DEBUG {
    cd "$working_directory"
    exec timeout --kill-after=5s 300s env -u DOTNET_STARTUP_HOOKS -u DOTNET_MODIFIABLE_ASSEMBLIES TMPDIR=/tmp \
        dotnet "$debugger" --trace-mi "$plan" "$DOTKT_COMPOSE_NETCOREDBG" click0 show click1 show stop 2>"$out/debugger-mi.log"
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

# A failed build cannot enqueue a refresh. Recover at the same stop
# by changing an inactive renderer and appending a new stateful button.
sed -i 's/100001/missingValue/' "$panel"
send apply
expect 'edit refused: CompilationError'
sed -i -e 's/missingValue/100002/' \
    -e '/^    Counter(count)/a\    val added = remember { mutableIntStateOf(7) }\n    LabeledButton(added, onClick = { added.intValue += 100001 }) { 100 + added.intValue }' "$panel"
send apply
expect 'applied generation=1 '
send continue
expect 'queued:1'
expect 'OBS 1:2:100003 3:4:107'
expect "$at_frame"

# MI can relocate lines, not columns. A wider literal also widens the
# enclosing unchanged sequence point; this save must not reach the runtime.
sed -i 's/added.intValue += 100001/added.intValue += 1000003/' "$panel"
send apply
expect 'edit refused: An unchanged method has a non-line symbol move.'

# The appended callback is a live definition by now. Update its body
# and the separate content lambda, then invoke the retained node's handler.
sed -i -e 's/added.intValue += 1000003/added.intValue += 100003/' -e 's/100 + added.intValue/200 + added.intValue/' "$panel"
send apply
expect 'applied generation=2 '
send continue
expect 'queued:1'
expect 'OBS 1:2:100003 3:4:100210'
expect "$at_frame"
send continue
expect 'queued:0'
expect 'OBS 1:2:100003 3:4:100210'
expect "$at_frame"
send continue
expect 'exited 0'
wait "$pid"
trap - EXIT
[[ "$(grep -c '^> [0-9]\+-apply-deltas ' "$out/debugger-mi.log")" == 2 ]]
echo 'Live Compose debugger: retained node and state, appended layout and next-generation callback: PASS'
