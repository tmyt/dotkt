#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd)"
config="$(realpath "$1")"
version="$2"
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

# The packaged gate only has the local NuGet feed, not the checkout's build/*-bin.
tools="$(dotnet msbuild app/App.ktproj -getProperty:DotKtToolchainDir -nologo)"
dotnet build "$fixture/Probe.csproj" -c Release --artifacts-path "$work/host-build" -o "$work/host" \
    "-p:RestoreConfigFile=$work/nuget.config" "-p:DotKtToolchainTools=$tools" -v q --nologo
watch_source="$fixture/../../../toolchain/watch"
dotnet build "$watch_source/cli/watch.csproj" -c Release --artifacts-path "$work/host-build" -o "$work/watch-cli" \
    "-p:RestoreConfigFile=$work/nuget.config" "-p:DotKtToolchainTools=$tools" -v q --nologo
dotnet build "$watch_source/agent/agent.csproj" -c Release --artifacts-path "$work/host-build" -o "$work/watch-agent" \
    "-p:RestoreConfigFile=$work/nuget.config" -v q --nologo
dotnet host/Probe.dll --watch-app "$work/watch-cli/DotKt.Watch.dll" "$work/watch-agent/DotKt.UpdateAgent.dll" \
    "$work/app/App.ktproj" "$work/watch"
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

bash "$fixture/watch-probe/run.sh" "$work/watch-agent/DotKt.UpdateAgent.dll"

cp -R "$fixture/project-watch" "$work/graph"
dotnet msbuild graph/app/App.ktproj -restore -t:DotKtWatchPrepare -p:DotKtWatchProjectReferences=true \
    "-p:DotKtCompilationPlanPath=$work/graph/plan/watch.json" -v q -nologo
dotnet host/Probe.dll --project-watch "$work/watch-cli/DotKt.Watch.dll" "$work/watch-agent/DotKt.UpdateAgent.dll" \
    "$work/graph/plan/watch.json" "$work/graph"
