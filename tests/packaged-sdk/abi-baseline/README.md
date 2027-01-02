# Packaged SDK ABI fixture

Run `bash tests/packaged-sdk/abi-baseline/run.sh FEED VERSION WORK [PREVIOUS_DIR ...]`
with a local pack feed, the SDK package version, and a fresh work directory.
The build requires the .NET 8 and .NET 10 target packs and runtimes and uses
the same Kotlin and C# source for both targets. Same-family checks allow patch
updates but not automatic cross-family roll-forward.

`WORK/current/{net8.0,net10.0}` contains the two libraries and their reference
DLLs, both compiled clients, the selected runtime DLL and runtime configs, and
fixed expected output. `WORK/current/packages` has the producer and middle
NuGet packages, including their runtime and reference images. Pass each
**current directory from a previous run** as a `PREVIOUS_DIR`; no previous
compiler or package cache is used. Without one, the script verifies the
candidate against its own snapshot.
Snapshots retain the Kotlin and C# client sources for future mixed restores,
and the Kotlin dispatch driver source for future replays.
Check each packed library's Stdlib dependency as imported by NuGet
separately from the version that won the restore. A library built with
the current SDK must not pin that SDK's runtime for future consumers.

Compare each new reference image with its implementation by following the
same FIR operand positions to physical entries in each image. Compare layouts
and published operations for the same replacements as the executable check:
within each family and from each .NET 8 cohort to the .NET 10 candidate.
Resolve each side's links locally before comparing roles, generic argument
and evidence order, and projected invocation plans. Neither FIR order nor PE
row numbers are cross-version keys. For the upward comparison only, resolve
framework type references through the higher consumer's selected target pack,
including type forwarders. Keep publisher identities and non-framework
scopes exact. A newer reference cannot be satisfied by an older target.

Compare **operations**, not all attributes on the matching definitions.
Callers must retain an address for nonliteral storage, the ability to
write mutable fields, construct concrete classes and invoke concrete
methods. Old implementers must retain their override or interface
implementation rights. A class's star projection is callable but not
independently implementable. For an added abstract slot, use the class's
direct InterfaceImpl and the projection's explicit Kotlin type in both
images to establish that exception. Never infer it from a generated name.
Keep checking old calls, derived classes and all implementation obligations
of user-declared interfaces, including their projections. Only independent
versions qualify. Missing links (including runtime-only stdlib images),
same-package checks and ambiguous report targets get no exception. Switching
an inherited class slot to an independent entry (or vice versa) needs
specific dispatch evidence even with the same method signature. The
class slot flag alone cannot establish the target of a MethodImpl. The
executable old/new dispatch checks remain necessary. Do not compare
private bridge names or treat a new right as a binary break.

For the **runtime stdlib**, this static comparison checks public physical
signatures and type contracts. The runtime image is not a source of Kotlin
method roles. For example, the portable constructor key in a frozen default
is exercised by compiling against that library with the candidate SDK, not
by comparing two runtime DLLs or archiving the old SDK's private metadata.

The Python gate also writes a cumulative `stdlib-operations.json` per target.
A library can select a compiler operation that has **no** shipped MethodDef,
such as an alias constructor. Follow the writer's KLIB links in its own
private module. Include selected operations that can be copied into a
downstream body before publication (omitted arguments and constructor
adapters), using the typed body codec, not the private IL call graph.
Keep only the portable key, operand role and a diagnostic origin. Check the
current and retained operations against the candidate's own bindings, also
from .NET 8 to .NET 10. Removing a frontend entry does not retire a key.

Construction and base delegation are separate obligations. A library can
call a visible constructor on a concrete class, but can only delegate to
a superclass that both the language and the selected target allow it to
extend. Compute that eligibility for the writer only. A retained delegation
must still resolve even if the candidate no longer offers it to new code.

