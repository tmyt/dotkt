# Sourced by run-live.sh. These are ordinary edits inside the Grid content.
cp "$panel" inputs/base.kt
sed -e 's/listOf(1, 1)/listOf(1, 1, 1)/' \
    -e '/val right/a\        val amber = remember { mutableIntStateOf(30) }' \
    -e '/Cell(1, right/i\        key(100) { Cell(1, amber, onClick = { amber.intValue++ }) { amber.intValue } }' \
    -e '/Cell(1, right/s/Cell(1, right/Cell(2, right/' inputs/base.kt > inputs/insert.kt
sed -e '/Cell(0, left/d' \
    -e '/key(100)/s/Cell(1, amber/Cell(0, amber/' \
    -e '/Cell(2, right/s/Cell(2, right/Cell(1, right/' \
    -e '/^    }$/i\        Cell(2, left, onClick = { left.intValue++ }) { left.intValue }' \
    inputs/insert.kt > inputs/reorder.kt
sed -e '/val amber/d' -e '/key(100)/d' -e 's/listOf(1, 1, 1)/listOf(1, 1)/' \
    -e 's/Cell(1, right/Cell(0, right/' -e 's/Cell(2, left/Cell(1, left/' inputs/reorder.kt > inputs/remove.kt
sed -e 's/listOf(1, 1)/listOf(1, 1, 1)/' \
    -e '/val left/i\        val spare = remember { mutableIntStateOf(50) }' \
    -e '/Cell(1, left/s/left.intValue++/spare.intValue += 5/' \
    -e '/^    }$/i\        Cell(2, spare, onClick = { spare.intValue += 2 }) { spare.intValue }' \
    inputs/remove.kt > inputs/capture.kt
sed -e 's/listOf(1, 1, 1)/listOf(1, 1, 1, 1)/' \
    -e '/^    }$/i\        if (right.intValue % 2 == 0) {\n            val extra = remember { mutableIntStateOf(70) }\n            ConditionalLifecycle()\n            Cell(3, extra, onClick = { extra.intValue++ }) { extra.intValue }\n        }' \
    inputs/capture.kt > inputs/conditional.kt
sed 's/Lifecycle(1)/Lifecycle(2)/' inputs/conditional.kt > inputs/undo.kt
sed 's/mutableIntStateOf(50)/mutableIntStateOf()/' inputs/undo.kt > inputs/compile-error.kt
sed 's/LayoutMarker(val width: Int)/LayoutMarker(val width: Long)/' inputs/undo.kt > inputs/type-layout.kt
sed 's/spare.intValue += 5/spare.intValue += 7/' inputs/undo.kt > inputs/recovery.kt

