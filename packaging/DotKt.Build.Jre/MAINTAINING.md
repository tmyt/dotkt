# Maintaining the private build JRE

This package family follows Eclipse Temurin 21 independently of the five
DotKt packages. Use Bash, curl, jq, tar, unzip and the .NET 10 SDK on Linux.
Run these commands at the repository root.

```sh
packaging/DotKt.Build.Jre/update-jre.sh
packaging/DotKt.Build.Jre/pack.sh linux-x64
packaging/DotKt.Build.Jre/pack.sh
packaging/DotKt.Build.Jre/pack.sh --sources
```

Review changes to `jre.json` before packaging. The updater queries Adoptium
for each host and pins the archive and SHA-256. A host may lag behind.
The newest version determines the common package version, with fourth
component `patch * 10000 + build * 100 + revision`. When a host catches up,
the revision advances. Use `update-jre.sh --bump-revision` for packaging fixes.

With no arguments the packer builds all hosts into
`build/jre/<version>/packages`. The source step stages the matching Temurin
source archives in the sibling `sources` directory. Neither step publishes.
Keep these artifacts separate from `build/nuget-feed` and the DotKt `v*`
tag workflow.

Before publication, review redistribution terms and notices for every host,
verify that the corresponding source includes all required build scripts,
and provide the verified sources alongside the binaries on the distribution
server. Check access to those files from the package documentation.
An upstream link alone is insufficient for this release process.
See [OpenJDK licensing, section 3](https://openjdk.org/legal/gplv2+ce.html).
Do not publish until these checks pass.

The exact SDK pin in `packaging/DotKt.Sdk/Sdk/Sdk.targets` is a separate
adoption decision. Test the candidate with `make pack` and
`python3 tests/packaged-sdk/bundled-jre.py` on each supported host family.
The smoke test checks the SDK pin before supplying the candidate version
to MSBuild when the two versions differ.
Publish all host packages before shipping an SDK that selects that version.
