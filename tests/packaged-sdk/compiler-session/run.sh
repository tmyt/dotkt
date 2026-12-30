#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd)"
config="$(realpath "$1")"
version="$2"
plugin_probe="${4:-}"
if [[ -n "$plugin_probe" ]]; then plugin_probe="$(realpath "$plugin_probe")"; fi
mkdir "$3"
cd "$3"
work="$PWD"
cp "$config" nuget.config
cp -R "$fixture/app" "$fixture/dependency" .
printf '{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk.Mpp":"%s","DotKt.Sdk":"%s"}}\n' \
    "$version" "$version" > global.json

dotnet restore app/App.ktproj -v q --nologo
JDK_JAVA_OPTIONS="${JDK_JAVA_OPTIONS:-} -Ddotkt.test.session.cancel=true" \
    dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/plan/plan.json" -v q -nologo

# Preparing a plan may build the dependency, but must not build the application even once.
obj=app/obj/Debug/net10.0
for output in "$obj/App.dll" "$obj/bir/.stamp" "$obj/dotkt-bir-outputs.txt" "$obj/dotkt-backend.stamp"; do
    if [[ -e "$output" ]]; then echo "Plan preparation unexpectedly wrote $output" >&2; exit 1; fi
done
jq -e 'any(.Sources[]; endswith("/Generated.kt")) and
       (.FrontendArguments[-2:] == ["-module-name", "CompilerSessionSdkModule"])' "$work/plan/plan.json" >/dev/null
jq -e 'any(.ManagedResources[]; .Name == "Late.Name")' "$work/plan/plan.json.assembly-options.json" >/dev/null

# A plan cannot promise the effects of an after-emit target while skipping application emission.
if dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/rejected/hooks.json" \
    -p:TargetsTriggeredByCompilation=CheckResources -v q -nologo > "$work/rejected-hooks.log" 2>&1; then
    echo 'An SDK plan unexpectedly accepted a post-compilation hook.' >&2
    exit 1
fi
grep -Fq 'cannot run TargetsTriggeredByCompilation' "$work/rejected-hooks.log"
if dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/rejected/shell.json" \
    '-p:DotKtKotcOptions=-module-name "${DOTKT_TEST_MODULE}"' -v q -nologo > "$work/rejected-shell.log" 2>&1; then
    echo 'An SDK plan unexpectedly accepted shell expansion.' >&2
    exit 1
fi
grep -Fq 'cannot export shell-dependent DotKtKotcOptions' "$work/rejected-shell.log"

dotnet build app/App.ktproj --no-restore -v q --nologo
grep -Fxq '"-module-name"' "$obj/dotkt-kotc.rsp.options"
grep -Fxq '"CompilerSessionSdkModule"' "$obj/dotkt-kotc.rsp.options"
actual="$(dotnet app/bin/Debug/net10.0/App.dll)"
if [[ "$actual" != 'friend/generated/first' ]]; then echo "Unexpected CLI output: $actual" >&2; exit 1; fi

# A standalone host discovers the service at evaluation time, without a watch/debugger launch.
service="$(dotnet msbuild app/App.ktproj -getProperty:DotKtCompilerServicePath -nologo)"
test -f "$service"
tools="$(dotnet msbuild app/App.ktproj -getProperty:DotKtToolchainDir -nologo)"
dotnet build "$fixture/Probe.csproj" -c Release --artifacts-path "$work/host-build" -o "$work/host" \
    "-p:RestoreConfigFile=$work/nuget.config" "-p:DotKtCompilerServicePath=$service" -v q --nologo
cmp "$service" "$work/host/DotKt.Service.dll"
test ! -e "$work/host/DotKt.Watch.dll"
test ! -e "$work/host/DotKt.Debugger.dll"
env -u JAVA_OPTS -u KOTC_OPTS -u JAVA_TOOL_OPTIONS -u JDK_JAVA_OPTIONS -u _JAVA_OPTIONS \
    dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/reuse/plan.json" -v q -nologo
dotnet host/Probe.dll --reuse-outputs "$work/reuse/plan.json" "$work/plan/plan.json" "$work/app"

# An otherwise equivalent SDK plan without deterministic emission is not admissible.
env -u JAVA_OPTS -u KOTC_OPTS -u JAVA_TOOL_OPTIONS -u JDK_JAVA_OPTIONS -u _JAVA_OPTIONS \
    dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/reuse/nondeterministic.json" \
    -p:Deterministic=false -p:BuildProjectReferences=false -v q -nologo
