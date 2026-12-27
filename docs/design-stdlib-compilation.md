# Compiling the CLR standard library

Status: current maintainer guide. Historical implementation roadmaps for the stdlib are preserved in Git history.

## Artifacts

The same Kotlin sources under `libraries/stdlib/` produce three distinct artifacts:

| Artifact | Command | Purpose |
|---|---|---|
| Frontend KLIB | `./scripts/build-stdlib-klib.sh` | Kotlin declarations and metadata consumed by kotc |
| Reference assembly | `./scripts/build-stdlib-ref.sh --emit` | Pure Kotlin-facing metadata plus `@Clr*` bindings consumed by bir2cir |
| Runtime assembly | `./scripts/build-stdlib-rt.sh --emit` | Shipping CLR implementation |

The artifact split and layer ownership are defined in [architecture.md](architecture.md).

## Binding model

CLR platform actuals use one of three forms:

1. A direct CLR correspondence uses `@ClrTypeAlias` or `@ClrIntrinsic` metadata.
2. A type with no CLR correspondence has a real Kotlin implementation.
3. A member without a one-to-one CLR operation has a real Kotlin body built from bound primitive members.

For [selected upstream built-ins](design-stdlib-binding-input.md) without a
platform actual, kotc records the Kotlin role on the declaration during the
stdlib build. bir2cir supplies the CLR binding. In application builds bir2cir
reads binding metadata from `DotKt.Private.Stdlib.dll` and substitutes the
selected call or type. ilemit does not interpret Kotlin bindings.

For floating-point math, `toRawBits` and `fromBits` bind to CLR bit reinterpretation.
Kotlin code uses those primitives for representable neighbors, ULP spacing and
sign copying at both widths. Functions such as `sin`, `log`, `sqrt` and `hypot`
retain their native numerical implementations; no portable transcendental library is required.

## `TODO()` bodies

Trace a supported call from its selected declaration to the implementation
or substitution selected by `bir2cir`. Check the member and its owner,
including bindings supplied by [built-in roles](design-stdlib-binding-input.md).
Neither a source annotation nor a count of `TODO()` bodies answers this question.

A throwing body can be a placeholder when calls use a CLR operation instead.
An abstract declaration specifies a contract, not a missing body. If a supported
call actually reaches a placeholder, demonstrate that path with a focused test.

## Cardinal rule

If a stdlib function needs different CLR behavior, fix its platform declaration,
binding or real Kotlin body. Do not recognize special cases at call sites or
introduce CLR representation decisions into kotc or ilemit.

## Verification

Use `make stdlib` to build the matching artifacts. Run focused NUnit fixtures
and the relevant roundtrip or interop cases, then follow the
[repository workflow](agent-workflow.md) for the full gate.
