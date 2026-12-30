#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd)"
config="$(realpath "$1")"
version="$2"
mkdir "$3"
cd "$3"
work="$PWD"
cp "$config" NuGet.Config
cp -R "$fixture/app" .
printf '{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"%s"}}\n' \
    "$version" > global.json
opts=(-m:1 -nr:false -p:UseSharedCompilation=false -p:NuGetAudit=false -nologo -v:q)
dotnet restore app/Example.ktproj "${opts[@]}"
dotnet build app/Example.ktproj --no-restore -c Debug "${opts[@]}"
tools="${DOTKT_DEBUGGER_TOOLS:-$(dotnet msbuild app/Example.ktproj -getProperty:DotKtToolchainDir -nologo)}"
plan="$work/prepared/plan.json"
dotnet msbuild app/Example.ktproj -getTargetResult:DotKtGetHotReloadLaunch -p:Configuration=Debug "-p:DotKtToolchainDir=${tools%/}/" \
    "-p:DotKtCompilationPlanPath=$plan" "${opts[@]}" > launch.json
debugger="$(jq -er --arg plan "$plan" '.TargetResults.DotKtGetHotReloadLaunch.Items | select(length == 1) | .[0] |
    select(.Identity == $plan and .TargetFramework == "net10.0" and .SupportsDebuggerEdits == "true"
        and (.DebuggerEditUnsupportedReason // "") == "") | .DebuggerHost' launch.json)"
test -f "$debugger"
build=(--artifacts-path "$work/managed-build" "-p:RestoreConfigFile=$work/NuGet.Config" "-p:DotKtToolchainTools=$tools" "${opts[@]}")
dotnet build "$fixture/Probe.csproj" -c Release -o "$work/probe" "${build[@]}"
extra=()
if [[ $# == 4 ]]; then
    thread_plan="$work/threads/plan.json"
    structural_plan="$work/structural/plan.json"
    dotnet msbuild app/Example.ktproj -t:DotKtWatchPrepare -p:Configuration=Debug "-p:DotKtToolchainDir=${tools%/}/" \
        "-p:DotKtCompilationPlanPath=$thread_plan" "${opts[@]}"
    dotnet msbuild app/Example.ktproj -t:DotKtWatchPrepare -p:Configuration=Debug "-p:DotKtToolchainDir=${tools%/}/" \
        "-p:DotKtCompilationPlanPath=$structural_plan" "${opts[@]}"
    extra=("$debugger" "$4" "$work/netcoredbg.log" "$thread_plan" "$work/netcoredbg-thread.log"
        "$structural_plan" "$work/netcoredbg-structural.log")
fi
dotnet probe/DebuggerEditProbe.dll "$plan" "$work/app/Program.kt" "${extra[@]}"

plugin_plan="$work/unregistered-plugin/plan.json"
dotnet msbuild app/Example.ktproj -getTargetResult:DotKtGetHotReloadLaunch -p:Configuration=Debug "-p:DotKtToolchainDir=${tools%/}/" \
    "-p:DotKtCompilationPlanPath=$plugin_plan" -p:DotKtTestUnregisteredPlugin=true "${opts[@]}" > plugin-launch.json
jq -e --arg plan "$plugin_plan" '.TargetResults.DotKtGetHotReloadLaunch.Items | select(length == 1) | .[0] |
    select(.Identity == $plan and .TargetFramework == "net10.0" and .SupportsDebuggerEdits == "false"
        and (.DebuggerEditUnsupportedReason | type == "string" and length > 0) and (has("DebuggerHost") | not))' plugin-launch.json >/dev/null
# Removing the item after response generation must not erase the actual plugin.
jq -e --arg plugin "$work/app/Example.ktproj" '.CompilerPlugins == [$plugin] and (.HasSdkCompilerArguments | not)' "$plugin_plan" >/dev/null
