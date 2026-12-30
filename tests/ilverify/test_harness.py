#!/usr/bin/env python3
"""Exercise the real shell classifier with a controlled verifier process, without .NET."""

import os
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
STACK = "StackBufferTests::stackAllocationAndSpanInterop()"
BYREF = "ByRefParameterTests::byrefOfAStackSlotEvaluatesItsIndexOnce()"
OPERANDS = ("StackBufferTestsKt::stackOperandsOrdinary([S.P.CoreLib]System.Nullable`1<int32>)",
            "StackBufferTestsKt+StackBufferTestsKt_stackOperandsSuspend$sm::invokeSuspend(object)")
SPAN_INPUT = "NominalFunctionDelegateTests::dotkt:lambda:35([S.P.CoreLib]System.Span`1<int32>)"
SPAN_HEAP = "NominalFunctionDelegateTests+dotkt$NominalFunctionDelegateTestsKt$Closure95::invoke()"
SPAN_RETURNS = (SPAN_INPUT, SPAN_HEAP, "NominalFunctionDelegateTests::heapView(int32[])")


class HarnessTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dotkt-ilverify-test-")
        self.addCleanup(self.temp.cleanup)
        self.work = Path(self.temp.name)
        self.dll = self.work / "assembly with spaces.dll"
        self.dll.touch()
        self.bin = self.work / "bin"
        self.bin.mkdir()
        self.runtime = self.work / "runtime"
        self.runtime.mkdir()
        # Only discovery and the verifier executable are stubbed. The production shell parser,
        # exit handling, baseline classifier, and dead-entry audit all execute unmodified.
        self.command("find", 'printf "%s\\n" "$PROBE_WORK/ILVerify.dll"')
        self.command("dotnet", 'printf "%s\\n" "$@" > "$PROBE_WORK/verifier-args"\n'
                     'printf "%s\\n" "$PROBE_OUTPUT"; exit "$PROBE_STATUS"')

    def command(self, name, body):
        path = self.bin / name
        path.write_text("#!/bin/bash\n" + body + "\n", encoding="utf-8")
        path.chmod(0o755)

    def finding(self, method=STACK, kind="Unverifiable"):
        return f"[IL]: Error [{kind}]: [{self.dll} : {method}][offset 0x00000000] finding."

    def complete(self, findings=()):
        if findings:
            return "\n".join([*findings, f"{len(findings)} Error(s) Verifying {self.dll}"])
        return f"All Classes and Methods in {self.dll} Verified."

    def run_probe(self, output, status, expected, *args, missing=False):
        env = dict(os.environ, PATH=f"{self.bin}:{os.environ['PATH']}",
                   DOTKT_ILVERIFY_RUNTIME_DIR=str(self.runtime),
                   PROBE_WORK=str(self.work), PROBE_OUTPUT=output, PROBE_STATUS=str(status))
        dll = self.work / "missing.dll" if missing else self.dll
        result = subprocess.run(["bash", str(ROOT / "tests/run-ilverify.sh"), *args, str(dll)],
                                env=env, text=True, capture_output=True)
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        if expected:
            self.assertNotIn("VERIFY  ", result.stdout)
        else:
            self.assertIn("VERIFY  ", result.stdout)
        return result.stdout

    def test_clean(self):
        self.run_probe(self.complete(), 0, 0)

    def test_clean_footer_with_diagnostic_text_in_filename(self):
        self.dll = self.work / "Error [name].dll"
        self.dll.touch()
        self.run_probe(self.complete(), 0, 0)

    def test_findings_footer_with_diagnostic_text_in_filename(self):
        self.dll = self.work / "Error [name].dll"
        self.dll.touch()
        self.run_probe(self.complete([self.finding()]), 2, 0)

    def test_crash_without_findings(self):
        out = self.run_probe("Unhandled exception. System.NullReferenceException", 1, 1)
        self.assertIn("NullReferenceException", out)

    def test_crash_after_allowed_finding(self):
        self.run_probe(self.finding() + "\nUnhandled exception. System.NullReferenceException", 1, 1)

    def test_crash_even_with_footer(self):
        self.run_probe(self.complete([self.finding()]) + "\nUnhandled exception.", 1, 1)

    def test_incomplete_audit_does_not_claim_baseline_is_fixed(self):
        out = self.run_probe("Unhandled exception.", 1, 1, "--audit-baseline")
        self.assertNotIn("FIXED", out)

    def test_missing_input_does_not_claim_baseline_is_fixed(self):
        out = self.run_probe(self.complete(), 0, 1, "--audit-baseline", missing=True)
        self.assertNotIn("FIXED", out)

    def test_incomplete_pointer_audit_does_not_claim_allowance_is_stale(self):
        out = self.run_probe("Unhandled exception.", 1, 1, "--allow-unmanaged-pointer=Pointer::run()")
        self.assertNotIn("no matching", out)

    def test_nonzero_without_findings(self):
        for status in (1, 2, 127, 134):
            with self.subTest(status=status):
                self.run_probe("failed to load reference", status, 1)

    def test_success_without_completion_is_not_verification(self):
        self.run_probe("", 0, 1)

    def test_wrong_assembly_footer(self):
        self.run_probe("All Classes and Methods in unrelated.dll Verified.", 0, 1)

    def test_allowed_findings(self):
        self.run_probe(self.complete([self.finding(), self.finding()]), 2, 0)

    def test_strict_does_not_use_baseline(self):
        self.run_probe(self.complete(), 0, 0, "--strict")
        self.run_probe(self.complete([self.finding()]), 2, 1, "--strict")
        self.run_probe(self.complete(), 0, 2, "--strict", "--audit-baseline")
        self.run_probe(self.complete(), 0, 2, "--strict", "--allow-unmanaged-pointer=Pointer::run()")

    def test_verbose_reports_method_coverage_without_changing_strict_verification(self):
        method = "Verifying [DotKt.Stdlib]Example.method"
        output = method + "\n" + self.complete()
        quiet = self.run_probe(output, 0, 0, "--strict")
        self.assertNotIn(method, quiet)
        normal_args = (self.work / "verifier-args").read_text().splitlines()
        verbose = self.run_probe(output, 0, 0, "--strict", "--verbose")
        self.assertIn(method, verbose)
        verbose_args = (self.work / "verifier-args").read_text().splitlines()
        self.assertEqual(verbose_args, [*normal_args, "--verbose"])
        self.run_probe(method + "\n" + self.complete([self.finding()]), 2, 1, "--strict", "--verbose")

    def test_baseline_audit(self):
        self.dll = self.work / "InteropConsumer.Tests.dll"
        self.dll.touch()
        self.run_probe(self.complete([self.finding(), self.finding(BYREF),
                                      *(self.finding(m) for m in OPERANDS),
                                      *(self.finding(m, "ReturnPtrToStack") for m in SPAN_RETURNS)]), 2, 0, "--audit-baseline")

    def test_exact_span_verifier_limits(self):
        self.dll = self.work / "InteropConsumer.Tests.dll"
        self.dll.touch()
        for method in SPAN_RETURNS:
            with self.subTest(method=method):
                out = self.run_probe(self.complete([self.finding(method, "ReturnPtrToStack")]), 2, 0)
                self.assertIn("SPAN-VERIFIER-LIMIT", out)
                self.run_probe(self.complete([self.finding(method, "StackUnexpected")]), 2, 1)
                self.run_probe(self.complete([self.finding("Other" + method, "ReturnPtrToStack")]), 2, 1)
                self.run_probe(self.complete([f"[MD]: Error: Error [ReturnPtrToStack] {method}"]), 2, 1)

    def test_span_limit_does_not_apply_to_another_assembly(self):
        self.run_probe(self.complete([self.finding(SPAN_INPUT, "ReturnPtrToStack")]), 2, 1)

    def test_span_limit_rejects_stale_and_neighbor_generated_methods(self):
        self.dll = self.work / "InteropConsumer.Tests.dll"
        self.dll.touch()
        for allowed, marker, ending in ((SPAN_INPUT, "lambda:", "("), (SPAN_HEAP, "$Closure", "::")):
            prefix, _, suffix = allowed.partition(marker)
            number, separator, tail = suffix.partition(ending)
            for replacement in (int(number) - 2, int(number) - 1, int(number) + 1):
                method = f"{prefix}{marker}{replacement}{separator}{tail}"
                with self.subTest(method=method):
                    self.run_probe(self.complete([self.finding(method, "ReturnPtrToStack")]), 2, 1)

    def test_span_limit_does_not_hide_incomplete_verification(self):
        self.dll = self.work / "InteropConsumer.Tests.dll"
        self.dll.touch()
        self.run_probe(self.finding(SPAN_INPUT, "ReturnPtrToStack"), 2, 1)

    def test_stale_baseline(self):
        # A per-assembly VERIFY may precede the final dead-key audit failure.
        result = subprocess.run(["bash", str(ROOT / "tests/run-ilverify.sh"), "--audit-baseline", str(self.dll)],
                                env=dict(os.environ, PATH=f"{self.bin}:{os.environ['PATH']}",
                                         DOTKT_ILVERIFY_RUNTIME_DIR=str(self.runtime),
                                         PROBE_WORK=str(self.work), PROBE_OUTPUT=self.complete(), PROBE_STATUS="0"),
                                text=True, capture_output=True)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("FIXED", result.stdout)

    def test_unexpected_il_finding_on_allowlisted_method(self):
        self.run_probe(self.complete([self.finding(kind="StackUnexpected")]), 2, 1)

    def test_metadata_finding(self):
        out = self.run_probe(self.complete(["[MD]: Error: missing interface implementation"]), 2, 1)
        self.assertIn("NEW-FAIL: [MD]", out)

    def test_metadata_cannot_borrow_il_allowance(self):
        self.run_probe(self.complete([f"[MD]: Error: Error [Unverifiable] {STACK}"]), 2, 1)

    def test_mixed_metadata_and_allowed_il(self):
        self.run_probe(self.complete([self.finding(), "[MD]: Error: missing interface implementation"]), 2, 1)

    def test_unknown_finding_format(self):
        self.run_probe(self.complete([self.finding(), "[NEW]: diagnostic"]), 2, 1)

    def test_inconsistent_status(self):
        self.run_probe(self.complete([self.finding()]), 0, 1)
        self.run_probe(self.complete(), 2, 1)

    def test_missing_input(self):
        self.run_probe(self.complete(), 0, 1, missing=True)

    def test_explicit_pointer_allowance(self):
        self.run_probe(self.complete([self.finding("Pointer::run()", "UnmanagedPointer")]), 2, 0,
                       "--allow-unmanaged-pointer=Pointer::run()")


if __name__ == "__main__":
    unittest.main()
