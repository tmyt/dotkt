#!/usr/bin/env bash
# Build the FIVE DotKt NuGet packages into the local feed (build/nuget-feed):
#   DotKt.Sdk       — the MSBuild SDK (Sdk.props/targets; implicit refs to Toolchain + Stdlib)
#   DotKt.Sdk.Mpp   — thin composition SDK: base DotKt.Sdk + DotKtMultiplatform=true (expect/actual)
#   DotKt.Toolchain — the compiler: kotc + bir2cir + ilemit + dll2klib + the CLR frontend
#                     stdlib KLIB and linked reference assembly for each tools/stdlib/<family>/
#                     the SDK's MSBuild tasks, compiler service, Watch, and debugger tools
#   DotKt.Stdlib    — the RUNTIME stdlib assemblies (lib/<family>/DotKt.Stdlib.dll, copy-local)
#   DotKt.Templates — `dotnet new` templates
# (There is no separate runtime package.) Version is single-sourced in
# packaging/DotKt.Versions.props (imported by every pack .csproj). Orchestrated by `make pack` (which
# builds the prerequisites first); standalone it builds what is missing OR stale (fingerprint-aware need_*,
# so a klib/stdlib baked by an older toolchain is never shipped, #106). Output: build/nuget-feed (wiped).
# This is the produced stdlib's configuration, independent of the tools' own
# Release builds. Development helpers default to Debug; package production is
# explicitly Release and fingerprints the selected configuration.
export DOTKT_BUILD_CONFIGURATION="${DOTKT_BUILD_CONFIGURATION:-Release}"
source "$(dirname "$0")/lib.sh"

usage() {
	cat <<EOF
usage: $SCRIPT_NAME
Packs the 5 DotKt NuGet packages into build/nuget-feed.
--prepare-only checks and prepares pack inputs without staging or writing packages.
EOF
}
prepare_only=false
while (( $# )); do
	case "$1" in
		-h|--help) usage; exit 0 ;;
		--prepare-only) prepare_only=true; shift ;;
		*) usage_error "unknown argument '$1'" ;;
	esac
done

FEED="$ROOT/build/nuget-feed"
if ! "$prepare_only"; then rm -rf "$FEED"; mkdir -p "$FEED"; fi

# GUARD (#131): the SDK Sdk.props hardcode a DotKtVersion default (copied verbatim into the package; nuspec
# $version$ does NOT reach it) that pins the implicit Toolchain/Stdlib PackageReferences. The repository-root
# global.json also pins the custom SDK versions for every static test project. A stale value silently pulls an OLD
# package set (0.9.5 shipped pulling 0.9.3). Refuse to pack a mismatch — bump both surfaces with the release.
read_dotkt_release_versions
VERCORE="$DOTKT_RELEASE_CORE"
VERSUFFIX="$DOTKT_RELEASE_SUFFIX"
KOTLINVER="$DOTKT_KOTLIN_VERSION"
[[ -n "$KOTLINVER" ]] || die "could not read DotKtKotlinVersion from packaging/DotKt.Versions.props"
# Provenance (#166): stamp the source commit into every package's <repository>/RepositoryCommit. MSBuild reads
# RepoCommit off the `-p:` below; the nuspec $repoCommit$ token and the Templates csproj RepositoryCommit both
# resolve from it. `unknown` when not in a git checkout (a shallow/exported tree) — never blocks the pack.
COMMIT="$(git -C "$ROOT" rev-parse HEAD 2>/dev/null || echo unknown)"
for sp in packaging/DotKt.Sdk/Sdk/Sdk.props packaging/DotKt.Sdk.Mpp/Sdk/Sdk.props; do
	sv="$(grep -oE "<DotKtVersion Condition[^>]*>[^<]+" "$ROOT/$sp" | sed 's/.*>//')"
	[[ "$sv" == "$VERCORE" ]] || die "$sp DotKtVersion default ($sv) != release version core ($VERCORE) — bump it, or the SDK will ship with a stale toolchain"
done
# The shipped Toolchain.props is copied verbatim, so its public Kotlin-version property cannot consume the
# pack project's DotKt.Versions.props. Guard the duplicated literal exactly like the SDK's embedded package version.
TC_PROPS="packaging/DotKt.Toolchain/buildShared/DotKt.Toolchain.public.props"
tc_kotlin_ver="$(grep -oE '<DotKtKotlinVersion Condition[^>]*>[^<]+' "$ROOT/$TC_PROPS" | sed 's/.*>//')"
[[ "$tc_kotlin_ver" == "$KOTLINVER" ]] \
	|| die "$TC_PROPS DotKtKotlinVersion default ($tc_kotlin_ver) != shared Kotlin version ($KOTLINVER) — bump both together"
