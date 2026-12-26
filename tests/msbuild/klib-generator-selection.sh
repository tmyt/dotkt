#!/usr/bin/env bash
# Reuse an already projected project: changing only the selected path must start
# dll2klib, even if it elects not to rewrite a single KLIB.
set -euo pipefail
project=$1
original=$2
fixture=$(mktemp -d "$(dirname "$project")/prebuilt generator.XXXXXX")
cp -a "$(dirname "$original")/." "$fixture/"
other="$fixture/$(basename "$original")"

check() {
    local tool=$1 expected=$2 result=${3:-"KLIB(s) up to date"} log
    log=$(dotnet msbuild "$project" -t:DotKtGenerateReferenceKlibs "-p:DotKtDll2Klib=$tool" -v:normal) || {
        echo "$log" >&2; return 1;
    }
    local ran=no
    if grep -Fq 'dll2klib:' <<<"$log"; then
        ran=yes
        if ! grep -Fq "dotnet \"$tool\" --out" <<<"$log" || ! grep -Fq "$result" <<<"$log"; then
            echo "wrong generator or unnecessary regeneration: $log" >&2; return 1
        fi
    fi
    [[ $ran == "$expected" ]] || { echo "expected generator run=$expected for $tool: $log" >&2; return 1; }
}
check "$other" yes
check "$other" no
touch "$other"
check "$other" yes 'dll2klib: converting'
check "$other" no
touch "$fixture/DotKt.Ir.dll"
check "$other" yes 'dll2klib: converting'
check "$other" no
check "$original" yes
echo 'PASS  selected KLIB generator/model changes and unchanged generator no-op'
