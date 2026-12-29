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
    dotnet msbuild app/Example.ktproj -t:DotKtWatchPrepare -p:Configuration=Debug "-p:DotKtToolchainDir=${tools%/}/" \
        "-p:DotKtCompilationPlanPath=$thread_plan" "${opts[@]}"
    extra=("$debugger" "$4" "$work/netcoredbg.log" "$thread_plan" "$work/netcoredbg-thread.log")
fi
dotnet probe/DebuggerEditProbe.dll "$plan" "$work/app/Program.kt" "${extra[@]}"