for sdk in DotKt.Sdk DotKt.Sdk.Mpp; do
	gv="$(sed -n "s/^[[:space:]]*\"$sdk\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$ROOT/global.json")"
	[[ "$gv" == "$VERCORE" ]] || die "global.json $sdk version ($gv) != release version core ($VERCORE) — bump it (else tests resolve a stale SDK)"
done

# GUARD (#53): the version/Kotlin-version strings scattered across templates, docs, and nuspec tags drift after a
# release/Kotlin bump because they were hardcoded and ungated. Everything single-sources off DotKt.Versions.props;
# refuse to pack a mismatch. (Template Sdk pin + nuspec kotlin tag are SUBSTITUTED below/at pack; here we assert
# the substitution tokens survive and the un-substitutable DOC fragments are current.)
# (a) The `dotnet new` template project files must keep the DOTKT_SDK_VERSION placeholder (substituted at pack time).
TPL_CSPROJ="packaging/DotKt.Templates/content/dotkt-cli/DotKtApp.csproj"
grep -q 'DotKt\.Sdk/DOTKT_SDK_VERSION' "$ROOT/$TPL_CSPROJ" || die "$TPL_CSPROJ lost its 'DotKt.Sdk/DOTKT_SDK_VERSION' placeholder — restore it; pack substitutes the release version there"
# The MPP template (#133) ships a global.json pinning BOTH DotKt.Sdk.Mpp and its nested DotKt.Sdk — the only place the
# NuGet nested-SDK resolver reads the base version from, so the scaffolded project builds without hand-writing one.
TPL_MPP_GJ="packaging/DotKt.Templates/content/dotkt-mpp/global.json"
grep -q 'DOTKT_SDK_VERSION' "$ROOT/$TPL_MPP_GJ" || die "$TPL_MPP_GJ lost its 'DOTKT_SDK_VERSION' placeholder — restore it; pack substitutes both SDK pins there"
# (b) The nuspec kotlin tag must be the substitution token, never a hardcoded kotlin-<ver>.
for ns in packaging/DotKt.Toolchain/DotKt.Toolchain.nuspec packaging/DotKt.Stdlib/DotKt.Stdlib.nuspec packaging/DotKt.Sdk/DotKt.Sdk.nuspec packaging/DotKt.Sdk.Mpp/DotKt.Sdk.Mpp.nuspec; do
	grep -q 'kotlin-\$kotlinVersion\$' "$ROOT/$ns" || die "$ns: kotlin tag must be 'kotlin-\$kotlinVersion\$' (nuspec-substituted from DotKtKotlinVersion), not a hardcoded version"
	if grep -qE 'kotlin-[0-9]' "$ROOT/$ns"; then die "$ns: hardcoded 'kotlin-<ver>' tag — use 'kotlin-\$kotlinVersion\$'"; fi
