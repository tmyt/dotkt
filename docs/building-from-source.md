# Building DotKt from source

Use these instructions to work on the compiler itself. To build an application
with published packages, see [Getting started](user/getting-started.md).

To build the compiler, use the .NET 10 SDK, the .NET 10 runtime
(10.0.12 or later in the 10.0 line), JDK 21, Bash, and Make.
Building the standard library and packages also requires Python 3. `make pack`
needs the .NET 8 targeting pack as well: install the .NET 8 SDK, or set
`DOTKT_NET8_REFPACK_DIR` to the targeting pack's `ref/net8.0` directory.
For `make verify`, install the .NET 8, 9 and 11 SDKs alongside .NET 10,
`jq`, a C compiler (`cc`), and [the version of ILVerify used by CI](../.github/workflows/verify.yml).
The shell override above does not install the targeting pack for MSBuild
or the .NET 8 runtime needed to run the packaged tests.

For projects importing `eng/KotlinClr.targets`, run `make stdlib` first;
use `make stdlib DOTKT_STDLIB_FAMILY=net8.0` for .NET 8 or 9. For test projects
using the packaged `DotKt.Sdk`, run `make pack` to populate the local feed.

```bash
make help                          # List build and test targets
make toolchain stdlib              # Build the toolchain and stdlib
make pack                          # Build the toolchain, stdlib, and five packages in build/nuget-feed
make dev SRC=path/to/Foo.kt RUN=1  # Compile and run one Kotlin file
make verify                        # Run the full verification suite
```

Omit `RUN=1` to compile without running. The underlying wrapper is
`./scripts/dotkt.sh --run path/to/Foo.kt`.

Release libraries may compress sufficiently large compiler metadata attributes with raw DEFLATE;
Debug builds retain uncompressed metadata, and both can consume either form. Repository stdlib
helpers default to Debug; set `DOTKT_BUILD_CONFIGURATION=Release` to select Release metadata emission.
Packaging and canonical verification default their produced stdlib to Release and include
that setting in artifact fingerprints. This setting is independent of the compiler tools' build mode.
