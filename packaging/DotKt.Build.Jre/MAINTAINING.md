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

## Publishing a JRE version

After the checks above, use an annotated `jre-v<version>` tag on the reviewed
commit. The version must match `jre.json`. Pushing that tag triggers
[release-jre](../../.github/workflows/release-jre.yml). Manual dispatch also
requires the matching tag. Configure the repository's `release` environment
to allow these tags and provide `NUGET_API_KEY`.

The workflow verifies the packages on Linux, Windows and macOS, then uses the
same artifacts for publication. The GitHub Release includes one `.nupkg` per
host and the original `.tar.gz` for each distinct Temurin release in use.
It leaves the main DotKt release as Latest. After checking the attached files,
the job pushes only the JRE packages to
`https://dotkt.utatane.dev/nuget/index.json`.

For a local preflight, run `python3 packaging/DotKt.Build.Jre/release.py`
(Python 3.11+) after packing the runtimes and sources at the same commit.
This checks the manifest, package identities, commit and source hashes.

If the feed push stops partway through, rerun the failed publish job within
the 30-day release artifact retention window. The job checks the release files
byte for byte and skips duplicate NuGet versions. A fresh build can change
package bytes. Investigate any mismatch or incomplete draft before retrying.
Keep the GitHub Release intact after any feed push. Do not overwrite published files.

The JRE workflow uses the DotKt production feed directly. The main release
workflow's `NUGET_FEED_URL` override has no effect here. Each push, including
a duplicate, requires a byte-identical download from the public feed.

Before reporting a release complete, confirm the tag commit, successful jobs,
all GitHub Release assets and all public feed checks. Smoke-test both templates
in empty package caches with only the public feed configured and no system Java.
Use an SDK that selects the release, or supply `-p:_DotKtJreVersion=<version>`
for the smoke if the SDK pin has yet to advance. Restore, build with
`--no-restore` and run the outputs.
