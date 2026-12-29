#!/usr/bin/env bash
set -euo pipefail

if (( $# < 3 || $# > 4 )); then
    echo "Usage: bash run.sh <Compose runtime version> <NuGet.Config> <output directory> [DotKt toolchain version]" >&2
    exit 2
fi

here="$(cd "$(dirname "$0")" && pwd)"
config="$(realpath "$2")"
mkdir -p "$3"
out="$(cd "$3" && pwd)"
version=()
if (( $# == 4 )); then version+=("-p:DotKtVersion=$4"); fi

dotnet build "$here/ComposeWatchProbe.ktproj" --configfile "$config" -p:NuGetAudit=false \
    "-p:DotKtComposeRuntimeVersion=$1" "${version[@]}" --disable-build-servers -m:1 -o "$out"
test ! -e "$out/DotKt.Watch.Compose.dll"
env -u DOTNET_STARTUP_HOOKS dotnet "$out/ComposeWatchProbe.dll" disabled
dotnet build "$here/../../../../toolchain/watch/compose/compose.csproj" --configfile "$config" -p:NuGetAudit=false \
    "-p:DotKtComposeRuntimeVersion=$1" --disable-build-servers -m:1 -o "$out/hooks"
plan="$(mktemp -d "$out/plan.XXXXXXXX")/watch.json"
dotnet msbuild "$here/ComposeWatchProbe.ktproj" -t:DotKtWatchPrepare -p:Configuration=Debug \
    "-p:DotKtComposeRuntimeVersion=$1" "${version[@]}" "-p:DotKtCompilationPlanPath=$plan" \
    "-p:DotKtWatchAdapterTargets=$out/hooks/DotKt.Watch.Compose.targets" -nologo -v:q
jq -e --arg hook "$out/hooks/DotKt.Watch.Compose.dll" --arg response "$plan.compose.rsp" \
    --arg profile "$out/hooks/DotKt.Watch.Compose.targets" \
    '.GroupedEdits and .DevelopmentStartupHook == $hook and .DevelopmentStartupHookSupportsDebuggerNotifications == false
     and .InputFiles[$hook] and .InputFiles[$profile] and .InputFiles[$response]
     and (.FrontendArguments | index("-Xdotkt-plugin-arguments=" + $response))' "$plan" >/dev/null
grep -Fxq '"plugin:androidx.compose.compiler.plugins.kotlin:featureFlag=-OptimizeNonSkippingGroups"' "$plan.compose.rsp"
grep -Fxq '"plugin:androidx.compose.compiler.plugins.kotlin:traceMarkersEnabled=false"' "$plan.compose.rsp"
DOTNET_STARTUP_HOOKS="$out/hooks/DotKt.Watch.Compose.dll" dotnet "$out/ComposeWatchProbe.dll" early
DOTNET_STARTUP_HOOKS="$out/hooks/DotKt.Watch.Compose.dll" dotnet "$out/ComposeWatchProbe.dll" late