done
# (c) Getting-started examples follow stable releases, never preview builds.
if [[ -z "$VERSUFFIX" ]]; then
	for doc in README.md docs/user/getting-started.md; do
		grep -q "DotKt\.Sdk/$VERCORE" "$ROOT/$doc" || die "$doc: no 'DotKt.Sdk/$VERCORE' example — its SDK-version fragment drifted from the release core ($VERCORE); bump it"
		stale="$(grep -oE "DotKt\.Sdk/[0-9][^\"< )]*" "$ROOT/$doc" | grep -vFx "DotKt.Sdk/$VERCORE" || true)"
		[[ -z "$stale" ]] || die "$doc: stale SDK-version fragment(s) [$stale] — expected DotKt.Sdk/$VERCORE"
	done

	# The current Templates install command is a versioned example too; historical
	# changelogs and the template substitution placeholders are not current examples.
	doc="docs/user/getting-started.md"
	template_versions="$(grep -oE 'dotnet[[:space:]]+new[[:space:]]+install[[:space:]]+DotKt\.Templates@[0-9][^"<>[:space:]`]*' "$ROOT/$doc" | sed 's/^.*DotKt\.Templates@/DotKt.Templates@/' || true)"
	grep -qFx "DotKt.Templates@$VERCORE" <<< "$template_versions" || die "$doc: no 'dotnet new install DotKt.Templates@$VERCORE' example — bump it to the release core ($VERCORE)"
	stale="$(grep -vFx "DotKt.Templates@$VERCORE" <<< "$template_versions" || true)"
	[[ -z "$stale" ]] || die "$doc: stale Templates install version(s) [$stale] — expected DotKt.Templates@$VERCORE"
fi

info "build compiler (installDist) + tools"
( cd "$ROOT" && ./gradlew -q :kotc:installDist )
dotnet build "$ROOT/toolchain/ilemit"    -c Release -o "$ROOT/build/ilemit-bin"    -v q --nologo
dotnet build "$ROOT/toolchain/bir2cir"   -c Release -o "$ROOT/build/bir2cir-bin"   -v q --nologo
dotnet build "$ROOT/toolchain/dll2klib"   -c Release -o "$ROOT/build/dll2klib-bin"   -v q --nologo
dotnet build "$ROOT/toolchain/msbuild"   -c Release -o "$ROOT/build/msbuild-bin"   -v q --nologo
dotnet build "$ROOT/toolchain/backend"   -c Release -o "$ROOT/build/backend-bin"   -v q --nologo

# Keep every CLI directory independently runnable, but ship one managed model identity.
for tool in ilemit dll2klib; do
    cmp -s "$ROOT/build/bir2cir-bin/DotKt.Ir.dll" "$ROOT/build/$tool-bin/DotKt.Ir.dll" ||
        die "missing or inconsistent DotKt.Ir.dll in bir2cir-bin and $tool-bin"
done

info "build DotKt.Service, DotKt.Watch, DotKt.UpdateAgent, and DotKt.Debugger"
# A build does not remove arbitrary old files in its output directory.
HOSTING="$(mktemp -d "$ROOT/build/hosting-bin.XXXXXX")"
trap 'rm -rf -- "$HOSTING"' EXIT
dotnet build "$ROOT/toolchain/service/service.csproj" -c Release -o "$HOSTING/hosting" -v q --nologo
dotnet build "$ROOT/toolchain/watch/cli/watch.csproj" -c Release -o "$HOSTING/cli" -v q --nologo -p:UseAppHost=false
dotnet build "$ROOT/toolchain/watch/debugger/debugger.csproj" -c Release -o "$HOSTING/debugger" -v q --nologo
dotnet build "$ROOT/toolchain/watch/agent/agent.csproj" -c Release -o "$HOSTING/agent" -v q --nologo

# The standalone compiler service uses standard .NET copy-local resolution. Its compiler
# assemblies must be the exact copies selected by an SDK compilation plan.
hosting_compiler_dependencies=(msbuild-bin/DotKt.Build.dll backend-bin/DotKt.Backend.dll
                               bir2cir-bin/DotKt.Ir.dll bir2cir-bin/bir2cir.dll ilemit-bin/ilemit.dll)
for dependency in "${hosting_compiler_dependencies[@]}"; do
	cmp -s "$ROOT/build/$dependency" "$HOSTING/hosting/${dependency##*/}" ||
		die "missing or inconsistent ${dependency##*/} in compiler service output"
done

# Add both launchers to the standalone service's directory. Keep a single copy of each
# managed artifact and reject disagreements before replacing any file.
for tool in cli debugger; do
	cmp -s "$HOSTING/hosting/DotKt.Service.dll" "$HOSTING/$tool/DotKt.Service.dll" ||
		die "missing or inconsistent DotKt.Service.dll in $tool output"
	for dependency in "${hosting_compiler_dependencies[@]}"; do
		[[ -f "$HOSTING/$tool/${dependency##*/}" ]] ||
			die "missing ${dependency##*/} in $tool output"
	done
	while IFS= read -r -d '' file; do
		relative="${file#"$HOSTING/$tool/"}"
		if [[ -e "$HOSTING/hosting/$relative" ]]; then
			cmp -s "$file" "$HOSTING/hosting/$relative" ||
				die "inconsistent shared hosting output in $tool: $relative"
		fi
	done < <(find "$HOSTING/$tool" -type f -print0)
	cp -r "$HOSTING/$tool/." "$HOSTING/hosting/"
done

# Fingerprint each exact family against its own compile-time floor. The KLIB and reference link map are tied
# to the reference/runtime pair that this build produces; do not stage a family until all four are present.
stdlib_families=(net10.0 net8.0)
for family in "${stdlib_families[@]}"; do
	select_stdlib_family "$family"
	info "ensure CLR stdlib family $family (frontend KLIB, reference, runtime)"
	need_stdlib_family
	for asset in "$FE_KLIB" "$STDLIB_REF_DLL" "$STDLIB_REF_DLL.links" "$STDLIB_RT_DLL"; do
		[[ -f "$asset" ]] || die "missing $family stdlib asset: $asset"
	done
done

if "$prepare_only"; then exit 0; fi

info "assemble DotKt.Toolchain/tools"
TC="$ROOT/packaging/DotKt.Toolchain/tools"; rm -rf "$TC"; mkdir -p "$TC"
cp -r "$ROOT/toolchain/kotc/build/install/kotc" "$TC/kotc"
cp -r "$ROOT/build/ilemit-bin"    "$TC/ilemit"
cp -r "$ROOT/build/bir2cir-bin"   "$TC/bir2cir"
cp -r "$ROOT/build/dll2klib-bin"  "$TC/dll2klib"
cp -r "$ROOT/build/msbuild-bin"   "$TC/msbuild"
cp -r "$ROOT/build/backend-bin"   "$TC/backend"
cp -r "$HOSTING/hosting" "$TC/hosting"
mkdir -p "$TC/watch"
cp -r "$HOSTING/agent" "$TC/watch/agent"
info "assemble matched Toolchain and Stdlib assets"
SL="$ROOT/packaging/DotKt.Stdlib/lib"; rm -rf "$SL"
for family in "${stdlib_families[@]}"; do
	select_stdlib_family "$family"
	mkdir -p "$TC/stdlib/$family" "$SL/$family"
	cp "$FE_KLIB" "$STDLIB_REF_DLL" "$STDLIB_REF_DLL.links" "$TC/stdlib/$family/"
	cp "$STDLIB_RT_DLL" "$SL/$family/"
done

# Stage the templates with the release SDK version substituted into the `dotnet new` project file (single-sourced
# from DotKt.Versions.props) so the generated project pins the shipping version — never a drifting hardcode (#53).
# Staged as a SIBLING of a copied DotKt.Versions.props so the csproj's `../DotKt.Versions.props` import still resolves.
info "stage DotKt.Templates (substitute Sdk version $VERCORE)"
TPLSTAGE="$ROOT/build/templates-staged"; rm -rf "$TPLSTAGE"; mkdir -p "$TPLSTAGE/DotKt.Templates"
cp "$ROOT/packaging/DotKt.Versions.props" "$TPLSTAGE/DotKt.Versions.props"
# The packaged NuGet readme is imported by the Templates csproj as `../DotKt.README.md` (a sibling of the csproj's
# parent) — stage it next to DotKt.Versions.props so that relative reference resolves in the staged layout too.
cp "$ROOT/packaging/DotKt.README.md" "$TPLSTAGE/DotKt.README.md"
cp -r "$ROOT/packaging/DotKt.Templates/." "$TPLSTAGE/DotKt.Templates/"
sed -i "s|DotKt\.Sdk/DOTKT_SDK_VERSION|DotKt.Sdk/$VERCORE|g" "$TPLSTAGE/DotKt.Templates/content/dotkt-cli/DotKtApp.csproj"
# The MPP template's global.json pins both SDKs to the release version (#133).
sed -i "s|DOTKT_SDK_VERSION|$VERCORE|g" "$TPLSTAGE/DotKt.Templates/content/dotkt-mpp/global.json"

info "pack DotKt.Toolchain + DotKt.Sdk + DotKt.Sdk.Mpp + DotKt.Stdlib + DotKt.Templates"
dotnet pack "$ROOT/packaging/DotKt.Toolchain/DotKt.Toolchain.pack.csproj" -o "$FEED" -v q --nologo -p:RepoCommit="$COMMIT"
dotnet pack "$ROOT/packaging/DotKt.Sdk/DotKt.Sdk.pack.csproj" -o "$FEED" -v q --nologo -p:RepoCommit="$COMMIT"
dotnet pack "$ROOT/packaging/DotKt.Sdk.Mpp/DotKt.Sdk.Mpp.pack.csproj" -o "$FEED" -v q --nologo -p:RepoCommit="$COMMIT"
dotnet pack "$ROOT/packaging/DotKt.Stdlib/DotKt.Stdlib.pack.csproj" -o "$FEED" -v q --nologo -p:RepoCommit="$COMMIT"
dotnet pack "$TPLSTAGE/DotKt.Templates/DotKt.Templates.csproj" -o "$FEED" -v q --nologo -p:RepoCommit="$COMMIT"

info "feed:"; ls -1 "$FEED"
