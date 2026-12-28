# Emitted IR corpus tests

The schema and sanity runners select the reference stdlib and the BIR/CIR recorded by the successful NUnit
cohort. The generic validators are [`verify-schema.py`](../../scripts/verify-schema.py) and
[`verify-sanity.py`](../../scripts/verify-sanity.py).

Run `make verify-test-corpus` to emit a fresh NUnit corpus, then check schema and sanity. The normal
compiler output for these checks is BIR/CIR, not a full Kotlin IR text dump.

The runners also use explicit witnesses for shapes a current producer will not emit:

- [`selftest/`](selftest/README.md) supplies BIR shape checks to `run-schema.sh` and CIR semantic checks to `run-sanity.sh`.
- [`selftest-schema/`](selftest-schema/README.md) supplies CIR shape checks to `run-schema.sh`. Accept and reject controls keep
  a broken validator from passing on a clean generated corpus.
- `lowering/` (`make verify-lowering`) supplies BIR directly to bir2cir and asserts the lowering
  result or rejection, independently of the current frontend.