jq -e '.HasSdkCompilerArguments and ( .SupportsIdenticalOutputReuse | not )' "$work/reuse/nondeterministic.json" >/dev/null
dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$work/reuse/custom-option.json" \
    -p:DotKtKotcOptions=-Xallow-kotlin-package -p:DotKtTestLateWatchSources=true -p:BuildProjectReferences=false -v q -nologo
jq -e '( .HasSdkCompilerArguments | not ) and ( .SupportsIdenticalOutputReuse | not ) and
       any(.Sources[]; endswith("/App.kt")) and
       any(.Sources[]; endswith("/LateConstructor.kt")) and
       all(.Sources[]; endswith("/Constructor.kt") | not) and
       (.WatchSources == [.Sources[] | select(endswith("/App.kt") | not)])' "$work/reuse/custom-option.json" >/dev/null
if [[ -n "$plugin_probe" ]]; then
    cp -R "$fixture/opaque-app" .
    cp "$fixture/../compiler-plugin/App.kt" opaque-app/
    cp "$plugin_probe" opaque-app/probe.jar
    dotnet restore opaque-app/Opaque.ktproj -v q --nologo
    env -u JAVA_OPTS -u KOTC_OPTS -u JAVA_TOOL_OPTIONS -u JDK_JAVA_OPTIONS -u _JAVA_OPTIONS \
        dotnet msbuild opaque-app/Opaque.ktproj -t:DotKtWriteCompilationPlan \
        "-p:DotKtCompilationPlanPath=$work/reuse/opaque-response.json" \
        '-p:DotKtMppFlags=-Xplugin=probe.jar -P plugin:dotkt.fixture:answer=opaque' -v q -nologo
    jq -e '(.CompilerPlugins == []) and ( .HasSdkCompilerArguments | not ) and ( .SupportsIdenticalOutputReuse | not )' \
        "$work/reuse/opaque-response.json" >/dev/null
    env -u JAVA_OPTS -u KOTC_OPTS -u JAVA_TOOL_OPTIONS -u JDK_JAVA_OPTIONS -u _JAVA_OPTIONS \
        dotnet msbuild opaque-app/Opaque.ktproj -t:DotKtWriteCompilationPlan \
        "-p:DotKtCompilationPlanPath=$work/reuse/late-opaque-response.json" \
        -p:DotKtTestLateOpaqueResponse=true -v q -nologo
    jq -e '(.CompilerPlugins == []) and ( .HasSdkCompilerArguments | not ) and ( .SupportsIdenticalOutputReuse | not )' \
        "$work/reuse/late-opaque-response.json" >/dev/null
    dotnet host/Probe.dll --opaque-response "$work/reuse/late-opaque-response.json"

    cp -R "$fixture/adapter" .
    cp "$fixture/../compiler-plugin/App.kt" adapter/
    cp "$plugin_probe" adapter/probe.jar
    plan="$work/grouped/plan.json"
    touch adapter/plugin.config
    dotnet build adapter/Adapter.ktproj -nologo -v q
    dotnet msbuild adapter/Adapter.ktproj -getTargetResult:DotKtGetHotReloadLaunch \
        "-p:DotKtCompilationPlanPath=$plan" -nologo -v q > grouped.json
    jq -e '.TargetResults.DotKtGetHotReloadLaunch.Items[0].SupportsDebuggerEdits == "true"' grouped.json >/dev/null
    jq -e --arg config "$work/adapter/plugin.config" '.InitialAssembly and .HasSdkCompilerArguments and
        .CompilerPlugins == [.Adapter.CompilerPlugin] and .InputFiles[.Adapter.StartupHook] and
        .InputFiles[.Adapter.CompilerPlugin] and .InputFiles[$config] and .Adapter.Boundary.ExcludeAnnotations == []' "$plan" >/dev/null
    grep -Fq 'dotkt.fixture:answer=private' adapter/obj/Debug/net10.0/dotkt-plugins.rsp
    dotnet msbuild adapter/Adapter.ktproj -t:DotKtWatchPrepare -p:DotKtHotReloadIsolateCompilerPlugins=true \
        "-p:DotKtCompilationPlanPath=$work/isolated/plan.json" -nologo -v q
    dotnet host/Probe.dll --adapter "$plan" "$work/grouped/run/Adapter.dll" "$work/adapter/App.kt" \
        "$work/adapter/plugin.config" "$work/isolated/plan.json"
    test "$(dotnet grouped/run/Adapter.dll)" = $'private\nend'
    touch adapter/plugin.config
    dotnet msbuild adapter/Adapter.ktproj -t:DotKtWatchPrepare \
        "-p:DotKtCompilationPlanPath=$work/stale/plan.json" -nologo -v q
    jq -e '.InitialAssembly == null' "$work/stale/plan.json" >/dev/null
    dotnet msbuild adapter/Adapter.ktproj -t:DotKtWatchPrepare -p:DebugType=none \
        "-p:DotKtCompilationPlanPath=$work/no-symbols/plan.json" -nologo -v q
    grep -Fq 'dotkt.fixture:answer=private' adapter/obj/Debug/net10.0/dotkt-plugins.rsp
