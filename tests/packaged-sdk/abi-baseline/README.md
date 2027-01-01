# Packaged SDK ABI fixture

Run `bash tests/packaged-sdk/abi-baseline/run.sh FEED VERSION WORK [PREVIOUS_DIR ...]`
with a local pack feed, the SDK package version, and a fresh work directory.
The build requires the .NET 8 and .NET 10 target packs and runtimes and uses
the same Kotlin and C# source for both targets.

`WORK/current/{net8.0,net10.0}` contains the two libraries and their reference
DLLs, both compiled clients, the selected runtime DLL and runtime configs, and
fixed expected output. `WORK/current/packages` has the producer and middle
NuGet packages, including their runtime and reference images. Pass each
**current directory from a previous run** as a `PREVIOUS_DIR`; no previous
compiler or package cache is used. Without one, the script verifies the
candidate against its own snapshot.
Snapshots retain the Kotlin and C# client sources for future mixed restores.

Both candidate clients restore only `AbiMiddle` from `WORK/current/packages`.
They must receive producer reference and runtime assets through that package
dependency. The plain C# app also receives the stdlib transitively without
receiving the SDK or Toolchain. Kotlin exercises the producer call hidden in
the middle's imported inline body and default argument.

For each previous snapshot, fresh Kotlin and C# clients build from that
snapshot's sources, referencing only its frozen `AbiMiddle` package. NuGet
restores the frozen producer transitively and the candidate stdlib from a
candidate-only source, in a separate package cache for that snapshot.
On common targets, the test checks the selected versions and reference and
runtime assets, compares the deployed DLLs to the frozen libraries and
candidate stdlib, and runs both clients against the snapshot's expected output.

The reader check uses each snapshot's own `Client.kt` and expected output.
It compiles against both the original producer and its replacement, each
time using the frozen middle, with reference DLLs and with implementations.
All variants run with the frozen middle and candidate producer and stdlib.
The candidate itself is also checked even when older snapshots are pinned.
The non-local return requires importing the
exported inline body, and its default argument calls into the producer.

The replay check keeps both client binaries frozen and replaces the stdlib,
then the producer, then the middle. A self-check runs only the final
combination because all three graphs are identical.

The C# app's public derived class and interface implementer also serve as
inputs to a fresh Kotlin driver. It compiles against the candidate images,
but runs with the frozen C# assembly and the candidate producer, middle, and
stdlib. It checks virtual, interface, and routed dispatch against the frozen
expected output. The driver itself is not archived; neither check rebuilds
the frozen libraries or clients.
