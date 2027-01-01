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

The reader check compiles a new Kotlin client twice, once against the frozen
reference DLLs and once against their implementations, without adding the
frozen stdlib to either compile. Both clients run with the frozen middle and
candidate producer and stdlib. The non-local return requires importing the
exported inline body, and its default argument calls into the producer.

The replay check runs both frozen clients and the middle with only the stdlib
replaced, then with the producer also replaced. For a self-check the two
graphs are identical, so it runs only once. The C# app passes its derived
class and interface implementer into Kotlin and checks their dispatch as well
as a normal generic call. Neither check edits or recompiles the frozen inputs.