For a callable-reference equality operand the selected identity is sufficient.
A field access needs a shipped field. A call or copied method operand needs
a shipped method or a compiler route on that exact declaration. These include
explicit conversion, intrinsic and adapter bindings, native construction,
alias dispatch and value storage. An alias on the owner alone does not
justify dropping a concrete member's helper. For a collection default the
compiler's selector consumes the source operation linked to that MethodDef.
For a redeclaration bound through an ancestor, the fixture supplies the
frontend's actual selected override edge; a private row does not record
that call-site decision. Never parse a name from the diagnostic origin.
Changing private rows or providing a shipped body for a former compiler
operation is allowed.

This is a linkage check, not proof of behavior at all type applications.
The frozen default exercises materialization and execution separately.
Before the first pin,
a prior-use control checks that the ledger retains a still-bindable operand
and rejects both a missing binding and an equality-only identity used
as a call, without modifying the candidate archive.

Before the first pin, archive self-comparison exercises the capture path
only. The reference-assembly case uses two independent builds to check
that moving a MethodDef is harmless but changing an ordinary argument into
a receiver, including on a callback, changes the imported contract.

An unbound role is not proof of equivalence. For example, a forwarding entry
can retain a CLR signature without being a new Kotlin overload. When a source
binder map disappears, the static check stops for evidence of old operand
replay. Verify both execution of the frozen caller and materialization of the
frozen middle against the replacement; do not infer the old map from a name,
a generated flag, or matching generic arity.

Both candidate clients restore only `AbiMiddle` from `WORK/current/packages`.
They must receive producer reference and runtime assets through that package
dependency. The plain C# app also receives the stdlib transitively without
receiving the SDK or Toolchain. Kotlin exercises the producer call hidden in
the middle's imported inline body and default argument.

Both clients pass a nullable string array and a callback across the middle
and producer. They require the same array back, ordered calls, and visibility
of the first write during the second callback. The Kotlin client also uses
a type alias and selects the public overload despite a more specific
`@PublishedApi internal` overload that the C# client calls directly.
The Kotlin reader also assigns the result of a star-projected property
to its declared upper bound and selects the public overload despite a
more specific one hidden by the argument to `@Deprecated`. This checks
both the imported bound and the annotation's effect on resolution,
not their byte encoding.
Both clients call a static extension on the generic owner. C# infers
the reified method argument from a nullable value; the receiver's
type argument cannot stand in for it. Kotlin passes the same string
under both reference nullabilities, which the CLR alone cannot distinguish.
Both clients also suspend inside the producer, then resume across both
library boundaries, using a Kotlin continuation or an incomplete CLR task.

For each previous snapshot, fresh Kotlin and C# clients build from that
snapshot's sources using its frozen `AbiMiddle` package. NuGet restores the
frozen producer transitively and the candidate stdlib from a candidate-only
source, in a separate package cache for that snapshot. In stable runs, the C#
client still gets stdlib transitively; in mixed preview runs it explicitly
requests the candidate prerelease so NuGet can consider it alongside frozen
stable dependency ranges. Out-of-range dependency warnings fail mixed restores.
On common targets, the test checks the selected versions and reference and
runtime assets, compares the deployed DLLs to the frozen libraries and
candidate stdlib, and runs both clients against the snapshot's expected output.

The reader check uses each snapshot's own `Client.kt` and expected output.
It compiles against both the original producer and its replacement, each
time using the frozen middle, with reference DLLs and with implementations.
All variants run with the frozen middle and candidate producer and stdlib.
The candidate itself is also checked even when older snapshots are pinned.
The non-local return requires importing the
exported inline body. One default argument calls into the producer;
another constructs a Kotlin `ArrayList<Int>`. The reader must
resolve the frozen constructor selection using its own stdlib bindings:
there is no constructor on a shipped Kotlin TypeDef to call, and no
private compiler assembly or link map from the old SDK in the snapshot.

The Kotlin client also discovers the producer's companion through reflection.
It compares a type parameter materialized by an imported inline body with
the same declared parameter materialized inside the producer and with an
unrelated parameter at the same position. A frozen caller and a replacement
therefore have to agree on declaration identity in one process.

