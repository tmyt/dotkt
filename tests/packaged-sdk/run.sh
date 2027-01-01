#!/usr/bin/env bash
# The PACKAGED-SDK gate exercises the shipping nupkg-resolution path — a project that
# resolves `DotKt.Sdk` / `DotKt.Sdk.Mpp` + the implicit `DotKt.Toolchain` / `DotKt.Stdlib` PackageReferences
# from real .nupkgs in a NuGet feed. `tests/msbuild/run.sh` uses the IN-REPO dev entry (eng/KotlinClr.targets,
# hard-coded tool paths) and never restores a nupkg, so packaging-only bugs slip past it — 0.9.5 shipped
# broken twice for exactly this reason (#131 stale SDK version, #132 a Library's non-copy-local reference
# never reaching bir2cir/ilemit). This suite uses the 5 nupkgs from the local feed and drives isolated
# scenarios through `dotnet build`/`dotnet run` from that feed only:
#   toolchain-assembly-identity — directly opens the three CLR executables shipped inside DotKt.Toolchain and
#              requires their assembly, file, and informational versions to match DotKt.Versions.props.
#   stdlib-assembly-identity — checks these versions and KotlinVersion metadata on both shipped stdlib DLLs.
#   exe      — a plain `Sdk="DotKt.Sdk"` Exe under a punctuation/whitespace-containing path: build + RUN, assert
#              stdout, and prove each >8191-byte compiler argument set travels through a packaged response file.
#   diagnostics — reuse the restored exe and check the warning and error events emitted by MSBuild.
#   incremental-emission — packaged Java selection, hosted DLL ownership and real Kotlin/C# consumers.
#   carrier-compression — packaged Release carrier encoding and consumption by a Debug app.
#              The in-repo integration gate owns the full stateful/transport matrices.
#   application-manifest — Windows apphost native manifest parity with C#, build/publish and incremental inputs.
#   embedded-resource — CLR manifest resource parity with C# before post-processing, incremental emission.
#   abi-baseline — frozen Kotlin and CLR callers against candidate libraries and reader.
#   reference-assembly — opt-in SDK reference image used by both Kotlin and C# ProjectReferences.
#   portable-pdb — Kotlin source maps and matching PE/PDB identity through build, publish, and clean.
#   linked-aot — retain stdlib reflection dependencies through ILLink and ILC in a C# host.
#   multi-target-klib-references — one parallel two-TFM producer plus matching C# and DotKt consumers: preserve
#              target-specific references/sources/KLIB ownership, metadata, runtime/IL validity and independent
#              no-op/deletion behavior; also pin the unsupported-TFM restore diagnostic.
#   library  — a `Library` that PackageReferences a SECOND DotKt library (packed as its own nupkg) and calls
#              into it. A package runtime dll is NOT copy-local for OutputType=Library, so under the old
#              copy-local-glob targets that reference never reached ilemit -> the emit FAILED (#132-general).
#              This is the case the gate exists to hold: build succeeds + the emitted dll carries the call.
#   central-package-management — restore the SDK-owned versions alongside that centrally versioned library.
#   csharp-consumer — a real C# Exe ProjectReferences a packaged-SDK Kotlin library and binds its emitted CLR
#              signatures LITERALLY (no Kotlin re-import), so it is the only lane that measures what the ABI is
#              rather than what the compiler can restore. Reports two verdicts: `nullable-generic-shape` (the
#              erased slot's physical type + [KotlinNullableGeneric] carrier, by reflection) and `csharp-consumer`
#              (the C# program compiles against those slots and runs). Both verdicts must pass.
#   coroutine-cross-module — a packaged Kotlin library exports suspend declarations that genuinely suspend on
#              Task.Delay; a separately compiled packaged-SDK Kotlin Exe restores and drives both a top-level call
#              and an overriding cross-module super call, observes return-before-resume, and both emitted assemblies
#              pass ILVerify (#137, #439).
#   mpp      — a `Sdk="DotKt.Sdk.Mpp"` multiplatform Exe (common `expect` + clr `actual`): the MPP SDK path
#              end-to-end through nupkg resolution. build + RUN, assert stdout.
#   compiler-session — a packaged MPP build plan and serial session with byte-for-byte CLI parity.
#   template — install DotKt.Templates, scaffold the CLI template, then build + RUN it.
#   mpp-template — scaffold the MPP template and verify both SDK pins before build + RUN.
#   bundled-jre — Java selection, host RID and isolation from publish and pack outputs.
#
# Isolation (defeats the cache-masking landmine): every project the cases drive restores through a per-run
# nuget.config with <clear/> + local feeds and an isolated <globalPackagesFolder> under the scratch
# dir, so a stale published 0.9.5 in the user's ~/.nuget cache can never mask the freshly-packed one and the
# packages the cases resolve never land in that cache; `dotnet new` installs into a scratch template hive
# instead of the machine-global store. Getting the toolchain BUILT is deliberately outside that boundary:
# the refcheck tool below restores from the user's configured NuGet sources into ~/.nuget, and pack-nuget.sh
# drives Gradle (~/.gradle, Maven Central) plus the toolchain's own NuGet restore. Every scenario must pass.
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SCRIPT_NAME=packaged-sdk-tests
source "$ROOT/scripts/lib.sh"

