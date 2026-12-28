# IR validator self-tests

Synthetic fixtures test validator rules that a clean emitted corpus cannot exercise. A negative
fixture must isolate the rule being tested, and a positive fixture must show that the neighboring
valid shape is accepted. Otherwise a validator that rejects everything could pass the negative tests.

The directory and file extension select the driver:

| Fixtures | Driver | Validator |
|---|---|---|
| `selftest/*.bir.json` | [`run-schema.sh`](../run-schema.sh) | [`verify-schema.py`](../../../scripts/verify-schema.py) |
| `selftest/*.cir.json` | [`run-sanity.sh`](../run-sanity.sh) | [`verify-sanity.py`](../../../scripts/verify-sanity.py) and C# `IrSanity` |
| `selftest-schema/*.cir.json` | [`run-schema.sh`](../run-schema.sh) | [`verify-schema.py`](../../../scripts/verify-schema.py) |

- `reject-<name>` must be rejected with the substring in its nonempty `reject-<name>.expected` file.
  A parse failure or another unrelated failure does not count.
- `accept-<name>` must be accepted. Each of the three fixture groups requires at least one accept
  and one reject case.

Use the [BIR/CIR specification](../../../docs/bir-cir-spec.md) for vocabulary and layer rules. For example,
[call-evaluation planning](../../../docs/bir-cir-spec.md#27-call-evaluation-plan--calleval--bindref--delegationbindings-bir-only)
is BIR-only; suspension alone does not require a plan around an operand. A [resolved external member](../selftest-schema/README.md)
is CIR-only and its well-formed shape belongs in the CIR schema lane, not in the CIR sanity lane.

The [sanity host](../sanity-check/Program.cs) calls `IrSanity.Check` directly: the fixtures describe validation rules, not complete
assemblies. `run-sanity.sh` also runs `../source-stamps/*.bir.json` against the actual pre-lowering stamp
checker and the Python mirror. These fixtures are separate because `sty` is consumed before CIR.
Use `../lowering/` to exercise the checkpoint in a normal lowering run.