Each .NET 10 reader cohort also uses a separately built replacement
producer. The unchanged middle's inline operation
references a field, an inherited virtual method, and an ordinary method in
that producer. The replacement changes their results and introduces earlier
same-spelled fields and method overloads. The reader builds against the
replacement and the original middle's reference image, then requires each
replacement result and a non-local return at runtime. The replacement is not
packed or archived; normal cohorts retain the same expected output.

The replay check keeps both client binaries frozen and replaces the stdlib,
then the producer, then the middle. A self-check runs only the final
same-family combination because all three graphs are identical. A separate
replay runs the unchanged .NET 8 clients on .NET 10 using the candidate's
existing .NET 10 runtime configs: first with the frozen .NET 8 libraries and
the candidate .NET 10 stdlib, then replacing the producer and finally the middle.
This runs for every .NET 8 cohort, including the candidate's own before V1.
It checks runtime substitution on the higher family, not NuGet selection of
.NET 10 assets for a .NET 8 target.

For each snapshot, the frozen `Driver.kt` is compiled against the candidate
libraries and the snapshot's original C# client assembly. It runs with that
same C# assembly and the candidate producer, middle, and stdlib. The frozen
C# derived class and interface implementer exercise virtual, interface, and
routed dispatch against the snapshot's expected output. The driver binary is
not archived; neither check rebuilds the frozen libraries or clients.

The packaged SDK compiler shard also runs strict ILVerify once on the two
reference images, the two implementations and both clients in each family.
For stable releases starting at 0.10.0, `abi-baseline.py --release` replays the required
pins and compares the exact tagged pack before capturing its new archive.
Preview tags check that all required pins are present but leave replay to
Verify. They do not capture an archive.

## Real library graph

For a release candidate or a frontend / target-family change, supplement the
small frozen graph above with the real libraries. Run this once against the
candidate pack, before publishing replacements. It is not part of every PR
or of the upload job.

```sh
python3 -I tests/packaged-sdk/abi-workload.py SDK_FEED SDK_VERSION PACKAGES CHECKOUTS WORK
```

- `SDK_FEED` contains the candidate SDK, Mpp SDK, Toolchain and Stdlib
  packages at `SDK_VERSION`. Use the same pack as the candidate under test.
- For the first baseline, use the normal downstream builds with this SDK.
  Stage **one** coherent set of packages in `PACKAGES`: AtomicFU runtime,
  Coroutines, Serialization Core and Json, and the Compose runtime graph
  (Annotation, Runtime.Annotation, Collection, Runtime and Compiler).
  The build-only AtomicFU compiler is not a consumer dependency.
  Leave the original nuspecs intact. A dependency fixed to the exact
  stdlib version does not demonstrate upgradability.
- `CHECKOUTS` contains trusted local Git repositories `dotktx.coroutines`,
  `dotktx.compose` and `dotktx.serialization`. Select the commits matching
  the staged packages before running. The probe uses committed test inputs
  and expected output, not working-tree changes. It switches the Coroutines
  client from a project to a package reference in the scratch copy only.
- Use a fresh `WORK` location. Install both target packs and runtimes
  (.NET 8 and 10) and the usual JDK before starting. No publishing or
  downstream library rebuild is performed by this command.

After the first stable release, use `--previous` with an earlier supported
stable set and its corresponding client sources. Do not substitute 0.9.x
or preview packages for such a set. Keep the candidate SDK unchanged.
The consumer plugins must work as delivered by the staged historical graph.
If the candidate frontend cannot load a plugin because its protocol changed,
resolve that with the downstream project before proceeding; do not replace
or bypass the plugin in this gate.
The clients are rebuilt to test the current reader, package selection and
consumer plugins, then run on both runtimes. This is complementary to,
not a replacement for, the unchanged binaries in the small frozen graph.