layout_cases() {
    local generation=0 grid_rows=2 app_pid key reset
    local -A values=([outside]=42 [left]=0 [right]=10 [amber]=30 [spare]=50 [extra]=70)
    local -A ids=() seen_nodes=() seen_states=()

    layout_save() {
        local edit=$1 expect=$2
        printf 'save %s\n' "$edit" >> watch.log
        cp "inputs/$edit.kt" "${panel}.saving"
        mv -f "${panel}.saving" "$panel"
        case "$expect" in
            compile-error)
                receive '^watch: compilation failed; waiting for a new save$'
                return;;
            refuse)
                receive '^watch: restart required: .+'
                return;;
        esac
        generation=$((generation + 1))
        receive "^watch: applied generation=$generation$"
        receive '^watch: (state recreation requested:|notification=Delivered[[:space:]]*$)'
        reset=false
        if [[ "$line" == 'watch: state recreation requested:'* ]]; then
            [[ "$line" =~ ^watch:\ state\ recreation\ requested:\ Panel\.kt:[1-9][0-9]*:\ .+ ]] ||
                die "Expected only the edited Panel content boundary: $line"
            reset=true
            receive '^watch: notification=Delivered[[:space:]]*$'
            for key in left right amber spare extra; do unset 'ids[$key]'; done
            values[left]=0 values[right]=10 values[amber]=30 values[spare]=50 values[extra]=70
        fi
        if [[ "$expect" == reset && "$reset" != true ]]; then die "$edit did not report a boundary reset"; fi
        if [[ "$expect" == keep && "$reset" == true ]]; then die "$edit reset a retained boundary"; fi
        grid_rows=${3:-$grid_rows}
    }

    layout_observe() {
        local action=$1 control i=0 row node state actual placement weight pair
        local -a definitions rows
        local -A visible=()
        shift
        printf '? %s\n' "$action" >> watch.log
        printf '%s\n' "$action" >&"$writer"
        receive '^GRID '
        read -r -a definitions <<< "${line#GRID }"
        (( ${#definitions[@]} == grid_rows && $# <= grid_rows )) ||
            die "$action: expected $grid_rows Grid rows for $# visible cells, got $line"
        for weight in "${definitions[@]}"; do
            [[ "$weight" == 1 ]] || die "$action: expected Grid row weights of 1, got $line"
        done
        receive '^OBS '
        read -r -a rows <<< "${line#OBS }"
        (( ${#rows[@]} == $# + 1 )) || die "$action rendered the wrong controls: $line"
        for control in outside "$@"; do
            row=${rows[i]}
            [[ "$row" =~ ^([0-9]+):([0-9]+):([0-9]+):(-?[0-9]+)$ ]] || die "Malformed observation: $row"
            node=${BASH_REMATCH[1]} state=${BASH_REMATCH[2]} actual=${BASH_REMATCH[3]}
            placement=${BASH_REMATCH[4]}
            [[ "$placement" == "$((i - 1))" ]] || die "$action: $control expected row $((i - 1)), got $placement"
            [[ "$actual" == "${values[$control]}" ]] || die "$action: $control expected ${values[$control]}, got $row"
            pair="$node:$state"
            if [[ -n "${ids[$control]:-}" ]]; then
                [[ "${ids[$control]}" == "$pair" ]] || die "$action: retained $control changed node or state"
            else
                [[ -z "${seen_nodes[$node]:-}${seen_states[$state]:-}" ]] ||
                    die "$action: new $control reused another or retired control's identity"
                ids[$control]=$pair
                seen_nodes[$node]=1
                seen_states[$state]=1
            fi
            visible[$control]=1
            i=$((i + 1))
        done
        for control in "${!ids[@]}"; do
            if [[ -z "${visible[$control]:-}" ]]; then unset 'ids[$control]'; fi
        done
        receive "^layout pid=$app_pid$"
    }

    layout_effects() {
        local -a effects
        mapfile -t effects < <(sed -n 's/^layout effect //p' watch.log)
        [[ "${effects[*]}" == "$1" ]] || die "Expected conditional effects '$1', got '${effects[*]}'"
    }

    receive '^watch: ready pid=[0-9]+$'
    app_pid=${line##*=}
    layout_observe show left right
    values[left]=1
    layout_observe click1 left right
    values[right]=11
    layout_observe click2 left right

    layout_save insert reset 3
    layout_observe show left amber right
    values[amber]=31
    layout_observe click2 left amber right
    layout_save reorder edit
    layout_observe show amber right left
    values[right]=$((values[right] + 1))
    layout_observe click2 amber right left
    layout_save remove edit 2
    layout_observe show right left

    layout_save capture reset 3
    layout_observe show right left spare
    values[spare]=55
    layout_observe click2 right left spare
    values[right]=11
    layout_observe click1 right left spare
    values[right]=12
    layout_observe click1 right left spare

    layout_save conditional edit 4
    layout_observe show right left spare extra
    layout_effects '+1'
    values[right]=$((values[right] + 1))
    layout_observe click1 right left spare
    layout_effects '+1 -1'
    values[right]=$((values[right] + 1))
    layout_observe click1 right left spare extra
    layout_effects '+1 -1 +2'
    layout_save capture edit 3
    layout_observe show right left spare
    layout_effects '+1 -1 +2 -2'

    # Neither accepted save drives a frame. Undo adds the branch, but its
    # effect should start only once when we finally observe the final state.
    layout_save conditional edit 4
    layout_save undo keep
    layout_observe show right left spare extra
    layout_effects '+1 -1 +2 -2 +3'
    [[ "$effect" == *:2 ]] || die "The second save's effect key was not observed"

    layout_save compile-error compile-error
    layout_observe show right left spare extra
    values[right]=$((values[right] + 1))
    layout_observe click1 right left spare
    layout_effects '+1 -1 +2 -2 +3 -3'
    layout_save type-layout refuse
    values[right]=$((values[right] + 1))
    layout_observe click1 right left spare extra
    layout_effects '+1 -1 +2 -2 +3 -3 +4'
    layout_save recovery keep
    values[spare]=$((values[spare] + 7))
    layout_observe click2 right left spare extra
    layout_effects '+1 -1 +2 -2 +3 -3 +4'
}
