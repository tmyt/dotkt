# CIR schema self-tests

[`run-schema.sh`](../run-schema.sh) checks `*.cir.json` here alongside the BIR schema fixtures in
`../selftest/`. Use the [shared fixture contract](../selftest/README.md) for accept and reject cases.
CIR fixtures in `../selftest/` instead exercise semantic sanity checks.

Use this directory to test physical declarations and signatures such as scalar `memberRef`, pointer
types, array rank, and signature modifiers, or to reject BIR facts that must be consumed by bir2cir.
An external `memberRef` gives ilemit one complete selected declaration, not a search key or a
list of candidates. Cover missing or invalid facts with individual reject fixtures and keep a
well-formed reference as a positive control. The [BIR/CIR specification](../../../docs/bir-cir-spec.md)
owns the complete vocabulary and layer invariants.
