#!/usr/bin/env bash
source "$(cd "$(dirname "$0")/../../.." && pwd)/scripts/lib.sh"
HERE="$ROOT/tests/special/expression-quote"
OUT="$ROOT/build/expression-quote"
mkdir -p "$OUT"
bash "$ROOT/scripts/dotkt.sh" -o InlineQuoted -d "$OUT/inline" "$HERE/Inline.kt"
dotnet build "$HERE/Native.csproj" -c Release -o "$OUT/native" --nologo -v:q -p:QuoteArtifacts="$OUT"
bash "$ROOT/scripts/dotkt.sh" -o Quoted -d "$OUT/producer" --ref "$OUT/native/Native.dll" \
    --ref "$OUT/inline/InlineQuoted.dll" "$HERE/Produce.kt"
dotnet build "$HERE/Inspect.csproj" -c Release -o "$OUT/inspect" --nologo -v:q \
    -p:QuoteArtifacts="$OUT" -p:QuoteStdlib="$STDLIB_RT_DLL"
actual="$(dotnet "$OUT/inspect/Inspect.dll")"
[[ "$actual" == CLR_EXPRESSION_QUOTE_OK ]] || die "unexpected expression quote probe output: $actual"
cp "$STDLIB_RT_DLL" "$OUT/native/Native.dll" "$OUT/inline/InlineQuoted.dll" "$OUT/producer/"
bash "$ROOT/tests/run-ilverify.sh" "$OUT/producer/Quoted.dll"
info 'PASS CLR expression quotation'
