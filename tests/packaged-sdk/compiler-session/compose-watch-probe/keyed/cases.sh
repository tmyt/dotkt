# Sourced by run-live.sh after SDK preparation, before starting watch.
template="${adapter%/*}/KeyedEditRegion.kt.in"
source="$(jq -er --arg obj "$fixture/obj/" --arg template "$template" '
    select(.Adapter.OrderedEdits and (.InputFiles | has($template))) |
    . as $plan | .Sources[] | select(startswith($obj) and endswith("/dotkt-compose/KeyedEditRegion.kt")) |
    . as $source | select($plan.Adapter.OrderedEdits.Source == $source and $plan.InputFiles[$source])' "$plan")"
cmp "$template" "$source"
cp "$panel" inputs/base.kt
sed '/item("b"/i\        item("x", Third)' inputs/base.kt > inputs/insert.kt
sed '/item("a"/d; /item("b"/a\        item("a", First)' inputs/insert.kt > inputs/reorder.kt
sed '/item("x"/d' inputs/reorder.kt > inputs/remove.kt
sed '/item("a"/i\        item("x", Alternate)' inputs/remove.kt > inputs/retired.kt
sed 's/item("a", First)/item("a", Alternate)/' inputs/base.kt > inputs/rebind.kt
sed 's/item("b", Second)/item("a", Second)/' inputs/base.kt > inputs/duplicate.kt
sed 's/item("a", First)/item("z", First)/' inputs/base.kt > inputs/rekey.kt
sed 's/KeyedEditRegion {/if (System.Environment.ProcessorCount > 0) KeyedEditRegion {/' \
    inputs/base.kt > inputs/move.kt
sed 's/item("a", First)/item("a", captured)/' inputs/base.kt > inputs/capture.kt
sed '/Counter("left"/a\    Counter("other", 3)' inputs/base.kt > inputs/unkeyed.kt

keyed_cases() {
    local generation=0 event expected value row label ids rendered pair effect_list
    local -a observations
    local -A identities=()
    keyed_save() {
        printf 'save %s\n' "$1" >> watch.log
        cp "inputs/$1.kt" "${panel}.saving"
        mv -f "${panel}.saving" "$panel"
        case "$2" in
            apply)
                generation=$((generation + 1))
                receive "^watch: applied generation=$generation$"
                receive '^watch: notification=Delivered[[:space:]]*$';;
            refuse) receive '^watch: restart required: .+';;
            unchanged) receive '^watch: unchanged$';;
        esac
    }
    keyed_observe() {
        local action=$1 expected_effect=$2 i=0
        shift 2
        printf '? %s\n' "$action" >> watch.log
        printf '%s\n' "$action" >&"$writer"
        receive '^OBS '
        value=${line#OBS }
        effect_list=${value#* | }
        read -r -a observations <<< "${value%% | *}"
        (( ${#observations[@]} == $# )) || die "Wrong node count: $line"
        for expected; do
            row=${observations[i]}
            [[ "$row" =~ ^([a-z]+):([0-9]+):([0-9]+):([0-9]+)$ ]] || die "Bad row: $row"
            label=${BASH_REMATCH[1]} ids="${BASH_REMATCH[2]}:${BASH_REMATCH[3]}" rendered=${BASH_REMATCH[4]}
            [[ "$label:$rendered" == "$expected" ]] || die "Expected $expected, saw $row"
            if [[ "${identities[$label]:-}" == -* ]]; then
                pair=${identities[$label]#-}
                [[ "${ids%:*}" != "${pair%:*}" && "${ids#*:}" != "${pair#*:}" ]] || die "$label was not recreated"
                identities[$label]=$ids
            else
                identities[$label]=${identities[$label]:-$ids}
                [[ "${identities[$label]}" == "$ids" ]] || die "$label changed node or state: $row"
            fi
            i=$((i + 1))
        done
        if [[ "$expected_effect" == initial ]]; then
            for label in left a b right; do
                ids=${identities[$label]}
                [[ " $effect_list " == *" +$label:${ids#*:} "* ]] || die "Missing start for $label: $line"
            done
        else
            for label in x a b; do
                ids=${identities[$label]:-}
                expected_effect=${expected_effect//"{$label}"/"${ids#*:}"}
            done
            [[ "$effect_list" == "$expected_effect" ]] || die "Expected effect '$expected_effect': $line"
        fi
    }

    receive '^watch: ready pid=[0-9]+$'
    keyed_observe show initial left:0 a:0 b:0 right:0
    keyed_observe a '' left:0 a:1 b:0 right:0
    keyed_observe b '' left:0 a:1 b:2 right:0
    case "${DOTKT_COMPOSE_KEYED_SYNTAX:-trailing}" in
        parenthesized|named)
            keyed_save duplicate refuse
            keyed_observe show '' left:0 a:1 b:2 right:0
            keyed_save insert apply
            keyed_observe show '+x:{x}' left:0 a:1 x:0 b:2 right:0
            keyed_save base apply
            keyed_observe show '-x:{x}' left:0 a:1 b:2 right:0
            return;;
        indirect)
            keyed_save duplicate refuse
            keyed_observe show '' left:0 a:1 b:2 right:0
            return;;
    esac
    keyed_save insert apply
    keyed_observe show '+x:{x}' left:0 a:1 x:0 b:2 right:0
    keyed_observe x '' left:0 a:1 x:9 b:2 right:0
    keyed_save reorder apply
    keyed_observe show '' left:0 x:9 b:2 a:1 right:0
    keyed_observe b '' left:0 x:9 b:4 a:1 right:0
    keyed_observe a '' left:0 x:9 b:4 a:2 right:0
    # Do not drain between the accepted updates. The retired assignment is
    # already protected even though the UI has not observed removal.
    keyed_save remove apply
    keyed_save retired refuse
    keyed_save reorder apply
    keyed_observe show '' left:0 x:9 b:4 a:2 right:0

    keyed_save remove apply
    keyed_observe show '-x:{x}' left:0 b:4 a:2 right:0
    identities[x]=-${identities[x]}
    keyed_save reorder apply
    keyed_observe show '+x:{x}' left:0 x:0 b:4 a:2 right:0
    keyed_save insert apply
    keyed_observe show '' left:0 a:2 x:0 b:4 right:0
    keyed_save base apply
    keyed_observe show '-x:{x}' left:0 a:2 b:4 right:0
    for event in rebind rekey duplicate capture move unkeyed; do
        keyed_save "$event" refuse
        keyed_observe show '' left:0 a:2 b:4 right:0
        keyed_save base unchanged
    done
    keyed_observe a '' left:0 a:3 b:4 right:0
    keyed_observe b '' left:0 a:3 b:6 right:0
}