SHARDS=(sdk compiler interop deployment)
usage() { cat <<EOF
usage: $SCRIPT_NAME [--list-shards | --shard <name>]
Runs packaged SDK/template scenarios with the 5 shipping nupkgs in build/nuget-feed.
Without arguments, runs every shard, packing locally by default.
--shard requires DOTKT_VERIFY_PREBUILT_FEED=1 and a same-head feed.
Shard names: ${SHARDS[*]}
EOF
}
selected_shards=("${SHARDS[@]}")
if (( $# )); then
	case "$1" in
		-h|--help) usage; exit 0 ;;
		--list-shards)
			(( $# == 1 )) || usage_error "--list-shards takes no arguments"
			printf '%s\n' "${SHARDS[@]}"; exit 0 ;;
		--shard)
			(( $# == 2 )) || usage_error "--shard requires exactly one name"
			selected_shards=()
			for shard in "${SHARDS[@]}"; do
				[[ "$shard" != "$2" ]] || selected_shards=("$shard")
			done
			(( ${#selected_shards[@]} == 1 )) || usage_error "unknown shard '$2'"
			[[ "${DOTKT_VERIFY_PREBUILT_FEED:-0}" == 1 ]] || usage_error "--shard requires DOTKT_VERIFY_PREBUILT_FEED=1"
			;;
		*) usage_error "unknown argument '$1'" ;;
	esac
fi

# The package version the pack stamps (single-sourced in DotKt.Versions.props). The Sdk="DotKt.Sdk/$VER"
# reference, the second library's PackageReference, and the MPP global.json all pin THIS version, so a
# version skew between the props and the SDK's embedded DotKtVersion (the #131 class of bug) surfaces here as
# a restore failure rather than a silent stale-toolchain pull.
# Derive the expected identity independently of the build's evaluated assembly options.
VER_PREFIX="$(grep -oP '<DotKtVersionPrefix>\K[^<]+' "$ROOT/packaging/DotKt.Versions.props")"
VER_SUFFIX="$(grep -oP '<DotKtVersionSuffix>\K[^<]*' "$ROOT/packaging/DotKt.Versions.props")"
VER="$VER_PREFIX${VER_SUFFIX:+-$VER_SUFFIX}"
[[ -n "$VER" ]] || die "could not read DotKtVersionPrefix from packaging/DotKt.Versions.props"
KOTLIN_VER="$(grep -oP '<DotKtKotlinVersion>\K[^<]+' "$ROOT/packaging/DotKt.Versions.props")"
[[ -n "$KOTLIN_VER" ]] || die "could not read DotKtKotlinVersion from packaging/DotKt.Versions.props"
FEED="$ROOT/build/nuget-feed"

# 1. CI already packed and checked these inputs. Local runs keep the standalone pack and idempotency check.
if [[ "${DOTKT_VERIFY_PREBUILT_FEED:-0}" == 1 ]]; then
	make -C "$ROOT" verify-prebuilt-feed
else
	info "packing 5 nupkgs (version $VER) -> $FEED"
	bash "$ROOT/scripts/pack-nuget.sh" >/dev/null || die "pack-nuget.sh failed"
	bash "$ROOT/tests/packaged-sdk/verify-pack-idempotency.sh"
fi

# 2. Scratch workspace: an isolated globalPackagesFolder and a separate writable feed for fixture packages.
#    Restore sees the shipping nupkgs and local fixtures only, with no cache masking. The shipping feed is
#    never modified by the scenarios. Each template case also gets its own hive under here.
WS="$ROOT/build/verify-packaged-sdk"
FIXTURE_FEED="$WS/fixture-feed"
rm -rf "$WS"; mkdir -p "$WS/pkgs" "$FIXTURE_FEED"
RESULTS="$WS/results"; mkdir -p "$RESULTS"
NUGET_CONFIG="$WS/nuget.config"
cat > "$NUGET_CONFIG" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="$WS/pkgs" />
  </config>
  <packageSources>
    <clear />
    <add key="local" value="$FEED" />
    <add key="fixtures" value="$FIXTURE_FEED" />
  </packageSources>
</configuration>
EOF

# A hive is the template engine's whole state: the installed packages and their expanded templates. Naming one
# inside the scratch workspace keeps the gate out of the machine-global store under $HOME, so two worktrees
# running this gate at once cannot collide over one shared hive — issue #250, which surfaced as
# ThrowMoreThanOneMatchException / "Could not find the template package containing template ...".
# The hive is per CASE rather than per run because installing DotKt.Templates into a hive that already carries
# it must not happen: without --force it is a hard error, and WITH --force the engine appends a SECOND
# registration for the same id so every later scaffold in that hive hits the same ambiguity error. A fresh hive
# per case needs neither. $WS is wiped at the top of every run, so the hives are disposable and nothing needs
# uninstalling afterwards. The switch goes AHEAD of the caller's arguments: on the scaffold form a trailing
# option would be offered to the template's own parameter parser, so an SDK that stopped recognizing it could
# absorb it instead of failing.
dotnet_new() { # <hive> <dotnet-new-args>...
	local hive="$1"; shift
	dotnet new --debug:custom-hive "$hive" "$@"
}
# An SDK that no longer knows the switch exits non-zero on the unrecognized option, so the case fails loudly.
# This tripwire covers the other direction — an SDK that ACCEPTS it and installs under $HOME instead would leave
# the package out of the scratch hive and otherwise pass, quietly restoring the cross-worktree race.
hive_isolated() { # <case-name> <hive> — true iff the install landed the package IN this case's hive
	local name="$1" hive="$2"
	if find "$hive" -name "DotKt.Templates.$VER.nupkg" -print -quit 2>/dev/null | grep -q .; then return 0; fi
	fail "$name" "dotnet new installed outside the scratch template hive" "no DotKt.Templates.$VER.nupkg under ${hive#"$ROOT/"}"
	return 1
}

# One atomic result record per case + a fail-name list for the verdict.
declare -a FAILS=()
case_started=$SECONDS
case_timing() { # End of a scenario (including subcases with their own verdicts).
	printf 'TIME  pkgsdk:%s (%ss)\n' "$1" "$(( SECONDS - case_started ))"
	case_started=$SECONDS
}
pass() { # <name>
	echo "PASS  pkgsdk:$1"; echo "PASS  pkgsdk:$1" > "$RESULTS/$1.tmp"; mv -f "$RESULTS/$1.tmp" "$RESULTS/$1"
	case_timing "$1"
}
fail() { # <name> <reason> [detail]
	local detail="${3:-}"
	echo "FAIL  pkgsdk:$1 ($2)"
	[[ -n "$detail" ]] && printf '%s\n' "$detail"
	{ echo "FAIL  pkgsdk:$1 ($2)"; [[ -n "$detail" ]] && printf '%s\n' "$detail"; } > "$RESULTS/$1.tmp"; mv -f "$RESULTS/$1.tmp" "$RESULTS/$1"
	FAILS+=("$1")
	case_timing "$1"
}
# Strip the compiler's own chatter from a run's stdout so the assert compares only program output.
run_out() { grep -vE 'kotlin/clr:|duplicate source root' || true; }

# run_project <dir> <stderr-logfile> [timeout] [CLI working directory] — build+run a packaged project; echo its noise-filtered program
# stdout; RETURN the run's exit status (0 iff build AND execution succeeded). Build/restore output is kept out of
# the captured program stdout: on a clean GitHub runner NuGet can print certificate and package-install messages
# to stdout even at quiet verbosity. Status and stdout are captured independently (issue #163), so a project
# which prints the expected text and THEN throws / returns non-zero remains rejected.
run_project() { # <dir> <stderr-logfile> [timeout]
	local dir="$1" log="$2" run_timeout="${3:-}" cli_dir="${4:-$1}" build_log="${2%.err}.build.log"
	local -a build_project=() run_project_args=()
	if [[ "$dir" != "$cli_dir" ]]; then build_project=("$dir"); run_project_args=(--project "$dir"); fi
	if ! (cd "$cli_dir" && dotnet build "${build_project[@]}" -v q --nologo >"$build_log" 2>&1); then
		cp "$build_log" "$log"
		return 1
	fi
	local rc=0 raw
	if [[ -n "$run_timeout" ]]; then
		raw="$(cd "$cli_dir" && timeout "$run_timeout" dotnet run "${run_project_args[@]}" --no-build --no-restore -v q 2>"$log")" || rc=$?
	else
		raw="$(cd "$cli_dir" && dotnet run "${run_project_args[@]}" --no-build --no-restore -v q 2>"$log")" || rc=$?
	fi
	printf '%s' "$raw" | run_out
	return $rc
}

# A projected reference KLIB and the authoritative frontend stdlib KLIB must declare the same compiler contract.
# Patch releases may advance compiler_version while retaining the minor line's ABI and metadata versions, so compare
# the producer outputs instead of deriving one version tuple from the package's display version.
compare_klib_manifest_versions() { # <frontend-klib> <projected-klib>
	local frontend="$1" projected="$2" key frontend_value projected_value
	[[ -f "$frontend" ]] || { echo "frontend KLIB is missing: $frontend"; return 1; }
	[[ -f "$projected" ]] || { echo "projected KLIB is missing: $projected"; return 1; }
	for key in abi_version compiler_version ir_signature_versions metadata_version; do
		frontend_value="$(unzip -p "$frontend" default/manifest | sed -n "s/^$key=//p")"
		projected_value="$(unzip -p "$projected" default/manifest | sed -n "s/^$key=//p")"
		[[ -n "$frontend_value" && "$projected_value" == "$frontend_value" ]] \
			|| { echo "$key: projected '$projected_value' != frontend '$frontend_value'"; return 1; }
	done
}

# A tiny metadata-only reflection checker (does the emitted dll declare owner.member?) — built ONCE with the
# DEFAULT NuGet config (it needs System.Reflection.MetadataLoadContext from nuget.org; it is a build-time
# tool, NOT part of the isolated SDK-resolution test). Lives OUTSIDE $WS so the isolated local-only
# nuget.config there does not govern its restore, and is cached across runs.
REFCHECK="$ROOT/build/verify-packaged-sdk-tool"
# gen_refcheck_src <dir> — write the tool's sources. Kept separate from the build so the cache key can be a
# hash of the ACTUAL generated files rather than of a text range of this script: a range is not the source
# (its end delimiter drifts the moment another `}` appears inside), and hashing the files themselves cannot
# drift by construction.
gen_refcheck_src() {
	mkdir -p "$1"
	cat > "$1/refcheck.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>enable</ImplicitUsings><AssemblyName>refcheck</AssemblyName></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="System.Reflection.MetadataLoadContext" Version="9.0.0" />
    <Reference Include="dll2klib" HintPath="../reader/dll2klib.dll" />
    <Reference Include="DotKt.Ir" HintPath="../reader/DotKt.Ir.dll" />
  </ItemGroup>
</Project>
EOF
	cat > "$1/Program.cs" <<'EOF'
using System; using System.Linq; using System.Reflection; using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335; using System.Reflection.PortableExecutable;
// refcheck <dll> <ownerFqn> <memberName> [exactRefs]
//     -> exit 0 iff the dll declares the requested member (the DECLARATION mode).
// refcheck --shape <dll> <ownerFqn> <methodName> <slot> <clrTypeFullName> <carrier:0|1|any> [exactRefs]
//     -> exit 0 iff that method's SLOT has EXACTLY <clrTypeFullName> as its CLR type and does (1) / does not (0)
//        carry the erased role in [KotlinDotKtAbi]; `any` asserts the physical type only.
//        <slot> is `ret` or `pN` (0-based param).
// refcheck --tfm <dll> <frameworkName> [exactRefs]
//     -> exit 0 iff the assembly carries exactly that TargetFrameworkAttribute.FrameworkName.
// refcheck --assembly-attribute <dll> <attributeType> <singleStringArgument> [exactRefs]
//     -> exit 0 iff the assembly carries exactly one matching single-string custom attribute.
// refcheck --assembly-identity <dll> <assemblyVersion> <fileVersion> <informationalVersion> [exactRefs]
//     -> exit 0 iff all three release-identity surfaces match exactly.
// refcheck --assembly-metadata <dll> <key> <value> [<key> <value> ...]
//     -> exit 0 iff each key has exactly one AssemblyMetadata entry, with the requested value.
// The shape mode pins the ERASURE INVARIANT at the metadata level: a nullable-generic slot's physical type is
// `System.Object` and its pre-erasure Kotlin shape travels in the carrier attribute. That is one assertion a
// behavioral case cannot make — a slot can be physically wrong and still run when nothing crosses it.
class P {
    // The slot type as a STABLE display name: a constructed generic's arguments are rendered recursively rather
    // than through `FullName`, whose per-argument assembly qualification carries a runtime version and would make
    // every expectation drift with the SDK. An open type parameter has no FullName at all; its Name is `T`.
    static string Render(Type t) =>
        t.IsArray ? Render(t.GetElementType()) + "[]"
        : t.IsGenericType ? t.GetGenericTypeDefinition().FullName + "[" + string.Join(",", t.GetGenericArguments().Select(Render)) + "]"
        : (t.FullName ?? t.Name);
    static int Main(string[] a) {
        var shape = a.Length > 0 && a[0] == "--shape";
        var tfm = a.Length > 0 && a[0] == "--tfm";
        var assemblyAttribute = a.Length > 0 && a[0] == "--assembly-attribute";
        var assemblyIdentity = a.Length > 0 && a[0] == "--assembly-identity";
        var assemblyMetadata = a.Length > 0 && a[0] == "--assembly-metadata";
        if (shape || tfm || assemblyAttribute || assemblyIdentity || assemblyMetadata) a = a.Skip(1).ToArray();
        var dll = System.IO.Path.GetFullPath(a[0]);
        // The TPA list is the runtime host's resolved platform set. Non-platform dependencies are explicit; never
        // turn the input assembly's parent directory into an implicit reference universe.
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        var extraRefs = assemblyMetadata ? null
            : assemblyIdentity ? (a.Length > 4 ? a[4] : null)
            : assemblyAttribute ? (a.Length > 3 ? a[3] : null)
            : tfm ? (a.Length > 2 ? a[2] : null)
            : shape ? (a.Length > 6 ? a[6] : null)
            : (a.Length > 3 ? a[3] : null);
        if (extraRefs != null) paths.AddRange(extraRefs.Split(';', StringSplitOptions.RemoveEmptyEntries));
        paths.Add(dll);
        using var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths.Distinct()));
        var asm = mlc.LoadFromAssemblyPath(dll);
        if (assemblyMetadata) {
            var metadata = asm.GetCustomAttributesData().Where(x =>
                x.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" && x.ConstructorArguments.Count == 2)
                .ToLookup(x => x.ConstructorArguments[0].Value as string, x => x.ConstructorArguments[1].Value as string);
            for (int i = 1; i < a.Length; i += 2) {
                var values = metadata[a[i]].ToArray();
                if (values is [var value] && value == a[i + 1]) continue;
                Console.Error.WriteLine($"refcheck: metadata for {a[i]}: [{string.Join(", ", values)}]; expected one value '{a[i + 1]}'");
                return 1;
            }
            return 0;
        }
        if (assemblyIdentity) {
            string AttributeValue(string typeName) => asm.GetCustomAttributesData()
                .Where(x => x.AttributeType.FullName == typeName && x.ConstructorArguments.Count == 1)
                .Select(x => x.ConstructorArguments[0].Value as string).SingleOrDefault();
            var assemblyVersion = asm.GetName().Version?.ToString();
            var fileVersion = AttributeValue("System.Reflection.AssemblyFileVersionAttribute");
            var informationalVersion = AttributeValue("System.Reflection.AssemblyInformationalVersionAttribute");
            var identityOk = assemblyVersion == a[1] && fileVersion == a[2] && informationalVersion == a[3];
            if (!identityOk) Console.Error.WriteLine($"refcheck: identity is assembly={assemblyVersion ?? "<missing>"}, file={fileVersion ?? "<missing>"}, informational={informationalVersion ?? "<missing>"}; expected assembly={a[1]}, file={a[2]}, informational={a[3]}");
            return identityOk ? 0 : 1;
        }
        if (tfm) {
            var attr = asm.GetCustomAttributesData().SingleOrDefault(x =>
                x.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute");
            var frameworkName = attr?.ConstructorArguments.SingleOrDefault().Value as string;
            if (frameworkName != a[1]) Console.Error.WriteLine($"refcheck: TargetFrameworkAttribute is '{frameworkName ?? "<missing>"}'; expected '{a[1]}'");
            return frameworkName == a[1] ? 0 : 1;
        }
        if (assemblyAttribute) {
            var matches = asm.GetCustomAttributesData().Where(x =>
                x.AttributeType.FullName == a[1] &&
                x.ConstructorArguments.Count == 1 &&
                x.ConstructorArguments[0].ArgumentType.FullName == "System.String" &&
                (x.ConstructorArguments[0].Value as string) == a[2]).ToArray();
            if (matches.Length != 1) Console.Error.WriteLine($"refcheck: found {matches.Length} {a[1]}('{a[2]}') attribute(s); expected exactly one");
            return matches.Length == 1 ? 0 : 1;
        }
        Type[] ts; try { ts = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(t => t != null).ToArray(); }
        var owner = ts.FirstOrDefault(t => t.FullName == a[1]);
        if (owner == null) { Console.Error.WriteLine($"refcheck: type {a[1]} not found"); return 1; }
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        if (!shape) {
            var m = owner.GetMembers(All).FirstOrDefault(x => x.Name == a[2]);
            if (m == null) { Console.Error.WriteLine($"refcheck: {a[1]}.{a[2]} not found"); return 1; }
            return 0;
        }
        // A ctor is named `.ctor`; anything else is a method. Refuse an ambiguous name rather than guessing which
        // overload was meant — the same refusal discipline the reference readers use.
        MethodBase[] cands = a[2] == ".ctor"
            ? owner.GetConstructors(All).Cast<MethodBase>().ToArray()
            : owner.GetMethods(All).Where(x => x.Name == a[2]).Cast<MethodBase>().ToArray();
        if (cands.Length == 0) { Console.Error.WriteLine($"refcheck: {a[1]}.{a[2]} not found"); return 1; }
        if (cands.Length > 1) { Console.Error.WriteLine($"refcheck: {a[1]}.{a[2]} is an overload set ({cands.Length}); shape mode needs one declaration"); return 1; }
        var target = cands[0];
        ParameterInfo parameter;
        if (a[3] == "ret") {
            if (target is not MethodInfo mi) { Console.Error.WriteLine("refcheck: `ret` is not a slot of a constructor"); return 1; }
            parameter = mi.ReturnParameter;
        } else if (a[3].Length > 1 && a[3][0] == 'p' && int.TryParse(a[3].Substring(1), out var pi)) {
            var ps = target.GetParameters();
            if (pi >= ps.Length) { Console.Error.WriteLine($"refcheck: {a[1]}.{a[2]} has {ps.Length} parameter(s), no {a[3]}"); return 1; }
            parameter = ps[pi];
        } else { Console.Error.WriteLine($"refcheck: unknown slot '{a[3]}' (expected `ret` or `pN`)"); return 1; }
        var actual = Render(parameter.ParameterType);
        var carrier = false;
        if (a[5] != "any") {
            using var image = new PEReader(File.OpenRead(parameter.Member.Module.FullyQualifiedName));
            carrier = new MetadataAttributes(MetadataAttributes.ReadImage(image))
                .Slot(MetadataTokens.EntityHandle(parameter.MetadataToken))?.Erased != null;
        }
        var ok = actual == a[4] && (a[5] == "any" || carrier == (a[5] == "1"));
        if (!ok) Console.Error.WriteLine($"refcheck: {a[1]}.{a[2]} slot {a[3]} is [{actual}] carrier={(carrier ? 1 : 0)}; expected [{a[4]}] carrier={a[5]}");
        return ok ? 0 : 1;
    }
}
EOF
}

# The tool is cached across runs, so an existence-only check would keep serving a stale binary after the
# heredocs above change — the same lazy-need_tool staleness that makes a toolchain result meaningless. The
# cache key is a hash of the generated sources, and the whole build happens in a STAGING directory:
#   * a rebuild never writes into the live cache, so a run that fails halfway cannot leave a half-built tool;
#   * the directory and its hash marker are swapped in together, only on success;
#   * a FAILED rebuild removes the marker, so have_refcheck rejects the previous binary instead of accepting
#     a tool that does not match this script.
# have_refcheck re-checks the marker rather than the file's existence, which is what makes that last point hold.
REFCHECK_STAGE="$REFCHECK.stage"
REFCHECK_HASH=""
have_refcheck() { [[ -f "$REFCHECK/bin/refcheck.dll" && "$(cat "$REFCHECK/.srchash" 2>/dev/null)" == "$REFCHECK_HASH" ]]; }

prepare_refcheck() {
	# One preparation per run, even when both dependent shards run together.
	[[ -z "$REFCHECK_HASH" ]] || return 0
	rm -rf "$REFCHECK_STAGE"; mkdir -p "$REFCHECK_STAGE/src"
	gen_refcheck_src "$REFCHECK_STAGE/src"
	# Inspect with the same complete metadata reader as the package being tested.
	unzip -jq "$FEED/DotKt.Toolchain.$VER.nupkg" 'tools/dll2klib/*.dll' -d "$REFCHECK_STAGE/reader" || die "cannot extract packaged reader"
	REFCHECK_HASH="$(
		cat "$REFCHECK_STAGE/src/refcheck.csproj" "$REFCHECK_STAGE/src/Program.cs" "$REFCHECK_STAGE"/reader/*.dll | sha256sum | cut -d' ' -f1
	)"
	if have_refcheck; then
		info "reflection checker cached"
		rm -rf "$REFCHECK_STAGE"
	else
		info "building reflection checker"
		if dotnet build "$REFCHECK_STAGE/src" -c Release -o "$REFCHECK_STAGE/bin" -v q --nologo >"$REFCHECK_STAGE/build.log" 2>&1; then
			rm -rf "$REFCHECK"; mkdir -p "$REFCHECK"
			mv "$REFCHECK_STAGE/src" "$REFCHECK/src"; mv "$REFCHECK_STAGE/bin" "$REFCHECK/bin"
			printf '%s' "$REFCHECK_HASH" > "$REFCHECK/.srchash"
			rm -rf "$REFCHECK_STAGE"
		else
			# Leave nothing usable: a stale binary that does not match these sources must not silently answer.
			# The staging dir stays for its build log — nothing reads the tool from there.
			rm -f "$REFCHECK/.srchash"
			warn "refcheck build failed — the metadata verdict cannot be taken (see ${REFCHECK_STAGE#"$ROOT/"}/build.log)"
		fi
	fi
	case_timing reflection-checker
}

# ---------------------------------------------------------------------------------------------------------
# Case: toolchain-assembly-identity — inspect the CLR executables as shipped in the nupkg, not the build-tree
# copies. Package version and assembly identity are separate metadata surfaces; both are sourced from
# DotKt.Versions.props and must not drift independently (#677).
# ---------------------------------------------------------------------------------------------------------
case_toolchain_assembly_identity() {
	local d="$WS/toolchain-assembly-identity"; mkdir -p "$d"
	local nupkg; nupkg="$(find "$FEED" -maxdepth 1 -name "DotKt.Toolchain.$VER.nupkg" | head -1)"
	[[ -f "$nupkg" ]] || { fail toolchain-assembly-identity "DotKt.Toolchain.$VER.nupkg not packed"; return; }
	if ! have_refcheck; then
		fail toolchain-assembly-identity "the metadata verdict cannot be taken — refcheck did not build"; return
	fi
	if ! unzip -q "$nupkg" \
		"tools/bir2cir/bir2cir.dll" \
		"tools/ilemit/ilemit.dll" \
		"tools/dll2klib/dll2klib.dll" \
		"tools/*/DotKt.Ir.dll" \
		-d "$d"; then
		fail toolchain-assembly-identity "the three CLR tool assemblies are not present at their shipping paths"; return
	fi
	local failures="" missing="" tool dll
	for tool in bir2cir ilemit dll2klib; do
		dll="$d/tools/$tool/$tool.dll"
		if [[ ! -f "$dll" ]]; then
			missing+="$tool: $dll"$'\n'
			continue
		fi
		if ! dotnet "$REFCHECK/bin/refcheck.dll" --assembly-identity \
			"$dll" "$VER_PREFIX.0" "$VER_PREFIX.0" "$VER+kotlin-$KOTLIN_VER" >"$d/$tool.log" 2>&1; then
			failures+="$tool: $(cat "$d/$tool.log")"$'\n'
		fi
		if ! cmp -s "$d/tools/bir2cir/DotKt.Ir.dll" "$d/tools/$tool/DotKt.Ir.dll"; then
			failures+="$tool: missing or inconsistent DotKt.Ir.dll"$'\n'
		fi
	done
	if [[ -n "$missing" ]]; then
		fail toolchain-assembly-identity "CLR tool assemblies are missing from their shipping paths" "$missing"; return
	fi
	if [[ -z "$failures" ]]; then pass toolchain-assembly-identity
	else fail toolchain-assembly-identity "shipped CLR tool release identity mismatch" "$failures"; fi
}

# Inspect each actual shipped .dll without trying to execute the reference image.
case_stdlib_assembly_identity() {
	local d="$WS/stdlib-assembly-identity" dll family
	if ! have_refcheck; then
		fail stdlib-assembly-identity "the metadata verdict cannot be taken — refcheck did not build"; return
	fi
	for family in net8.0 net10.0; do
		mkdir -p "$d/$family"
		if ! unzip -jq "$FEED/DotKt.Toolchain.$VER.nupkg" "tools/stdlib/$family/DotKt.Private.Stdlib.dll" -d "$d/$family" ||
		   ! unzip -jq "$FEED/DotKt.Stdlib.$VER.nupkg" "lib/$family/DotKt.Stdlib.dll" -d "$d/$family"; then
			fail stdlib-assembly-identity "$family stdlib assemblies are missing from their shipping paths"; return
		fi
		for dll in "$d/$family/DotKt.Private.Stdlib.dll" "$d/$family/DotKt.Stdlib.dll"; do
			if ! { dotnet "$REFCHECK/bin/refcheck.dll" --assembly-identity \
				"$dll" 0.10.0.0 "$VER_PREFIX.0" "$VER+kotlin-$KOTLIN_VER" &&
				dotnet "$REFCHECK/bin/refcheck.dll" --assembly-metadata "$dll" \
					KotlinVersion "$KOTLIN_VER" DotKt.Compiler metadata-v1 DotKt.Abi 1 &&
				dotnet "$REFCHECK/bin/refcheck.dll" --tfm "$dll" ".NETCoreApp,Version=v${family#net}"; } >"$dll.log" 2>&1; then
				fail stdlib-assembly-identity "$family $(basename "$dll") identity mismatch" "$(cat "$dll.log")"; return
			fi
		done
		if ! DOTKT_ILVERIFY_RUNTIME_VERSION="${family#net}" bash "$ROOT/tests/run-ilverify.sh" --strict \
			"$d/$family/DotKt.Private.Stdlib.dll" "$d/$family/DotKt.Stdlib.dll" >"$d/$family/ilverify.log" 2>&1; then
			fail stdlib-assembly-identity "$family shipped stdlib verification failed" "$(tail -40 "$d/$family/ilverify.log")"; return
		fi
	done
	pass stdlib-assembly-identity
}

# ---------------------------------------------------------------------------------------------------------
# Case: exe — a plain packaged Exe, build + run.
# ---------------------------------------------------------------------------------------------------------
case_exe() {
	# The punctuation and whitespace are deliberate: response-file parsing must preserve the absolute source path on
	# every host. The net10.0 reference sets are also long enough to trip cmd.exe when passed inline.
	local d="$WS/exe O'Brien response-file"; mkdir -p "$d"; cp "$NUGET_CONFIG" "$d/nuget.config"
	cat > "$d/App.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <RuntimeHostConfigurationOption Include="System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault" Value="false" />
  </ItemGroup>
  <!-- Record the public result without assembling a second classpath. The shell probe compares kotc's input. -->
  <Target Name="AssertDotKtFrontendClasspath"
          BeforeTargets="KotlinCompile"
          DependsOnTargets="DotKtResolveFrontendClasspath">
    <WriteLinesToFile File="\$(IntermediateOutputPath)resolved-frontend-classpath.txt"
                      Lines="@(DotKtResolvedFrontendClasspath->'%(TargetFramework)|%(RuntimeIdentifier)|%(Kind)|%(Identity)|%(SourceAssembly)')"
                      Overwrite="true" />
    <Error Condition="'\$(DotKtKotlinVersion)' != '$KOTLIN_VER'" Text="DotKtKotlinVersion was '\$(DotKtKotlinVersion)', expected '$KOTLIN_VER'." />
  </Target>
  <Target Name="RecordBackendHostReferences" BeforeTargets="DotKtPrepareBackend" DependsOnTargets="DotKtResolveReferenceSets">
    <WriteLinesToFile File="\$(IntermediateOutputPath)backend-host-refs.txt"
                      Lines="@(_DotKtCompileReference->'%(FullPath)')" Overwrite="true" />
    <WriteLinesToFile File="\$(IntermediateOutputPath)backend-host-runtime-refs.txt"
                      Lines="@(_DotKtRuntimeReference->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
EOF
	cat > "$d/App;Response.kt" <<'EOF'
import a.textSize
fun nullableCharSequence(): CharSequence? = null
fun nullableBuilder(value: StringBuilder?): CharSequence? = value
var producerCalls = 0
fun nextBuilder(): StringBuilder? {
    producerCalls += 1
    return StringBuilder().append("once")
}
fun nullableFromCall(): CharSequence? = nextBuilder()
enum class PackagedEntries(val score: Int) { VALUE(7) }
inline fun <reified E : Enum<E>> packagedEntries(): kotlin.enums.EnumEntries<E> = kotlin.enums.enumEntries<E>()
fun main() {
    checkStdlibVersion()
    checkUnsignedPlatformOptIn()
    check(a.One().value() + b.Two().value() + c.Three().value() == "ABC")
    val entries = packagedEntries<PackagedEntries>()
    check(entries[0].score == 7 && entries === PackagedEntries.entries)
    check(packagedEntries<CharCategory>()[0] == CharCategory.UNASSIGNED)
    val value: Any? = nullableCharSequence()
    check(value == null)
    check("abc".textSize == 3)
    fun localText(): CharSequence = "abc"
    val read: () -> CharSequence = ::localText
    check(localText().length == 3 && read().length == 3)
    check(nullableBuilder(null) == null)
    val builder = StringBuilder()
    val live = nullableBuilder(builder)
    builder.append("live")
    check(live === builder && live?.length == 4)
    check(nullableFromCall().toString() == "once")
    check(producerCalls == 1)
    println("packaged exe ok: " + (2 + 3))
}
EOF
	local kotlin_major kotlin_minor kotlin_patch
	IFS=. read -r kotlin_major kotlin_minor kotlin_patch <<< "$KOTLIN_VER"
	cat > "$d/StdlibVersion.kt" <<EOF
fun checkStdlibVersion() {
    val current = KotlinVersion.CURRENT
    check(current.toString() == "$KOTLIN_VER") { "Unexpected KotlinVersion.CURRENT: \$current" }
    check(current.isAtLeast($kotlin_major, $kotlin_minor, $kotlin_patch))
    check(!current.isAtLeast($kotlin_major, $kotlin_minor, $((kotlin_patch + 1))))
}
EOF
	cp "$ROOT/tests/packaged-sdk/fixtures/UnsignedOptIn.kt" "$d/UnsignedOptIn.kt"
	# Neither a message continuation nor a source excerpt may turn into an MSBuild error.
	cat > "$d/Diagnostics.kt" <<'EOF'
@Deprecated("use replacement\nerror: not a second diagnostic") fun old() = "old"
fun warn() {
    val error: String = old()
    println(error)
}
EOF
	# Distinct directories keep these valid source paths even on a case-insensitive filesystem.
	mkdir -p "$d/a" "$d/b" "$d/c"
	printf '%s\n' 'package a' 'class One { fun value() = "A" }' 'val CharSequence.textSize: Int get() = length' > "$d/a/Probe.kt"
	printf '%s\n' 'package b' 'class Two { fun value() = "B" }' > "$d/b/probe.kt"
	# Where the filesystem permits it, also cover case-only source paths in kotc's response file.
	if [[ ! -e "$d/a/probe.kt" ]]; then mv "$d/b/probe.kt" "$d/a/probe.kt"; fi
	printf '%s\n' 'package c' 'class Three { fun value() = "C" }' > "$d/c/Probe__2.kt"
	local expected="packaged exe ok: 5" actual rc=0 manifest_error="" projected_klib=""
	actual="$(run_project "$d" "$d/run.err")" || rc=$?
	projected_klib="$(find "$d/obj/Debug/net10.0/klib" -maxdepth 1 -name '*.klib' -print -quit 2>/dev/null)"
	if (( rc != 0 )); then fail exe "run exit $rc" "$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr ---\n%s' "$expected" "$actual" "$(tail -30 "$d/run.err" 2>/dev/null)")"
	elif grep -q 'ExperimentalUnsignedTypes' "$d/run.build.log"; then
		fail exe "ordinary CLR unsigned arrays still require a source-level opt-in"
	elif [[ ! -s "$d/obj/Debug/net10.0/bir/App;Response.bir.msgpack" ]]; then
		fail exe "expected BIR output missing from the debug-dump regression path"
	elif [[ ! -s "$WS/pkgs/dotkt.toolchain/$VER/tools/stdlib/net10.0/DotKt.Private.Stdlib.dll.links" \
			|| -e "$d/bin/Debug/net10.0/DotKt.Private.Stdlib.dll.links" ]]; then
		fail exe "the stdlib link map must be installed with the compiler only"
	elif [[ -e "$d/obj/Debug/net10.0/bir/KIR@Raw.txt" ]]; then
		fail exe "compiler generated an unused full IR debug dump"
	elif ! manifest_error="$(compare_klib_manifest_versions \
		"$WS/pkgs/dotkt.toolchain/$VER/tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib" "$projected_klib")"; then
		fail exe "projected KLIB manifest does not match the pinned frontend" "$manifest_error"
	elif [[ ! -f "$d/obj/Debug/net10.0/dotkt-backend.stamp" \
		|| ! -s "$WS/pkgs/dotkt.toolchain/$VER/tools/backend/DotKt.Backend.dll" \
		|| ! -s "$d/obj/Debug/net10.0/dotkt-kotc.rsp" \
		|| -e "$d/obj/Debug/net10.0/dotkt-bir2cir.rsp" \
		|| -e "$d/obj/Debug/net10.0/dotkt-ilemit.rsp" \
		|| -e "$d/obj/Debug/net10.0/dotkt-cir-outputs.txt" \
		|| -n "$(find "$d/obj/Debug/net10.0" -name '*.cir.*' -print -quit)" ]]; then
		fail exe "default SDK build must finish the hosted backend without response files or a CIR export"
	elif (( $(wc -c < "$d/obj/Debug/net10.0/dotkt-kotc.rsp") <= 8191 )); then
		fail exe "the kotc response-file fixture no longer exceeds cmd.exe's 8191-character limit"
	elif ! grep -qx -- '-classpath' "$d/obj/Debug/net10.0/dotkt-kotc.rsp"; then
		fail exe "kotc response file did not carry the frontend classpath option"
	elif ! grep -qx -- '-Xklib-zip-file-accessor-cache-limit=256' "$d/obj/Debug/net10.0/dotkt-kotc.rsp"; then
		fail exe "kotc response file did not carry the SDK KLIB cache limit"
	elif [[ ! -s "$d/obj/Debug/net10.0/backend-host-refs.txt" \
		|| ! -s "$d/obj/Debug/net10.0/backend-host-runtime-refs.txt" ]]; then
		fail exe "resolved compile/runtime references were not recorded for CLI parity"
	elif ! grep -q 'App;Response.kt' "$d/obj/Debug/net10.0/dotkt-kotc.rsp"; then
		fail exe "packaged response file lost the punctuation-containing source path"
	elif grep -Eq 'kotc(\.bat)?"? .* -classpath |bir2cir\.dll" .*--compile-refs|ilemit\.dll" .*--(compile|runtime)-refs' "$d/run.build.log"; then
		fail exe "a packaged compiler tool still received its generated argument set inline"
	elif ! python3 "$ROOT/tests/packaged-sdk/assert-frontend-classpath.py" "$d" \
			"$d/obj/Debug/net10.0/resolved-frontend-classpath.txt" net10.0 "$d/obj/Debug/net10.0/dotkt-kotc.rsp" >"$d/classpath.log" 2>&1; then
		fail exe "returned classpath differs from compiler arguments" "$(cat "$d/classpath.log")"
	elif [[ "$actual" == "$expected" ]]; then pass exe
	else fail exe "output mismatch" "$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"; fi

	local tools="$WS/pkgs/dotkt.toolchain/$VER/tools" hosted="$WS/backend-host/host"
	local obj="$d/obj/Debug/net10.0" bin="$d/bin/Debug/net10.0"
	if dotnet run --project "$ROOT/tests/ir/backend-host/BackendHost.csproj" -c Release --no-launch-profile \
		--artifacts-path "$WS/backend-host-build" \
		-p:DotKtBir2CirPath="$tools/bir2cir/bir2cir.dll" -p:DotKtIlEmitPath="$tools/ilemit/ilemit.dll" \
		-- "$obj/bir" "$obj/backend-host-refs.txt" "$obj/backend-host-runtime-refs.txt" \
			"$WS/backend-host" "$tools/ilemit/ilemit.dll" ".NETCoreApp,Version=v10.0" >"$d/backend-host.log" 2>&1 \
		&& cp "$bin/DotKt.Stdlib.dll" "$hosted/" \
		&& cp "$bin/App.runtimeconfig.json" "$hosted/HostedProbe.runtimeconfig.json" \
		&& [[ "$(dotnet "$hosted/HostedProbe.dll" 2>>"$d/backend-host.log")" == "$expected" ]] \
		&& bash "$ROOT/tests/run-ilverify.sh" "$hosted/HostedProbe.dll" >>"$d/backend-host.log" 2>&1; then
		pass backend-host
	else fail backend-host "hosted emission, runtime or IL verification failed for the packaged SDK" "$(tail -30 "$d/backend-host.log")"; fi

	# Quiet output contains MSBuild's parsed events, not the compiler's raw stderr.
	echo 'class C { override fun Post() {} }' > "$d/Broken.kt"
	if (cd "$d" && dotnet build --no-restore -v:q -tl:off -clp:NoSummary) \
		>"$d/diagnostics.log" 2>&1; then
		fail diagnostics "build succeeded despite an invalid override"
	elif ! grep -Fq 'Diagnostics.kt(3,25): warning DEPRECATION:' "$d/run.build.log" \
		|| ! grep -Fq "Broken.kt(1,11): error NOTHING_TO_OVERRIDE: 'Post' overrides nothing." "$d/diagnostics.log"; then
		fail diagnostics "MSBuild did not preserve Kotlin diagnostic codes and locations" "$(tail -20 "$d/diagnostics.log")"
	else pass diagnostics; fi

	# The hosted backend reports typed lowering diagnostics directly to MSBuild.
	mv "$d/Broken.kt" "$d/Broken.disabled"
	cp "$ROOT/tests/compile-fail/PInvokeUnsupportedType.kt" "$d/"
	if (cd "$d" && dotnet build --no-restore -v:q -tl:off -clp:NoSummary) \
		>"$d/backend-diagnostics.log" 2>&1; then
		fail backend-diagnostics "hosted build succeeded despite an unsupported P/Invoke"
	elif ! grep -F 'PInvokeUnsupportedType.kt(4,' "$d/backend-diagnostics.log" \
		| grep -F "error DOTKTPINVOKE001: P/Invoke 'unsupportedPInvoke' string return requires an explicit CharSet or MarshalAs encoding" >/dev/null \
		|| [[ -e "$obj/dotkt-backend.stamp" ]]; then
		fail backend-diagnostics "hosted lowering lost the source diagnostic or reported success" \
			"$(tail -20 "$d/backend-diagnostics.log")"
	else pass backend-diagnostics; fi
}

# ---------------------------------------------------------------------------------------------------------
# Case: multi-target-klib-references — the cross-targeting asset aggregates entire inner classpaths,
# even when multiple TFMs share the same stdlib.
# ---------------------------------------------------------------------------------------------------------
case_multitarget_klib_references() {
	local d="$WS/multitarget-klib-references"; mkdir -p "$d"; cp "$NUGET_CONFIG" "$d/nuget.config"
	mkdir -p "$d/ref-src" "$d/refs"
	cat > "$d/ref-src/OuterOnlyReference.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>OuterOnlyReference</AssemblyName>
  </PropertyGroup>
</Project>
EOF
	cat > "$d/ref-src/OuterOnlyReference.cs" <<'EOF'
public sealed class OuterOnlyReferenceType { }
EOF
	if ! dotnet build "$d/ref-src/OuterOnlyReference.csproj" -c Release -o "$d/refs" -v q --nologo >"$d/ref-build.log" 2>&1; then
		fail multi-target-klib-references "conditional reference build failed" "$(tail -30 "$d/ref-build.log")"; return
	fi
	cat > "$d/App.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks>
    <DotKtCirFormat>msgpack</DotKtCirFormat>
    <Nullable>disable</Nullable>
  </PropertyGroup>
  <!-- Deliberately give only one inner build a custom reference. This proves the outer target aggregates each
       TFM's actual resolved universe instead of duplicating one synthetic set with different TFM metadata. -->
  <ItemGroup Condition="'\$(TargetFramework)' == 'net10.0' and '\$(IncludeOuterReference)' != 'false'">
    <Reference Include="OuterOnlyReference">
      <HintPath>$d/refs/OuterOnlyReference.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
  <ItemGroup>
    <KotlinCompile Remove="Net10Only.kt" Condition="'\$(TargetFramework)' != 'net10.0'" />
    <!-- Consumer fixtures live below this scratch producer directory but are separate projects. -->
    <KotlinCompile Remove="dotkt-consumer/**/*.kt" />
  </ItemGroup>
  <Target Name="AssertDotKtMultiTargetKlibReferences">
    <!-- Consume TargetOutputs directly so this probe pins the public outer target's Returns contract. -->
    <CallTarget Targets="DotKtResolveFrontendClasspath">
      <Output TaskParameter="TargetOutputs" ItemName="_ReturnedFrontendClasspath" />
    </CallTarget>
    <ItemGroup>
      <_ReturnedStdlib Include="@(_ReturnedFrontendClasspath)" Condition="'%(Kind)' == 'Stdlib'" />
      <_Net10ConditionalReference Include="@(_ReturnedFrontendClasspath)"
                                  Condition="'%(TargetFramework)' == 'net10.0' and '%(Filename)' == 'OuterOnlyReference'" />
      <_UnexpectedWindowsConditionalReference Include="@(_ReturnedFrontendClasspath)"
                                              Condition="'%(TargetFramework)' == 'net10.0-windows' and '%(Filename)' == 'OuterOnlyReference'" />
    </ItemGroup>
    <Error Condition="'@(_ReturnedStdlib->Count())' != '2' or '@(_ReturnedStdlib->Distinct()->Count())' != '1'"
           Text="The same frontend stdlib path must be returned for both inner builds: @(_ReturnedStdlib)." />
    <Error Condition="'@(_Net10ConditionalReference)' == ''" Text="The net10.0-only reference was not returned for net10.0." />
    <Error Condition="'@(_UnexpectedWindowsConditionalReference)' != ''" Text="The net10.0-only reference leaked into net10.0-windows." />
    <Error Condition="'\$(_DotKtFrontendStdlibKlib)' != '' or '\$(_DotKtStdlibRefAsm)' != ''"
           Text="TFM-specific stdlib properties leaked into the outer build." />
    <WriteLinesToFile File="$d/resolved.txt"
                      Lines="@(_ReturnedFrontendClasspath->'%(TargetFramework)|%(RuntimeIdentifier)|%(Kind)|%(Identity)|%(SourceAssembly)')"
                      Overwrite="true" />
  </Target>
</Project>
EOF
	cat > "$d/App.kt" <<'EOF'
class MultiTargetApi {
    fun message(): String = "multi-target-ok"
}
EOF
	cat > "$d/Net10Only.kt" <<'EOF'
class Net10OnlyApi {
    fun reference(): String = OuterOnlyReferenceType().toString()
}
EOF
	local unsupported="$d/unsupported"; mkdir -p "$unsupported"
	cat > "$unsupported/Unsupported.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup><TargetFramework>net7.0</TargetFramework></PropertyGroup>
</Project>
EOF
	if dotnet restore "$unsupported/Unsupported.ktproj" --configfile "$d/nuget.config" -v q --nologo \
			>"$unsupported/restore.log" 2>&1; then
		fail multi-target-klib-references "unsupported target framework unexpectedly restored"; return
	fi
	if ! grep -Eq "NU1202: Package DotKt.Stdlib .* is not compatible with net7\\.0" \
			"$unsupported/restore.log"; then
		fail multi-target-klib-references "unsupported target framework lacked the expected early compatibility diagnostic" \
			"$(tail -30 "$unsupported/restore.log")"; return
	fi
	cat > "$unsupported/OptOut.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <KotlinClrStdlibRef>false</KotlinClrStdlibRef>
  </PropertyGroup>
  <!-- Restore through an installed/supported reference pack, then make only the build-time SDK capability fact
       incompatible. This reaches DotKt's own diagnostic without depending on an online older targeting pack. -->
  <Target Name="ForceUnsupportedIdentifier" BeforeTargets="DotKtValidateTargetFramework">
    <PropertyGroup><TargetFrameworkIdentifier>.NETFramework</TargetFrameworkIdentifier></PropertyGroup>
  </Target>
</Project>
EOF
	if ! dotnet restore "$unsupported/OptOut.ktproj" --configfile "$d/nuget.config" -v q --nologo \
			>"$unsupported/optout-restore.log" 2>&1; then
		fail multi-target-klib-references "stdlib-opt-out unsupported-TFM probe did not restore" \
			"$(tail -30 "$unsupported/optout-restore.log")"; return
	fi
	if dotnet build "$unsupported/OptOut.ktproj" --no-restore -v q --nologo \
			>"$unsupported/optout-build.log" 2>&1 \
		|| ! grep -q "DOTKTSDK001" "$unsupported/optout-build.log"; then
		fail multi-target-klib-references "SDK-owned unsupported-TFM diagnostic was absent when stdlib was disabled" \
			"$(tail -30 "$unsupported/optout-build.log")"; return
	fi
	if ! dotnet restore "$d/App.ktproj" --configfile "$d/nuget.config" -v q --nologo >"$d/restore.log" 2>&1; then
		fail multi-target-klib-references "restore failed" "$(tail -30 "$d/restore.log")"; return
	fi
	if ! dotnet msbuild "$d/App.ktproj" -t:AssertDotKtMultiTargetKlibReferences -v q --nologo >"$d/resolve.log" 2>&1; then
		fail multi-target-klib-references "outer target failed" "$(tail -40 "$d/resolve.log")"; return
	fi
	if [[ ! -s "$d/resolved.txt" ]] \
		|| ! grep -q "^net10\\.0||Reference|$d/obj/Debug/net10\\.0/klib/" "$d/resolved.txt" \
		|| ! grep -q "^net10\\.0-windows||Reference|$d/obj/Debug/net10\\.0-windows/klib/" "$d/resolved.txt"; then
		fail multi-target-klib-references "outer target did not preserve TFM-specific KLIB paths" "$(cat "$d/resolved.txt" 2>/dev/null)"; return
	fi
	if ! dotnet build "$d/App.ktproj" --no-restore -m -v q --nologo >"$d/build.log" 2>&1; then
		fail multi-target-klib-references "parallel multi-target build failed" "$(tail -60 "$d/build.log")"; return
	fi
	local net10_obj="$d/obj/Debug/net10.0" windows_obj="$d/obj/Debug/net10.0-windows"
	local net10_dll="$d/bin/Debug/net10.0/App.dll" windows_dll="$d/bin/Debug/net10.0-windows/App.dll"
	local selected_outer_references=()
	mapfile -t selected_outer_references < <(grep '/OuterOnlyReference\.dll$' "$net10_obj/dotkt-reference-klibs.rsp")
	if (( ${#selected_outer_references[@]} != 1 )) \
		|| ! grep -Fxq "net10.0||Reference|$net10_obj/klib/OuterOnlyReference.klib|${selected_outer_references[0]}" "$d/resolved.txt"; then
		fail multi-target-klib-references "the conditional KLIB did not retain the DLL selected for projection"; return
	fi
	if ! python3 "$ROOT/tests/packaged-sdk/assert-frontend-classpath.py" "$d" "$d/resolved.txt" \
			net10.0 "$net10_obj/dotkt-kotc.rsp" net10.0-windows "$windows_obj/dotkt-kotc.rsp" >"$d/classpath.log" 2>&1; then
		fail multi-target-klib-references "returned classpaths differ from compiler arguments" "$(cat "$d/classpath.log")"; return
	fi
	if [[ ! -f "$net10_dll" || ! -f "$windows_dll" \
		|| ! -f "$net10_obj/bir/Net10Only.bir.msgpack" \
		|| -e "$windows_obj/bir/Net10Only.bir.msgpack" \
		|| ! -f "$net10_obj/cir/Net10Only.cir.msgpack" \
		|| -e "$windows_obj/cir/Net10Only.cir.msgpack" ]]; then
		fail multi-target-klib-references "TFM inner builds did not isolate conditional source/BIR/CIR/output state"; return
	fi
	if ! have_refcheck; then
		fail multi-target-klib-references "the metadata verdict cannot be taken — refcheck did not build"; return
	fi
	if ! dotnet "$REFCHECK/bin/refcheck.dll" --tfm "$net10_dll" ".NETCoreApp,Version=v10.0" \
			>"$d/net10-tfm.log" 2>&1 \
		|| ! dotnet "$REFCHECK/bin/refcheck.dll" --tfm "$windows_dll" ".NETCoreApp,Version=v10.0" \
			>"$d/windows-tfm.log" 2>&1; then
		fail multi-target-klib-references "one emitted assembly has the wrong TargetFrameworkAttribute" \
			"$(cat "$d/net10-tfm.log" "$d/windows-tfm.log")"; return
	fi
	if ! dotnet "$REFCHECK/bin/refcheck.dll" --assembly-attribute "$windows_dll" \
			"System.Runtime.Versioning.TargetPlatformAttribute" "Windows7.0" >"$d/windows-platform.log" 2>&1 \
		|| ! dotnet "$REFCHECK/bin/refcheck.dll" --assembly-attribute "$windows_dll" \
			"System.Runtime.Versioning.SupportedOSPlatformAttribute" "Windows7.0" >"$d/windows-supported.log" 2>&1; then
		fail multi-target-klib-references "platform-qualified output lost its SDK platform attributes" \
			"$(cat "$d/windows-platform.log" "$d/windows-supported.log")"; return
	fi
	if dotnet "$REFCHECK/bin/refcheck.dll" --assembly-attribute "$net10_dll" \
			"System.Runtime.Versioning.TargetPlatformAttribute" "Windows7.0" >"$d/net10-platform.log" 2>&1 \
		|| dotnet "$REFCHECK/bin/refcheck.dll" --assembly-attribute "$net10_dll" \
			"System.Runtime.Versioning.SupportedOSPlatformAttribute" "Windows7.0" >"$d/net10-supported.log" 2>&1; then
		fail multi-target-klib-references "Windows platform attributes leaked into the plain net10.0 output"; return
	fi
	if ! dotnet "$REFCHECK/bin/refcheck.dll" "$net10_dll" "Net10OnlyApi" "reference" \
			>"$d/net10-api.log" 2>&1; then
		fail multi-target-klib-references "net10.0 output lost its target-only API" "$(cat "$d/net10-api.log")"; return
	fi
	if dotnet "$REFCHECK/bin/refcheck.dll" "$windows_dll" "Net10OnlyApi" "reference" \
			>"$d/windows-api.log" 2>&1; then
		fail multi-target-klib-references "target-only API leaked into the net10.0-windows output"; return
	fi

	# A plain C# multi-targeting consumer must select the producer output for its own inner TFM. The net10.0-only
	# source additionally proves that a target-specific declaration is visible in that graph without leaking into
	# the net10.0-windows compilation.
	local cs="$d/csharp-consumer"; mkdir -p "$cs"
	cat > "$cs/CsConsumer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="../App.ktproj" /></ItemGroup>
  <ItemGroup>
    <Compile Remove="Net10OnlyConsumer.cs" />
    <Compile Include="Net10OnlyConsumer.cs" Condition="'$(TargetFramework)' == 'net10.0'" />
  </ItemGroup>
  <Target Name="CaptureProducerReference" BeforeTargets="CoreCompile" DependsOnTargets="ResolveReferences">
    <ItemGroup>
      <_ProducerReference Include="@(ReferencePath)" Condition="'%(Filename)' == 'App'" />
    </ItemGroup>
    <WriteLinesToFile File="$(IntermediateOutputPath)producer-reference.txt"
                      Lines="@(_ProducerReference->'%(FullPath)')" Overwrite="true" />
  </Target>
</Project>
EOF
	cat > "$cs/Program.cs" <<'EOF'
using System;
Console.WriteLine(new MultiTargetApi().message());
EOF
	cat > "$cs/Net10OnlyConsumer.cs" <<'EOF'
static class Net10OnlyConsumer {
    internal static string Probe() => new Net10OnlyApi().reference();
}
EOF
	if ! dotnet restore "$cs/CsConsumer.csproj" --configfile "$d/nuget.config" -v q --nologo >"$cs/restore.log" 2>&1 \
		|| ! dotnet build "$cs/CsConsumer.csproj" --no-restore -v q --nologo >"$cs/build.log" 2>&1; then
		fail multi-target-klib-references "C# multi-target consumer failed" \
			"$(tail -50 "$cs/restore.log" "$cs/build.log")"; return
	fi

	# A DotKt consumer exercises the other direction: each inner build must generate/use the KLIB belonging to the
	# matching producer assembly. Its conditional source resolves the target-only Kotlin declaration as well.
	local kt="$d/dotkt-consumer"; mkdir -p "$kt"
	cat > "$kt/DotKtConsumer.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks>
    <Nullable>disable</Nullable>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="../App.ktproj" /></ItemGroup>
  <ItemGroup>
    <KotlinCompile Remove="Net10OnlyConsumer.kt" />
    <KotlinCompile Include="Net10OnlyConsumer.kt" Condition="'\$(TargetFramework)' == 'net10.0'" />
  </ItemGroup>
</Project>
EOF
	cat > "$kt/Main.kt" <<'EOF'
fun main() { println(MultiTargetApi().message()) }
EOF
	cat > "$kt/Net10OnlyConsumer.kt" <<'EOF'
fun net10OnlyConsumerProbe(): String = Net10OnlyApi().reference()
EOF
	if ! dotnet restore "$kt/DotKtConsumer.ktproj" --configfile "$d/nuget.config" -v q --nologo >"$kt/restore.log" 2>&1 \
		|| ! dotnet build "$kt/DotKtConsumer.ktproj" --no-restore -v q --nologo >"$kt/build.log" 2>&1; then
		fail multi-target-klib-references "DotKt multi-target consumer failed" \
			"$(tail -n 60 "$kt/restore.log" "$kt/build.log")"; return
	fi
	local cs_net10_ref="$cs/obj/Debug/net10.0/producer-reference.txt"
	local cs_windows_ref="$cs/obj/Debug/net10.0-windows/producer-reference.txt"
	local kt_net10_rsp="$kt/obj/Debug/net10.0/dotkt-reference-klibs.rsp"
	local kt_windows_rsp="$kt/obj/Debug/net10.0-windows/dotkt-reference-klibs.rsp"
	if ! grep -Fxq "$net10_dll" "$cs_net10_ref" \
		|| ! grep -Fxq "$windows_dll" "$cs_windows_ref" \
		|| grep -Fxq "$windows_dll" "$cs_net10_ref" \
		|| grep -Fxq "$net10_dll" "$cs_windows_ref" \
		|| ! grep -Fxq "$net10_dll" "$kt_net10_rsp" \
		|| ! grep -Fxq "$windows_dll" "$kt_windows_rsp" \
		|| grep -Fxq "$windows_dll" "$kt_net10_rsp" \
		|| grep -Fxq "$net10_dll" "$kt_windows_rsp"; then
		fail multi-target-klib-references "a consumer inner build selected the producer output from the wrong TFM"; return
	fi

	local cs_net10="$cs/bin/Debug/net10.0/CsConsumer.dll"
	local cs_windows="$cs/bin/Debug/net10.0-windows/CsConsumer.dll"
	local kt_net10="$kt/bin/Debug/net10.0/DotKtConsumer.dll"
	local kt_windows="$kt/bin/Debug/net10.0-windows/DotKtConsumer.dll"
	local output actual
	for output in "$cs_net10" "$cs_windows" "$kt_net10" "$kt_windows"; do
		if [[ ! -f "$output" ]]; then
			fail multi-target-klib-references "consumer output is missing: $output"; return
		fi
		actual="$(dotnet "$output")"
		if [[ "$actual" != "multi-target-ok" ]]; then
			fail multi-target-klib-references "consumer runtime smoke failed: $output" "$actual"; return
		fi
	done
	# OuterOnlyReference is intentionally non-copy-local, but ILVerify still needs it as a resolution scope. Stage it
	# beside the one assembly that references it for the verification call, then restore the tested output layout.
	local staged_outer_reference="$(dirname "$net10_dll")/OuterOnlyReference.dll"
	cp "$d/refs/OuterOnlyReference.dll" "$staged_outer_reference"
	if ! bash "$ROOT/tests/run-ilverify.sh" "$net10_dll" "$windows_dll" "$kt_net10" "$kt_windows" \
			>"$d/ilverify.log" 2>&1; then
		rm -f "$staged_outer_reference"
		fail multi-target-klib-references "multi-target DotKt assemblies failed ILVerify" \
			"$(tail -50 "$d/ilverify.log")"; return
	fi
	rm -f "$staged_outer_reference"

	# A second outer build must be a true no-op for both inner compiler pipelines. Deleting a source selected by
	# only one TFM must then invalidate exactly that inner build, remove its stale BIR/CIR, and leave the sibling
	# TFM's stamps untouched.
	local net10_bir_stamp="$net10_obj/bir/.stamp" windows_bir_stamp="$windows_obj/bir/.stamp"
	local net10_cir_stamp="$net10_obj/dotkt-backend.stamp" windows_cir_stamp="$windows_obj/dotkt-backend.stamp"
	local before_net10_bir before_windows_bir before_net10_cir before_windows_cir before_net10_dll before_windows_dll
	before_net10_bir="$(stat -c %y "$net10_bir_stamp")"
	before_windows_bir="$(stat -c %y "$windows_bir_stamp")"
	before_net10_cir="$(stat -c %y "$net10_cir_stamp")"
	before_windows_cir="$(stat -c %y "$windows_cir_stamp")"
	before_net10_dll="$(stat -c %y "$net10_dll")"
	before_windows_dll="$(stat -c %y "$windows_dll")"
	if ! dotnet build "$d/App.ktproj" --no-restore -m -v q --nologo >"$d/noop.log" 2>&1; then
		fail multi-target-klib-references "multi-target no-op build failed" "$(tail -40 "$d/noop.log")"; return
	fi
	if [[ "$(stat -c %y "$net10_bir_stamp")" != "$before_net10_bir" \
		|| "$(stat -c %y "$windows_bir_stamp")" != "$before_windows_bir" \
		|| "$(stat -c %y "$net10_cir_stamp")" != "$before_net10_cir" \
		|| "$(stat -c %y "$windows_cir_stamp")" != "$before_windows_cir" \
		|| "$(stat -c %y "$net10_dll")" != "$before_net10_dll" \
		|| "$(stat -c %y "$windows_dll")" != "$before_windows_dll" ]]; then
		fail multi-target-klib-references "unchanged outer build recompiled an inner compiler pipeline"; return
	fi
	rm "$d/Net10Only.kt"
	if ! dotnet build "$d/App.ktproj" --no-restore -m -v q --nologo >"$d/delete.log" 2>&1; then
		fail multi-target-klib-references "target-specific source deletion rebuild failed" \
			"$(tail -50 "$d/delete.log")"; return
	fi
	if [[ -e "$net10_obj/bir/Net10Only.bir.msgpack" || -e "$net10_obj/cir/Net10Only.cir.msgpack" \
		|| "$(stat -c %y "$net10_bir_stamp")" == "$before_net10_bir" \
		|| "$(stat -c %y "$net10_cir_stamp")" == "$before_net10_cir" \
		|| "$(stat -c %y "$windows_bir_stamp")" != "$before_windows_bir" \
		|| "$(stat -c %y "$windows_cir_stamp")" != "$before_windows_cir" ]]; then
		fail multi-target-klib-references "source deletion was stale or invalidated the wrong TFM"; return
	fi
	local after_source_net10_bir after_source_windows_bir after_source_net10_cir after_source_windows_cir
	after_source_net10_bir="$(stat -c %y "$net10_bir_stamp")"
	after_source_windows_bir="$(stat -c %y "$windows_bir_stamp")"
	after_source_net10_cir="$(stat -c %y "$net10_cir_stamp")"
	after_source_windows_cir="$(stat -c %y "$windows_cir_stamp")"
	if ! dotnet build "$d/App.ktproj" --no-restore -m -p:IncludeOuterReference=false -v q --nologo \
			>"$d/reference-delete.log" 2>&1; then
		fail multi-target-klib-references "target-specific reference deletion rebuild failed" \
			"$(tail -50 "$d/reference-delete.log")"; return
	fi
	if grep -q "OuterOnlyReference" "$net10_obj/dotkt-reference-klibs.rsp" \
		|| grep -q "OuterOnlyReference" "$net10_obj/dotkt-kotc.rsp"; then
		fail multi-target-klib-references "removed reference remained in a frontend input manifest"; return
	fi
	if [[ "$(stat -c %y "$net10_bir_stamp")" == "$after_source_net10_bir" \
		|| "$(stat -c %y "$net10_cir_stamp")" == "$after_source_net10_cir" \
		|| "$(stat -c %y "$windows_bir_stamp")" != "$after_source_windows_bir" \
		|| "$(stat -c %y "$windows_cir_stamp")" != "$after_source_windows_cir" ]]; then
		fail multi-target-klib-references "reference deletion was stale or invalidated the wrong TFM"; return
	fi
	local before_empty_net10_bir before_empty_windows_bir
	before_empty_net10_bir="$(stat -c %y "$net10_bir_stamp")"
	before_empty_windows_bir="$(stat -c %y "$windows_bir_stamp")"
	rm "$d/App.kt"
	if ! dotnet build "$d/App.ktproj" --no-restore -m -p:IncludeOuterReference=false -v q --nologo \
			>"$d/delete-final-source.log" 2>&1; then
		fail multi-target-klib-references "final-source deletion rebuild failed" \
			"$(tail -50 "$d/delete-final-source.log")"; return
	fi
	if [[ -e "$net10_obj/bir/App.bir.msgpack" || -e "$windows_obj/bir/App.bir.msgpack" \
		|| -e "$net10_obj/cir/App.cir.msgpack" || -e "$windows_obj/cir/App.cir.msgpack" \
		|| "$(stat -c %y "$net10_bir_stamp")" == "$before_empty_net10_bir" \
		|| "$(stat -c %y "$windows_bir_stamp")" == "$before_empty_windows_bir" \
		|| ! -f "$net10_dll" || ! -f "$windows_dll" ]]; then
		fail multi-target-klib-references "final-source deletion preserved stale compiler state or lost the output"; return
	fi
	if dotnet "$REFCHECK/bin/refcheck.dll" "$net10_dll" "MultiTargetApi" "message" >"$d/net10-empty.log" 2>&1 \
		|| dotnet "$REFCHECK/bin/refcheck.dll" "$windows_dll" "MultiTargetApi" "message" >"$d/windows-empty.log" 2>&1; then
		fail multi-target-klib-references "final-source deletion preserved a stale public API"; return
	fi
	pass multi-target-klib-references
}

# ---------------------------------------------------------------------------------------------------------
# Case: library — the #132-general reproducer. A `Library` that PackageReferences a SECOND DotKt library
# (packed as its own nupkg) and calls into it. Runtime binding must work even without copying the packages.
# ---------------------------------------------------------------------------------------------------------
case_library() {
	# (a) build the second DotKt library.
	local lib="$WS/lib"; mkdir -p "$lib"; cp "$NUGET_CONFIG" "$lib/nuget.config"
	cat > "$lib/MyDotKtLib.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
</Project>
EOF
	cat > "$lib/lib.kt" <<'EOF'
package mylib
fun libValue(): Int = 42
class Doubler { fun twice(n: Int): Int = n * 2 }
EOF
	if ! (cd "$lib" && dotnet build -v q --nologo >"$lib/build.log" 2>&1); then
		fail library "second-library build failed" "$(tail -20 "$lib/build.log")"; return
	fi
	local libdll; libdll="$(find "$lib/bin" -name 'MyDotKtLib.dll' | head -1)"
	[[ -f "$libdll" ]] || { fail library "second-library dll not emitted"; return; }
	[[ -f "${libdll%/*}/DotKt.Stdlib.dll" ]] || { fail library "default library build stopped copying its runtime dependency"; return; }

	# (b) pack the emitted dll as a NuGet package into the fixture feed. Build-time only; it lives under $WS, so NuGet's
	#     upward config walk picks up the isolated nuget.config just like the scenarios do.
	local pw="$WS/packwrap"; mkdir -p "$pw"
	cat > "$pw/PackWrap.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <PackageId>MyDotKtLib</PackageId>
    <Version>$VER</Version>
    <NoWarn>NU5128;NU5127</NoWarn>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <None Include="$libdll" Pack="true" PackagePath="lib/net10.0/" />
  </ItemGroup>
</Project>
EOF
	if ! (cd "$pw" && dotnet pack -o "$FIXTURE_FEED" -v q --nologo >"$pw/pack.log" 2>&1); then
		fail library "packing the second library failed" "$(tail -20 "$pw/pack.log")"; return
	fi
	# The consumer restores it fresh into the isolated packages folder (nothing cached there yet).
	rm -rf "$WS/pkgs/mydotktlib"

	# (c) the consuming Library — PackageReference into the packed second library.
	local con="$WS/consumer"; mkdir -p "$con"; cp "$NUGET_CONFIG" "$con/nuget.config"
	cat > "$con/Consumer.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="MyDotKtLib" Version="$VER" />
  </ItemGroup>
</Project>
EOF
	cat > "$con/consumer.kt" <<'EOF'
package consumer
import mylib.libValue
import mylib.Doubler
fun compute(): Int = libValue() + Doubler().twice(10)
fun joined(): String = listOf("a", "b").joinToString("\n")
EOF
	if ! (cd "$con" && dotnet build -v q --nologo >"$con/build.log" 2>&1); then
		fail library "consumer Library build failed" "$(tail -25 "$con/build.log")"; return
	fi
	local condll; condll="$(find "$con/bin" -name 'Consumer.dll' | head -1)"
	[[ -f "$condll" ]] || { fail library "consumer dll not emitted"; return; }
	local outdir="${condll%/*}" runtime_refs
	runtime_refs="$(sed -n 's/^runtime-ref=//p' "$con/obj/Debug/net10.0/dotkt-backend-inputs.txt")"
	if [[ "$runtime_refs" != *MyDotKtLib.dll* || "$runtime_refs" != *DotKt.Stdlib.dll* ||
	      "$runtime_refs" == *DotKt.Private.Stdlib.dll* || -e "$outdir/MyDotKtLib.dll" || -e "$outdir/DotKt.Stdlib.dll" ]]; then
		fail library "emit-time runtime references must be independent of output copying" "$runtime_refs"; return
	fi
	# Query only asset resolution: both copy policies must select the same single runtime conflict winner.
	local conflicts="$WS/conflict-assets" mode
	mkdir -p "$conflicts/a" "$conflicts/b"
	cp "$libdll" "$conflicts/a/Equal.dll"; cp "$libdll" "$conflicts/b/Equal.dll"
	for mode in true false; do
		if ! (cd "$con" && dotnet msbuild Consumer.ktproj -nologo -t:DotKtResolveReferenceSets \
			-p:CopyLocalLockFileAssemblies="$mode" -p:ConflictDirectory="$conflicts" \
			-p:CustomAfterMicrosoftCommonTargets="$ROOT/tests/packaged-sdk/fixtures/EqualRuntimeAssets.targets" \
			-getItem:_DotKtRuntimeReference > "$conflicts/$mode.json"); then
			fail library "runtime asset resolution failed with copying $mode"; return
		fi
	done
	if ! python3 - "$conflicts" <<'PY'
import json, pathlib, sys
def winners(mode):
    assets = json.loads((pathlib.Path(sys.argv[1]) / (mode + ".json")).read_text())["Items"]["_DotKtRuntimeReference"]
    return [a["FullPath"] for a in assets if a["Filename"] == "Equal"]
a, b = winners("true"), winners("false")
if len(a) != 1 or a != b:
    sys.exit(f"runtime conflict winners differ: {a} vs {b}")
PY
	then fail library "emit-time conflict selection differs by copy policy"; return; fi
	# The emitted dll must declare the call — proves the cross-package reference resolved through bir2cir+ilemit.
	if [[ -x "$REFCHECK/bin/refcheck" || -f "$REFCHECK/bin/refcheck.dll" ]]; then
		if ! dotnet "$REFCHECK/bin/refcheck.dll" "$condll" "consumer.ConsumerKt" "compute" "$libdll" >"$con/refcheck.log" 2>&1; then
			fail library "emitted Consumer.dll missing consumer.ConsumerKt.compute" "$(cat "$con/refcheck.log")"; return
		fi
	fi
	pass library
}

# Case: central-package-management — reuse MyDotKtLib from the library case. Only the user dependency
# belongs in Directory.Packages.props. The SDK selects its matching Toolchain and Stdlib versions.
case_central_package_management() {
	local d="$WS/central-package-management"; mkdir -p "$d"; cp "$NUGET_CONFIG" "$d/nuget.config"
	cat > "$d/Directory.Packages.props" <<EOF
<Project>
  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup><PackageVersion Include="MyDotKtLib" Version="$VER" /></ItemGroup>
</Project>
EOF
	cat > "$d/CentralPackages.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="MyDotKtLib" /></ItemGroup>
</Project>
EOF
	if ! (cd "$d" && dotnet restore -v q) >"$d/restore.log" 2>&1; then
		fail central-package-management "restore failed" "$(tail -25 "$d/restore.log")"; return
	fi
	if ! python3 - "$d/obj/project.assets.json" "$VER" >"$d/assets.log" 2>&1 <<'PY'
import json, pathlib, sys

assets = json.loads(pathlib.Path(sys.argv[1]).read_text())
if not assets["project"]["restore"].get("centralPackageVersionsManagementEnabled"):
    sys.exit("Central Package Management was not enabled")
target = assets["targets"]["net10.0"]
version = sys.argv[2]
for name in ("DotKt.Toolchain", "DotKt.Stdlib", "MyDotKtLib"):
    if f"{name}/{version}" not in target:
        sys.exit(f"Expected {name}/{version}; resolved {list(target)}")

dependencies = assets["project"]["frameworks"]["net10.0"]["dependencies"]
if dependencies["DotKt.Toolchain"]["version"] != f"[{version}, {version}]" or dependencies["DotKt.Toolchain"].get("suppressParent") != "All":
    sys.exit("The build-only Toolchain must be exact and private")
if dependencies["DotKt.Stdlib"]["version"] != f"[{version}, )":
    sys.exit("The runtime dependency must remain a minimum, not an exact pin")
library = dependencies["MyDotKtLib"]
if library.get("versionCentrallyManaged") is not True:
    sys.exit(f"User dependency is not centrally versioned: {library}")
for name in ("DotKt.Toolchain", "DotKt.Stdlib"):
    if dependencies[name].get("autoReferenced") is not True:
        sys.exit(f"{name} is not implicitly referenced by the SDK: {dependencies[name]}")
toolchain = dependencies["DotKt.Toolchain"]
if toolchain.get("include") != "Build" or toolchain.get("suppressParent") != "All":
    sys.exit(f"Toolchain is not private and build-only: {toolchain}")
stdlib = target[f"DotKt.Stdlib/{version}"]
for kind in ("compile", "runtime"):
    if "lib/net10.0/DotKt.Stdlib.dll" not in stdlib.get(kind, {}):
        sys.exit(f"Stdlib missing {kind} asset: {stdlib}")
PY
	then
		fail central-package-management "wrong restored packages or assets" "$(cat "$d/assets.log")"; return
	fi
	pass central-package-management
}

# ---------------------------------------------------------------------------------------------------------
# Case: csharp-consumer + nullable-generic-shape (#86) — the C#-VISIBLE surface of the nullable-generic family.
# Every other gate consumes an emitted DotKt library AS KOTLIN, so it re-imports whatever the compiler emitted and
# is blind to the physical signature by construction. A real C# project cannot re-import anything: it binds the CLR
# signature literally, so it is the only lane that measures what the ABI actually IS. Two independent verdicts over
# one library, because metadata shape and consumer behavior are distinct contracts:
#   nullable-generic-shape — METADATA: a nullable-generic slot's physical type is `System.Object` and its
#                            pre-erasure Kotlin shape rides the erased role of [KotlinDotKtAbi]. A slot can be
#                            physically wrong and still run when nothing crosses it, so this is asserted directly.
#   csharp-consumer        — BEHAVIOR: a C# program COMPILES against those slots (passing `null` at T=int, which
#                            no bare-`T` slot admits) and RUNS to the expected output.
# Both assert the current ABI and are required to pass independently.
# ---------------------------------------------------------------------------------------------------------
case_csharp_consumer() {
	local d="$WS/csharp-consumer"; mkdir -p "$d"; cp "$NUGET_CONFIG" "$d/nuget.config"

	# (a) the Kotlin library: one declaration per nullable-generic POSITION the C# side then binds literally.
	local lib="$d/lib"; mkdir -p "$lib"
	cat > "$lib/NgLib.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
</Project>
EOF
	cat > "$lib/Api.kt" <<'EOF'
package nglib

fun <T> firstOr(x: T?, d: T): T = x ?: d          // top-level T? PARAM
fun <T> pick(x: T, use: Boolean): T? = if (use) x else null   // top-level T? RETURN

class NBox<T>(val value: T?) {                    // T? CTOR PARAM + backing field
    fun orElse(d: T): T = value ?: d
}

class NgLists {
    fun boxedList(n: Int): List<Int?> = listOf(n, null, n * 2)   // List<Int?> RETURN
    fun sumPresent(xs: List<Int?>): Int {                        // List<Int?> PARAM
        var s = 0
        for (x in xs) if (x != null) s += x
        return s
    }
    fun joinPresent(xs: List<String?>): String {                 // reference elements retain native string storage
        var s = ""
        for (x in xs) if (x != null) s = if (s == "") x else s + "," + x
        return s
    }
}

class NgArrays {
    fun boxedPair(n: Int): Array<Int?> {          // Array<Int?> RETURN
        val a = arrayOfNulls<Int>(3)
        a[0] = n
        a[2] = n * 2
        return a
    }
    fun sumPresent(xs: Array<Int?>): Int {        // Array<Int?> PARAM
        var s = 0
        for (x in xs) if (x != null) s += x
        return s
    }
}
EOF
	# Building the library is a precondition of both verdicts; report a failure separately from consumer binding.
	if ! (cd "$lib" && dotnet build -v q --nologo >"$lib/build.log" 2>&1); then
		fail csharp-consumer-library "nullable-generic library build failed" "$(tail -25 "$lib/build.log")"; return
	fi
	local libdll; libdll="$(find "$lib/bin" -name 'NgLib.dll' | head -1)"
	if [[ ! -f "$libdll" ]]; then
		fail csharp-consumer-library "NgLib.dll not emitted"; return
	fi

	# (b) METADATA verdict. Each slot's physical type must be the erasure of its DECLARED Kotlin type, with the
	#     pre-erasure shape in the carrier. Single-quoted where a generic arity backtick appears — an unquoted one
	#     is command substitution and would silently assert against an empty type name.
	if ! have_refcheck; then
		fail refcheck-unavailable "the metadata verdict cannot be taken — refcheck did not build"
	else
		local shape_fail="" probe
		# owner | member | slot | expected CLR type | carrier
		for probe in \
			"nglib.ApiKt|firstOr|p0|System.Object|1" \
			"nglib.ApiKt|pick|ret|System.Object|1" \
			'nglib.NBox`1|.ctor|p0|System.Object|1' \
			"nglib.NgArrays|boxedPair|ret|System.Object[]|any" \
			"nglib.NgArrays|sumPresent|p0|System.Object[]|any" \
			'nglib.NgLists|boxedList|ret|System.Object|1' \
			'nglib.NgLists|sumPresent|p0|System.Object|1' \
			'nglib.NgLists|joinPresent|p0|System.Object|0'
		do
			IFS='|' read -r pOwner pMember pSlot pType pCarrier <<<"$probe"
			if ! dotnet "$REFCHECK/bin/refcheck.dll" --shape "$libdll" "$pOwner" "$pMember" "$pSlot" "$pType" "$pCarrier" \
				>"$d/shape.log" 2>&1; then
				shape_fail+="$(cat "$d/shape.log")"$'\n'
			fi
		done
		if [[ -z "$shape_fail" ]]; then
			pass nullable-generic-shape
		else
			fail nullable-generic-shape "erased slot shape mismatch" "$shape_fail"
		fi
	fi

	# (c) BEHAVIOR verdict: a plain C# Exe ProjectReferences the .ktproj and binds the emitted signatures literally.
	local app="$d/app"; mkdir -p "$app"
	cat > "$app/CsConsumer.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <AssemblyName>CsConsumer</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../lib/NgLib.ktproj" />
  </ItemGroup>
</Project>
EOF
	cat > "$app/Program.cs" <<'EOF'
using System;
using nglib;

// Every line below needs the nullable-generic slot to be `object`: a bare `T` slot at T=int cannot take `null`,
// so a wrong ABI fails at COMPILE here rather than producing a wrong value. The array lines additionally need
// Array<Int?> to be `object[]` — `Nullable<int>[]` is not array-compatible with it.
class Program {
    static int Main() {
        // Source and storage witnesses remain explicit even though value transport is opaque.
        int viaNull = (int)ApiKt.firstOr<int, int>(null, 7);
        int viaValue = (int)ApiKt.firstOr<int, int>(3, 7);
        object absent = ApiKt.pick<int, int>(5, false);
        object present = ApiKt.pick<int, int>(5, true);
        int boxNull = (int)new NBox<int>(null).orElse(9);
        int boxValue = (int)new NBox<int>(4).orElse(9);
        var lists = new NgLists();
        // Ordinary Kotlin List values are opaque, while the underlying nullable-value storage still boxes.
        // Inspect that exact storage explicitly; neither List<int> nor Nullable<int>[] can supply these elements.
        System.Collections.Generic.IReadOnlyList<object> boxedList =
            (System.Collections.Generic.IReadOnlyList<object>)lists.boxedList(4);
        int listSum = lists.sumPresent(new object[] { 1, null, 5 });
        string joined = lists.joinPresent(new string[] { "a", null, "b" });
        var arrays = new NgArrays();
        object[] boxed = arrays.boxedPair(4);
        int sum = arrays.sumPresent(boxed);
        int noneSum = arrays.sumPresent(new object[] { null, null });
        Console.WriteLine("{0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11} {12}",
            viaNull, viaValue, absent == null ? "null" : absent.ToString(), present,
            boxNull, boxValue, boxed.Length, boxed[1] == null ? "null" : "set", sum, noneSum,
            boxedList.Count, listSum, joined);
        return 0;
    }
}
EOF
	local expected="7 3 null 5 9 4 3 null 12 0 3 6 a,b" actual rc=0
	actual="$(run_project "$app" "$app/run.err")" || rc=$?
	if (( rc == 0 )) && [[ "$actual" == "$expected" ]]; then pass csharp-consumer; return; fi

	if (( rc != 0 )); then fail csharp-consumer "C# consumer build/run exit $rc" "$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr/build ---\n%s' "$expected" "$actual" "$(tail -30 "$app/run.err" 2>/dev/null)")"
	else fail csharp-consumer "output mismatch" "$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"; fi
}

# ---------------------------------------------------------------------------------------------------------
# Case: coroutine-cross-module — #137's end-user path. The producer and consumer are separate Kotlin
# compilations, both resolved through the freshly packed SDK. The producer's Task.Delay is incomplete when
# startCoroutine returns to the consumer, so this covers a real cross-assembly suspend/resume rather than the
# synchronous fast path. The producer is packed as an ordinary NuGet dependency to exercise the same dll2klib
# re-import and reference-asset path an end user hits. Both DotKt-emitted assemblies must also be ILVerify-clean.
# ---------------------------------------------------------------------------------------------------------
case_coroutine_cross_module() {
	# (a) Build the packaged-SDK Kotlin producer.
	local lib="$WS/async-lib"; mkdir -p "$lib"; cp "$NUGET_CONFIG" "$lib/nuget.config"
	cat > "$lib/DotKt.AsyncGate.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
</Project>
EOF
	cat > "$lib/AsyncGate.kt" <<'EOF'
package asyncgate

import System.Threading.Tasks.Task

suspend fun delayedValue(): Int {
    Task.Delay(500).await()
    return 42
}

open class CrossModuleSuspendBase {
    open suspend fun token(value: String): String {
        Task.Delay(100).await()
        return "base:$value"
    }
}
EOF
	if ! (cd "$lib" && dotnet build -v q --nologo >"$lib/build.log" 2>&1); then
		fail coroutine-cross-module "producer build failed" "$(tail -30 "$lib/build.log")"; return
	fi
	local libdll; libdll="$(find "$lib/bin" -name 'DotKt.AsyncGate.dll' | head -1)"
	[[ -f "$libdll" ]] || { fail coroutine-cross-module "producer dll not emitted"; return; }

	# (b) Pack the emitted producer into the scratch fixture feed.
	local pw="$WS/async-packwrap"; mkdir -p "$pw"
	cat > "$pw/PackWrap.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <PackageId>DotKt.AsyncGate</PackageId>
    <Version>$VER</Version>
    <NoWarn>NU5128;NU5127</NoWarn>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <None Include="$libdll" Pack="true" PackagePath="lib/net10.0/" />
  </ItemGroup>
</Project>
EOF
	if ! (cd "$pw" && dotnet pack -o "$FIXTURE_FEED" -v q --nologo >"$pw/pack.log" 2>&1); then
		fail coroutine-cross-module "packing producer failed" "$(tail -30 "$pw/pack.log")"; return
	fi
	rm -rf "$WS/pkgs/dotkt.asyncgate"

	# (c) Compile a separate Kotlin consumer from the packaged SDK and packaged producer.
	local con="$WS/async-consumer"; mkdir -p "$con"; cp "$NUGET_CONFIG" "$con/nuget.config"
	cat > "$con/AsyncConsumer.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup>
    <DotKtCirFormat>json</DotKtCirFormat>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="DotKt.AsyncGate" Version="$VER" />
  </ItemGroup>
</Project>
EOF
	cat > "$con/Main.kt" <<'EOF'
@file:Suppress("UNCHECKED_CAST")

package asyncconsumer

import System.Threading.Monitor
import asyncgate.CrossModuleSuspendBase
import asyncgate.delayedValue
import kotlin.coroutines.Continuation
import kotlin.coroutines.CoroutineContext
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

private var observedSuspension = false

private class GateSink : Continuation<Any?> {
    var done = false
    var value: Any? = null
    var exception: Throwable? = null

    override val context: CoroutineContext
        get() = EmptyCoroutineContext

    override fun resumeWith(result: Result<Any?>) {
        Monitor.Enter(this)
        try {
            value = result.getOrNull()
            exception = result.exceptionOrNull()
            done = true
            Monitor.Pulse(this)
        } finally {
            Monitor.Exit(this)
        }
    }
}

private fun <T> blockOnObserved(block: suspend () -> T): T {
    val sink = GateSink()
    block.startCoroutine(sink)
    // Task.Delay(500) is still incomplete here. sink.done must be false (and observedSuspension true) before
    // the producer resumes from another assembly; a synchronous-only cross-module bridge cannot satisfy the gate.
    observedSuspension = !sink.done
    Monitor.Enter(sink)
    try {
        while (!sink.done) Monitor.Wait(sink)
    } finally {
        Monitor.Exit(sink)
    }
    sink.exception?.let { throw it }
    return sink.value as T
}

private class CrossModuleSuspendDerived : CrossModuleSuspendBase() {
    override suspend fun token(value: String): String = "override:" + super.token(value)

    suspend fun drive(value: String): String = token(value)
}

fun main() {
    val value = blockOnObserved { delayedValue() }
    val topLevelSuspended = observedSuspension
    val superValue = blockOnObserved { CrossModuleSuspendDerived().drive("value") }
    val superSuspended = observedSuspension
    println("packaged coroutine ok: $value suspended=$topLevelSuspended super-suspended=$superSuspended super=$superValue")
}
EOF
	local expected="packaged coroutine ok: 42 suspended=True super-suspended=True super=override:base:value" actual rc=0
	actual="$(run_project "$con" "$con/run.err" 20s)" || rc=$?
	if (( rc != 0 )); then
		fail coroutine-cross-module "consumer run exit $rc" \
			"$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr ---\n%s' "$expected" "$actual" "$(tail -30 "$con/run.err" 2>/dev/null)")"
		return
	fi
	if [[ "$actual" != "$expected" ]]; then
		fail coroutine-cross-module "output mismatch" \
			"$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"
		return
	fi

	local condll; condll="$(find "$con/bin" -name 'AsyncConsumer.dll' | head -1)"
	[[ -f "$condll" ]] || { fail coroutine-cross-module "consumer dll not emitted"; return; }
	local concir="$con/obj/Debug/net10.0/cir/Main.cir.json"
	if ! python3 "$ROOT/tests/packaged-sdk/assert-cross-module-suspend-super-cir.py" "$concir" \
		>"$con/suspend-super-cir.log" 2>&1; then
		fail coroutine-cross-module "cross-module suspend-super CIR assertion failed" \
			"$(tail -40 "$con/suspend-super-cir.log")"; return
	fi
	if ! bash "$ROOT/tests/run-ilverify.sh" "$libdll" "$condll" >"$con/ilverify.log" 2>&1; then
		fail coroutine-cross-module "ILVerify failed" "$(tail -40 "$con/ilverify.log")"; return
	fi
	pass coroutine-cross-module
}

# ---------------------------------------------------------------------------------------------------------
# Case: mpp — a packaged MULTIPLATFORM Exe via Sdk="DotKt.Sdk.Mpp" (common `expect` + clr `actual`). The Mpp
# SDK nests a version-LESS import of the base DotKt.Sdk, whose version the NuGet SDK resolver reads ONLY from
# global.json's msbuild-sdks — so a global.json pinning both is REQUIRED (and part of what this covers).
# ---------------------------------------------------------------------------------------------------------
case_mpp() {
	local d="$WS/mpp"; mkdir -p "$d/common" "$d/clr"; cp "$NUGET_CONFIG" "$d/nuget.config"
	cat > "$d/global.json" <<EOF
{ "msbuild-sdks": { "DotKt.Sdk.Mpp": "$VER", "DotKt.Sdk": "$VER" } }
EOF
	cat > "$d/App.ktproj" <<'EOF'
<Project Sdk="DotKt.Sdk.Mpp">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>disable</Nullable>
  </PropertyGroup>
</Project>
EOF
	cat > "$d/common/Greeter.kt" <<'EOF'
package mpp.greeter
expect class Greeter { fun say(): String }
expect sealed class Base()
expect class Leaf(value: Int) : Base
EOF
	cat > "$d/clr/Greeter.kt" <<'EOF'
package mpp.greeter
actual class Greeter { actual fun say(): String = "Hello from the CLR actual (packaged MPP SDK)" }
actual sealed class Base actual constructor() {
    abstract val payload: Int
}
actual class Leaf actual constructor(private val value: Int) : Base() {
    override val payload: Int get() = value
}
EOF
	cat > "$d/clr/Main.kt" <<'EOF'
package mpp.greeter
fun main() {
    println(Greeter().say())
    println(Leaf(7).payload)
}
EOF
	local expected=$'Hello from the CLR actual (packaged MPP SDK)\n7' actual rc=0
	actual="$(run_project "$d" "$d/run.err" "" "$WS/sdk10-cli")" || rc=$?
	# Exercise the independent MPP pin without restoring a second SDK version.
	if (( rc == 0 )) && { (cd "$WS/sdk10-cli" && dotnet msbuild "$d/App.ktproj" -nologo -t:DotKtResolveReferenceSets \
		-p:_DotKtMppSdkVersion=0.0.0-mismatch >"$d/mismatched-sdk.log" 2>&1) ||
		! grep -q 'DOTKTSDK003' "$d/mismatched-sdk.log"; }; then
		fail mpp "expected an SDK pair mismatch" "$(tail -12 "$d/mismatched-sdk.log")"; return
	fi
	if (( rc != 0 )); then fail mpp "run exit $rc" "$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr ---\n%s' "$expected" "$actual" "$(tail -30 "$d/run.err" 2>/dev/null)")"
	elif [[ "$actual" == "$expected" ]]; then pass mpp
	else fail mpp "output mismatch" "$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"; fi
}

# ---------------------------------------------------------------------------------------------------------
# Case: template — the #53 reproducer. Install the packed DotKt.Templates via `dotnet new install`, scaffold a
# project with `dotnet new dotkt-cli`, and build+run it from the isolated feed. A stale template Sdk pin (the
# 0.9.5-while-release-is-0.9.6 drift) makes restore pull a version the feed does not carry -> this fails. The
# generated project file must pin the RELEASE version (proves the pack-time Sdk-version substitution worked).
# Installed from the exact packed nupkg into this case's own template hive.
# ---------------------------------------------------------------------------------------------------------
case_template() {
	local d="$WS/template"; mkdir -p "$d"
	local hive="$d/hive"
	local nupkg; nupkg="$(find "$FEED" -maxdepth 1 -name "DotKt.Templates.$VER.nupkg" | head -1)"
	[[ -f "$nupkg" ]] || { fail template "DotKt.Templates.$VER.nupkg not packed"; return; }
	if ! dotnet_new "$hive" install "$nupkg" >"$d/install.log" 2>&1; then
		fail template "dotnet new install failed" "$(tail -20 "$d/install.log")"; return
	fi
	if ! hive_isolated template "$hive"; then return 0; fi
	local proj="$d/hello"; rm -rf "$proj"
	if ! dotnet_new "$hive" dotkt-cli -o "$proj" >"$d/new.log" 2>&1; then
		fail template "dotnet new dotkt-cli failed" "$(tail -20 "$d/new.log")"; return
	fi
	cp "$NUGET_CONFIG" "$proj/nuget.config"
	# The scaffolded project must pin the release SDK version (the #53 drift shipped it pinned to a stale one).
	if ! grep -q "Sdk=\"DotKt.Sdk/$VER\"" "$proj"/*.csproj 2>/dev/null; then
		fail template "generated project does not pin DotKt.Sdk/$VER" "$(cat "$proj"/*.csproj 2>/dev/null)"; return
	fi
	local expected="Hello, World, from DotKt — Kotlin on .NET!" actual rc=0
	actual="$(run_project "$proj" "$proj/run.err")" || rc=$?
	if (( rc != 0 )); then fail template "run exit $rc" "$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr ---\n%s' "$expected" "$actual" "$(tail -30 "$proj/run.err" 2>/dev/null)")"
	elif [[ "$actual" == "$expected" ]]; then pass template
	else fail template "output mismatch" "$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"; fi
}

# ---------------------------------------------------------------------------------------------------------
# Case: mpp-template — the #133 reproducer. Install DotKt.Templates, scaffold `dotnet new dotkt-mpp`, and
# build+run it WITHOUT hand-writing a global.json. The MPP SDK nests a version-LESS import of the base
# DotKt.Sdk whose version the NuGet resolver reads ONLY from global.json — so before #133 a scaffolded MPP
# project failed to resolve the nested SDK. The template now ships that global.json (pinning both SDKs to the
# release version, substituted at pack), so this must build + run out of the box. Distinct from case_mpp
# (which hand-writes the global.json): this proves the SHIPPED template carries it.
# ---------------------------------------------------------------------------------------------------------
case_mpp_template() {
	local d="$WS/mpp-template"; mkdir -p "$d"
	local hive="$d/hive"
	local nupkg; nupkg="$(find "$FEED" -maxdepth 1 -name "DotKt.Templates.$VER.nupkg" | head -1)"
	[[ -f "$nupkg" ]] || { fail mpp-template "DotKt.Templates.$VER.nupkg not packed"; return; }
	if ! dotnet_new "$hive" install "$nupkg" >"$d/install.log" 2>&1; then
		fail mpp-template "dotnet new install failed" "$(tail -20 "$d/install.log")"; return
	fi
	if ! hive_isolated mpp-template "$hive"; then return 0; fi
	local proj="$d/hello-mpp"; rm -rf "$proj"
	if ! dotnet_new "$hive" dotkt-mpp -o "$proj" >"$d/new.log" 2>&1; then
		fail mpp-template "dotnet new dotkt-mpp failed" "$(tail -20 "$d/new.log")"; return
	fi
	cp "$NUGET_CONFIG" "$proj/nuget.config"
	# The scaffolded MPP project must ship the global.json pinning both SDKs to the release version (the #133 fix).
	if ! grep -q "\"DotKt.Sdk.Mpp\": \"$VER\"" "$proj/global.json" 2>/dev/null || ! grep -q "\"DotKt.Sdk\": \"$VER\"" "$proj/global.json" 2>/dev/null; then
		fail mpp-template "scaffolded global.json does not pin both SDKs to $VER" "$(cat "$proj/global.json" 2>/dev/null)"; return
	fi
	local expected="Hello, World, from a DotKt multiplatform app on .NET!" actual rc=0
	actual="$(run_project "$proj" "$proj/run.err" "" "$WS/sdk10-cli")" || rc=$?
	if (( rc != 0 )); then fail mpp-template "run exit $rc" "$(printf -- '--- expected ---\n%s\n--- stdout ---\n%s\n--- stderr ---\n%s' "$expected" "$actual" "$(tail -30 "$proj/run.err" 2>/dev/null)")"
	elif [[ "$actual" == "$expected" ]]; then pass mpp-template
	else fail mpp-template "output mismatch" "$(printf -- '--- expected ---\n%s\n--- actual ---\n%s' "$expected" "$actual")"; fi
}

# ---- issue #163 self-test: a packaged Exe whose main prints the EXPECTED text then throws MUST be REJECTED.
# Drives the real run_project capture path from the isolated feed and asserts a non-zero status is observed. ----
selftest() {
	local d="$WS/selftest"; mkdir -p "$d"; cp "$NUGET_CONFIG" "$d/nuget.config"
	cat > "$d/App.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$VER">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>disable</Nullable></PropertyGroup>
</Project>
EOF
	printf 'fun main() { println("SELFTEST-EXPECTED"); throw RuntimeException("boom after print") }\n' > "$d/app.kt"
	local rc=0
	run_project "$d" "$d/run.err" >/dev/null || rc=$?
	if (( rc == 0 )); then
		echo "PACKAGED-SDK GATE RED — exit-status self-test FAILED: a print-then-crash packaged exe was accepted"; exit 1
	fi
	info "self-test OK: a print-then-crash packaged exe is REJECTED (run exit $rc)"
}

logged_case() { # <name> <failure reason> <log tail lines> <command> [args...]
	local name="$1" reason="$2" lines="$3"; shift 3
	local log="$WS/$name.log"
	if "$@" >"$log" 2>&1; then
		pass "$name"
	else
		fail "$name" "$reason" "$(tail -n "$lines" "$log")"
	fi
}

# These groups are the scenario inventory for both the complete local gate and the CI shards.
shard_sdk() {
	python3 "$ROOT/tests/packaged-sdk/test_stdlib_build.py"
	case_timing stdlib-build-harness
	prepare_refcheck
	selftest
	case_timing selftest
	case_toolchain_assembly_identity
	case_stdlib_assembly_identity
	case_exe
	logged_case net11 "could not build against .NET 11 references and run on .NET 11" 30 \
		bash "$ROOT/tests/packaged-sdk/net11/run.sh" "$NUGET_CONFIG" "$VER" "$WS/net11"
	logged_case stdlib-families "stdlib family or target reference isolation failed" 50 \
		bash "$ROOT/tests/packaged-sdk/stdlib-families/run.sh" "$NUGET_CONFIG" "$VER" "$WS/stdlib-families"
	logged_case incremental-emission "packaged SDK wiring or Kotlin DLL ownership regression" 40 \
		bash "$ROOT/tests/msbuild/incremental-emission.sh" "$WS/incremental-emission" "DotKt.Sdk/$VER" "$NUGET_CONFIG"
	case_multitarget_klib_references
	# MPP's project-level global.json supplies package pins, not a .NET CLI version. Select the
	# .NET 10 SDK from the invoking directory without modifying (or supplying pins for) the project.
	mkdir -p "$WS/sdk10-cli"
	printf '%s\n' '{"sdk":{"version":"10.0.100","rollForward":"latestFeature"}}' > "$WS/sdk10-cli/global.json"
	case_mpp
	case_template
	case_mpp_template
	logged_case bundled-jre "optional compiler Java selection or package isolation failed" 40 \
		python3 -I "$ROOT/tests/packaged-sdk/bundled-jre.py" "$FEED" "$VER" "$WS/bundled-jre"
}

case_abi_baseline() {
	local work="$WS/abi-baseline" family images control
	python3 -I "$ROOT/tests/packaged-sdk/abi-baseline.py" "$FEED" "$VER" "$work" || return 1
	# Verify each generated image once. Each ref pair resolves against its
	# own reference images plus the public stdlib, not its implementations.
	for family in net8.0 net10.0; do
		images="$work/current/$family"
		cp "$images/DotKt.Stdlib.dll" "$images/ref/" || return 1
		DOTKT_ILVERIFY_RUNTIME_VERSION="${family#net}" bash "$ROOT/tests/run-ilverify.sh" --strict \
			"$images/"{ref/,}{AbiProducer,AbiMiddle}.dll \
			"$images/"{AbiKotlinClient,AbiClrClient}.dll || return 1
	done
	# Resolve each replacement reader against the middle it actually used.
	control="$work/reader/selected-targets"
	DOTKT_ILVERIFY_RUNTIME_VERSION=10.0 bash "$ROOT/tests/run-ilverify.sh" --strict \
		"$control/0/refs/AbiProducer.dll" "$control/0/run/AbiProducer.dll" \
		"$control"/*/run/AbiKotlinClient.dll || return 1
}

shard_compiler() {
	logged_case abi-baseline "published binary contract regression" 50 \
		case_abi_baseline
	logged_case compiler-plugin "JVM plugin package, execution or invalidation failed" 30 \
		bash "$ROOT/tests/packaged-sdk/compiler-plugin/run.sh" "$FEED" "$VER" "$WS/compiler-plugin"
	logged_case compiler-session "SDK plan or compiler session regression" 50 \
		bash "$ROOT/tests/packaged-sdk/compiler-session/run.sh" "$NUGET_CONFIG" "$VER" "$WS/compiler-session" \
			"$WS/compiler-plugin/fixture/probe.jar"
}

shard_interop() {
	prepare_refcheck
	logged_case reference-assembly "SDK reference assembly regression" 40 \
		bash "$ROOT/tests/packaged-sdk/reference-assembly/run.sh" "$FEED" "$VER" "$WS/reference-assembly"
	logged_case friend-access "generic friend access across SDK project references" 50 \
		bash "$ROOT/tests/packaged-sdk/friend-access/run.sh" "$NUGET_CONFIG" "$VER" "$WS/friend-access"
	case_library
	case_central_package_management
	case_csharp_consumer
	case_coroutine_cross_module
	logged_case debugger-edits "debugger edit admission or Portable PDB delta regression" 50 \
		bash "$ROOT/tests/packaged-sdk/debugger-edits/run.sh" "$NUGET_CONFIG" "$VER" "$WS/debugger-edits"
	logged_case portable-pdb "Kotlin Portable PDB regression" 40 \
		bash "$ROOT/tests/packaged-sdk/portable-pdb/run.sh" "$FEED" "$VER" "$WS/portable-pdb"
	logged_case carrier-compression "Release carrier transport regression" 40 \
		bash "$ROOT/tests/msbuild/carrier-compression.sh" "$WS/carrier-compression" "DotKt.Sdk/$VER" "$NUGET_CONFIG"
}

shard_deployment() {
	logged_case application-manifest "native Windows manifest regression" 40 \
		bash "$ROOT/tests/packaged-sdk/application-manifest/run.sh" "$FEED" "$VER" "$WS/application-manifest"
	logged_case managed-versions "managed SDK version regression" 40 \
		bash "$ROOT/tests/packaged-sdk/managed-versions/run.sh" "$FEED" "$VER" "$WS/managed-versions" \
			"$WS/application-manifest/inspector/ManifestInspector.dll"
	logged_case embedded-resource "managed resource regression" 40 \
		bash "$ROOT/tests/packaged-sdk/embedded-resource/run.sh" "$FEED" "$VER" "$WS/embedded-resource"
	logged_case jit-debugging "SDK Optimize/JIT metadata regression" 40 \
		bash "$ROOT/tests/packaged-sdk/jit-debugging/run.sh" "$FEED" "$VER" "$WS/jit-debugging"
	if [[ "$(uname -sm)" == 'Linux x86_64' ]]; then
		logged_case linked-aot "stdlib reflection dependencies across ILLink and NativeAOT" 40 \
			bash "$ROOT/tests/packaged-sdk/linked-aot/run.sh" "$FEED" "$VER" "$WS/linked-aot"
	fi
}

for shard in "${selected_shards[@]}"; do
	info "running $shard shard"
	case_started=$SECONDS
	"shard_$shard"
done

echo "------------------------------------"
if (( ${#FAILS[@]} == 0 )); then
	echo "PACKAGED-SDK OK"
else
	echo "PACKAGED-SDK FAILURES: ${FAILS[*]}"
	echo "PACKAGED-SDK FAIL"
	exit 1
fi
