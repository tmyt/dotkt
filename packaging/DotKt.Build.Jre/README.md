# DotKt.Build.Jre

These host packages supply Eclipse Temurin 21 to the DotKt Kotlin compiler.
Set `DotKtUseBundledJre` to `true` in a DotKt SDK project to use one.
NuGet restores only the build host's package. The JRE stays in the package cache.

The runtime is distributed under GPL-2.0-only with the Classpath Exception.
See `jre/NOTICE` and `jre/legal/` for the license texts and third-party notices.
The package description identifies the Temurin release. Look up that release
in `sources` in the included `jre.json` for its source archive and SHA-256.
The manifest also records the upstream binary URL and SHA-256 for each host.

The [DotKt GitHub Releases](https://github.com/tmyt/dotkt/releases) include
the corresponding source archives alongside the host packages. Select the
`jre-v<package version>` release and the archive matching your host's
`releaseName` in `jre.json`.
