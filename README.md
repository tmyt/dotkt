# DotKt — Kotlin → .NET (CLR) compiler

> [!WARNING]
> **DotKt is unstable.** Any release may introduce breaking changes to the
> internal ABI or metadata format.

A compiler that runs **Kotlin on .NET**. It reuses the official Kotlin frontend
(`kotlin-compiler-embeddable` 2.4.21 — Configuration / FIR / Fir2Ir, so resolution and type
checking are the real thing) and replaces only the backend, lowering **Kotlin IR → CIL** that
runs on `dotnet`.

DotKt ships the Kotlin standard library compiled for the CLR (`DotKt.Stdlib`); you reference real
.NET assemblies and call their types directly from Kotlin.

## New here? (user documentation)

- **[Getting started](docs/user/getting-started.md)** — install the NuGet packages, `dotnet new
  dotkt-cli`, hello world, `dotnet build`/`run`.
- **[Using .NET from Kotlin](docs/user/using-dotnet-from-kotlin.md)** — `import System.X`
  façade-free interop: statics, events, delegates, `out`/`ref`, operators, enums.
- **[Kotlin on the CLR — what's different](docs/user/kotlin-on-clr-differences.md)** — the
  readable tour of deliberate deviations from Kotlin/JVM (`True`/`4` printing,
  `CharSequence`=`string`, `suspend`=`Task<T>`, …).
- **[Supported features](docs/user/supported-features.md)** — the scannable ✅/🚧/❌ matrix.
  Full doc index: [`docs/README.md`](docs/README.md).

## Related Projects

| Project | What it provides |
| --- | --- |
| [`dotktx.coroutines`](https://github.com/tmyt/dotktx.coroutines) | Structured concurrency, flows, and channels from `kotlinx.coroutines` on .NET |
| [`dotktx.atomicfu`](https://github.com/tmyt/dotktx.atomicfu) | Atomic operations from `kotlinx.atomicfu` on .NET |
| [`dotktx.compose`](https://github.com/tmyt/dotktx.compose) | Experimental port of the Compose runtime to .NET |
| [`dotktx.compose.ui`](https://github.com/tmyt/dotktx.compose.ui) | Experimental Compose UI built with native WinUI 3 and AppKit controls |
| [`dotktx.experimental.lspsupport`](https://github.com/tmyt/dotktx.experimental.lspsupport) | Experimental JetBrains Kotlin LSP support for DotKt projects |

## Backend

Direct IL, one unflagged path:

```
Kotlin IR → BirEmitter → BIR → bir2cir → CIR → ilemit → CIL
```

BIR and CIR files use MessagePack with fast DEFLATE by default. The SDK also supports
[JSON for inspection](docs/user/getting-started.md#4-build-and-run).

Each stage owns one concern: **kotc** preserves Kotlin semantics in BIR without choosing CLR representations;
**bir2cir** owns the Kotlin↔CLR relation (it reads the stdlib reference dll's
`@ClrTypeAlias`/`@ClrIntrinsic` bindings and lowers Kotlin types/calls to their BCL forms);
**ilemit** is pure CLR codegen via `Reflection.Emit` (no Kotlin knowledge). **dll2klib** projects
each resolved CLR reference assembly into a standard metadata-only KLIB before kotc runs, so
façade-free `import System.X` participates in ordinary Kotlin frontend resolution. (An earlier
Kotlin-IR→C#-text oracle backend, and the interim `--compat-bir`/`--native-cir` dual-track, were
both retired and removed.)

## The stdlib is real Kotlin, compiled for the CLR

`libraries/stdlib/` holds the Kotlin standard library built as a genuine CLR assembly — not a
hand-written compiler mapping. It ships as three artifacts: a **frontend klib**
(`kotlin-stdlib-clr-frontend.klib`, what kotc resolves `kotlin.*` against), a **reference dll**
(`DotKt.Private.Stdlib.dll`, compile-time metadata carrying the `@Clr*` bindings), and the
shipping **runtime dll** (`DotKt.Stdlib.dll`). Bindings to BCL types and operational interfaces
(`List`→BCL list interfaces, `Map`→dictionary operations, `StringBuilder`, exceptions, …) are
declared **in the stdlib source** as `@ClrTypeAlias`/`@ClrIntrinsic` metadata and applied by
bir2cir in runtime and application builds — the compiler itself stays generic. Ordinary values of
covariant collection aliases use `object` slots with their Kotlin types preserved in metadata;
exact native declarations keep their CLR signatures.

## What works today

The canonical gate is `make verify`: categorized NUnit suites compile related tests into shared
assemblies, execute them in-process, apply the ILVerify baseline, then run emitted-IR, stateful MSBuild,
round-trip, wide-delegate, and packaged-SDK scenarios. Test entry points live beside their fixtures under
`tests/`; reusable build and validation tools live under `scripts/`.

**Language**
- Top-level functions; primitives; arithmetic, comparison, bitwise; control flow (`if`/`when`
  with subjects/`is`/ranges, loops, labeled `break`/`continue`); string templates and raw strings
- Functions: default args (incl. cross-module, two-tier rule), `vararg`, local functions +
  closures, extension functions, `inline` (incl. cross-module non-local return), **`reified`**,
  `tailrec`, function references, generic functions/classes end-to-end
- Classes: CLR properties (with explicit field interop via `@ClrField`), primary/secondary
  constructors + `init`, inheritance, interfaces, visibility → real CLR access, `companion
  object`, nested classes, object expressions, `data class`, `value class`, `typealias`,
  `lateinit`, delegation (`by lazy`, `by map`, `ReadWriteProperty`), sealed hierarchies
- **Enums**: basic → real CLR enums; rich (ctor params/methods/bodies) → singleton classes
- Null safety: `?.`, `?:`, `!!`, smart casts, `Int?` → `System.Nullable<T>`, NRT interop
- Exceptions: `try`/`catch`/`throw` (+ as expression), `require`/`check`/`error`; Kotlin
  exception types are `@ClrTypeAlias`-bound to `System.*`

**Stdlib**
- Collections (`listOf`/`mapOf`/…, `map`/`filter`/`fold`/`groupBy`/`joinToString`/`sorted*`/…),
  strings + `Regex`, `kotlin.math`, ranges, `Pair`/`Triple`, scope functions, destructuring,
  unsigned types, `Array<T>` ops, `Result`/`runCatching`, atomics — the real stdlib bodies run
  on the CLR, including lazy `Sequence` chains and `sequence { yield(...) }` builders

**Kotlin ↔ .NET interop**
- `import System.X` façade-free (the resolved CLR references are projected to KLIB); statics;
  events; lambdas → CLR delegate types (incl. custom generic
  delegates); `out`/`ref` via `byref()`; nullable value types; .NET enums; C# operator
  overloads + extension methods; inherit .NET bases / implement .NET interfaces
- Reverse interop: the emitted assembly is plain public IL — C# consumes it via
  `<ProjectReference>`; re-consuming it **as Kotlin** restores `infix`/`operator`/`suspend`/
  inline/nullability/sealed/bounds via `[Kotlin*]` attributes (see
  `docs/dotkt-semantics.md` §6/§10)

Kotlin coroutines run on .NET: `suspend` functions can call across assemblies, Kotlin can
use `.await()` on [.NET awaitables](docs/coroutine-abi.md#awaiting-net-awaitables-from-kotlin),
and C# can await Kotlin `suspend` functions through their
Task-based bridges. For `launch`, `async`, Flow, and channels, use the separate
[`dotktx.coroutines` library](docs/user/supported-features.md#external-kotlinx-libraries).

Remaining bugs and planned work are tracked in [GitHub Issues](https://github.com/tmyt/dotkt/issues).

## Quick start (repo)

Prereqs: the repo's Gradle auto-provisions a JDK; building the toolchain requires the
**.NET 10 SDK**. Install the **.NET 11 SDK** alongside it to run the packaged-SDK gate in `make verify`.

```bash
make help                          # all targets
make all                           # build the toolchain and stdlib, then pack the SDK
make dev SRC=path/to/Foo.kt RUN=1  # compile + run one file (wraps scripts/dotkt.sh --run)
make verify                        # all compiler, IR, MSBuild, roundtrip, and package gates
make pack                          # NuGet packages into a local feed
```

Or focused suites directly:

```bash
./tests/run-nunit-tests.sh                         # categorized NUnit suites + ILVerify
./tests/msbuild/run.sh                             # stateful MSBuild behavior
./scripts/dotkt.sh --run path/Foo.kt   # one-shot compile + run (-h for options)
```

Building the CLR stdlib (three artifacts — see `CLAUDE.md` for details):

```bash
./scripts/build-stdlib-ref.sh --emit   # reference dll (DotKt.Private.Stdlib.dll)
./scripts/build-stdlib-rt.sh --emit    # runtime dll  (DotKt.Stdlib.dll)
./scripts/build-stdlib-klib.sh         # frontend klib (kotlin-stdlib-clr-frontend.klib)
```

### Build a project with MSBuild / `.ktproj`

A DotKt project builds with `dotnet build` / `dotnet run`. Configure the
[DotKt NuGet source](docs/user/getting-started.md#2-install) before restoring the SDK:

```xml
<Project Sdk="DotKt.Sdk/0.9.41-rc1">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```

Every `.kt` under the project is compiled. MSBuild projects every resolved reference assembly to
a project-local metadata KLIB, so `import System.X` resolves without an import-scanning or façade
generation step. See `docs/user/getting-started.md`.

`kotc` uses the same diagnostic format on the command line and through MSBuild:

```text
Foo.kt(12,8): error NOTHING_TO_OVERRIDE: 'Post' overrides nothing.
```

Editor integrations and log parsers should switch from `file:line:column:` to
`file(line,column):` and accept absolute paths. Each diagnostic occupies one line:
message continuations are joined with spaces, and source excerpts and carets are omitted
so that MSBuild cannot mistake them for separate errors or warnings.
The optional code after `error` or `warning` is the Kotlin
diagnostic name. If Kotlin assigns no code, `kotc` prints just `error:` or `warning:`.

Starting with 0.9.20, the SDK supports
[Kotlin source-line symbols and opt-in reference assemblies](docs/user/getting-started.md#4-build-and-run).
See also [Windows native resource settings](docs/application-manifest.md).

## Layout

| Path | Role |
|------|------|
| `toolchain/kotc/` | the Kotlin→BIR compiler frontend (Kotlin/JVM gradle module; source package `kotc.*`) |
| `toolchain/dll2klib/` | CLR reference assembly → standard metadata-only KLIB for frontend resolution |
| `toolchain/bir2cir/` | **BIR → CIR**: the Kotlin↔CLR lowering (reads the stdlib ref.dll bindings) |
| `toolchain/ilemit/` | **CIR → CIL** via `System.Reflection.Emit` |
| `libraries/stdlib/` | the **CLR Kotlin stdlib** sources (common Kotlin + `clr/` actuals + `@Clr*` bindings) |
| `packaging/` | NuGet packages: `DotKt.Sdk`, `DotKt.Sdk.Mpp`, `DotKt.Toolchain`, `DotKt.Stdlib`, `DotKt.Templates` |
| `tests/` | categorized NUnit projects plus the few shell scenarios that require external process/build state |
| `eng/` | in-repo development build integration (`KotlinClr.targets`) |
| `scripts/` | reusable build/validation tools, `dotkt.sh`, and the three `build-stdlib-*.sh` helpers |
| `docs/user/` | **user-facing docs** (getting started / .NET interop / CLR differences) |
| `docs/dotkt-semantics.md` | **canonical**: how Kotlin maps to the CLR + deliberate deviations from Kotlin/JVM |
| `docs/architecture.md` | backend layer contract (kotc / bir2cir / ilemit responsibilities) |
| [GitHub Issues](https://github.com/tmyt/dotkt/issues) | the only bug and task backlog |

## How it works (design)

DotKt reuses the official Kotlin frontend (FIR and FIR-to-IR), with CLR reference and import
integration. `kotc` projects Kotlin IR into BIR; `bir2cir` applies the Kotlin↔CLR
relation (type lowering, `@ClrTypeAlias`/`@ClrIntrinsic` substitution from the stdlib reference
dll, the String↔CharSequence bridge, default-argument splicing); `ilemit` emits verifiable CIL.
Keeping lowering before IL emission is what makes control flow, generics-shaped overloads,
nullable value types, etc. tractable. CLR generics carry physical type arguments at runtime;
the compiler supplies additional type information when Kotlin checks need it.

## Toolchain / caveats

- JDK auto-provisioned by Gradle (foojay); **.NET SDK 10** required.
- Kotlin/IR APIs are **version-pinned to 2.4.21** (internal, unstable — intentionally not tracking
  newer versions; bumped from 2.2.0 in #111 — see `docs/kotlin-frontend-bump-playbook.md`). Current
  round-trip limits are documented in `docs/dotkt-semantics.md` §10.
- WPF/WinUI samples build on Windows only; **Avalonia** windowing runs cross-platform (incl. WSLg).
