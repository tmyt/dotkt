#!/usr/bin/env bash
# Verify the exact reference/runtime pair used by the NUnit cohort. The focused
# method assertions consume the runtime pass's evidence rather than re-verifying it.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ref="$ROOT/build/clr-stdlib"
runtime="$ROOT/build/clr-stdlib-rt"
log="$ROOT/build/nunit-stdlib-runtime-ilverify.log"

rc=0
bash "$ROOT/tests/run-ilverify.sh" --strict "$ref/dll/DotKt.Private.Stdlib.dll" || rc=1
if ! bash "$ROOT/tests/run-ilverify.sh" --strict --verbose "$runtime/dll/DotKt.Stdlib.dll" > "$log" 2>&1; then
	echo "STDLIB RUNTIME ILVERIFY FAIL — see $log"
	# Keep every diagnostic, including a failure header before the verbose trace.
	grep -vE '^(Verifying |Using (input|reference) file )' "$log" || true
	exit 1
fi
echo "VERIFY  DotKt.Stdlib.dll (whole-assembly transcript: $log)"
python3 "$ROOT/tests/assert-charsequence-stdlib-il.py" "$log"
python3 "$ROOT/tests/assert-coroutine-lexical-self.py" "$runtime/cir" "$ref/cir" "$log"
python3 "$ROOT/tests/assert-uuid-entropy.py" "$runtime/cir" "$log"
exit "$rc"