fi
watch="$tools/hosting/DotKt.Watch.dll"
agent="$tools/watch/agent/DotKt.UpdateAgent.dll"
dotnet host/Probe.dll --watch-app "$work/app/App.ktproj" "$work/watch"
bash "$fixture/watch-launch.sh" "$work/watch launch"
DOTNET_MODIFIABLE_ASSEMBLIES=debug dotnet host/Probe.dll "$work/plan/plan.json" "$work/app"

# A normal build can trust timestamp-based incrementality; an exported replacement plan
# must not accept a new PE together with its old projection when the timestamp is preserved.
mkdir "$work/reference" "$work/reference/live"
cat > "$work/reference/Replacement.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>PlanReplacementReference</AssemblyName>
    <DefineConstants Condition="'$(ReplaceSurface)' == 'true'">$(DefineConstants);REPLACE_SURFACE</DefineConstants>
  </PropertyGroup>
</Project>
EOF
cat > "$work/reference/Surface.cs" <<'EOF'
namespace PlanReplacement;
#if REPLACE_SURFACE
public class NewSurface { }
#else
public class OldSurface { }
#endif
EOF
dotnet build "$work/reference/Replacement.csproj" -o "$work/reference/old" -v q --nologo
dotnet build "$work/reference/Replacement.csproj" -p:ReplaceSurface=true -o "$work/reference/new" -v q --nologo
reference="$work/reference/live/PlanReplacementReference.dll"
cp -p "$work/reference/old/PlanReplacementReference.dll" "$reference"
export_replacement_plan() {
    dotnet msbuild app/App.ktproj -t:DotKtWriteCompilationPlan "-p:DotKtCompilationPlanPath=$1" \
        "-p:DotKtTestReplacementReference=$reference" -v q -nologo
}
export_replacement_plan "$work/replacement/previous.json"
klib="$(jq -er '.PlanInputs[] | select(endswith("/PlanReplacementReference.klib"))' "$work/replacement/previous.json")"
cp "$klib" "$work/reference/previous.klib"
cp "$work/reference/new/PlanReplacementReference.dll" "$reference"
touch -r "$work/reference/old/PlanReplacementReference.dll" "$reference"
export_replacement_plan "$work/replacement/current.json"
jq -e --arg input "$reference" --arg klib "$klib" --slurpfile previous "$work/replacement/previous.json" \
   '.InputFiles[$input].Sha256 != $previous[0].InputFiles[$input].Sha256 and
    .InputFiles[$klib].Sha256 != $previous[0].InputFiles[$klib].Sha256' "$work/replacement/current.json" >/dev/null
if cmp -s "$klib" "$work/reference/previous.klib"; then
    echo 'A replacement SDK plan retained the old KLIB for the changed PE.' >&2
    exit 1
fi

bash "$fixture/watch-probe/run.sh" "$agent"

cp -R "$fixture/project-watch" "$work/graph"
dotnet msbuild graph/app/App.ktproj -restore -t:DotKtWatchPrepare -p:DotKtWatchProjectReferences=true \
    "-p:DotKtCompilationPlanPath=$work/graph/plan/watch.json" -v q -nologo
# Exercise the polling fallback across both modules. watch-launch.sh covers native events.
DOTNET_USE_POLLING_FILE_WATCHER=1 dotnet host/Probe.dll --project-watch "$watch" "$agent" \
    "$work/graph/plan/watch.json" "$work/graph"

# An opaque response must not override the graph-selected classpath or hide a plugin.
for flag in -classpath=stale -Xplugin=untracked.jar; do
    if dotnet msbuild graph/app/App.ktproj -t:DotKtWatchPrepare -p:DotKtWatchProjectReferences=true \
        "-p:GraphOverride=$flag" "-p:DotKtCompilationPlanPath=$work/graph/rejected/$flag/watch.json" \
        -v q -nologo > "$work/graph-rejection.log" 2>&1; then
        echo "Unexpected project watch override: $flag" >&2
        exit 1
    fi
    grep -Fq 'Project watch requires SDK-owned compiler arguments' "$work/graph-rejection.log"
done
