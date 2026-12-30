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
test ! -e "$out/DotKtX.Compose.HotReload.dll"
env -u DOTNET_STARTUP_HOOKS dotnet "$out/ComposeWatchProbe.dll" disabled
plan="$(mktemp -d "$out/plan.XXXXXXXX")/watch.json"
dotnet msbuild "$here/ComposeWatchProbe.ktproj" -t:DotKtWatchPrepare -p:Configuration=Debug \
    "-p:DotKtComposeRuntimeVersion=$1" "${version[@]}" "-p:DotKtCompilationPlanPath=$plan" \
    -nologo -v:q
hook="$(jq -er '.Adapter.StartupHook' "$plan")"
response=$(jq -er '.FrontendArguments[] | select(startswith("-Xdotkt-plugin-arguments=")) | ltrimstr("-Xdotkt-plugin-arguments=")' "$plan")
jq -e --arg hook "$hook" --arg response "$response" \
    '.Adapter.Boundary and .Adapter.DebuggerNotifications and .InputFiles[$hook] and .InputFiles[$response]
     and any(.InputFiles | keys[]; endswith("/buildTransitive/DotKtX.AndroidX.Compose.Runtime.targets"))
     and (.FrontendArguments | index("-Xdotkt-plugin-arguments=" + $response))' "$plan" >/dev/null
grep -Fxq '"plugin:androidx.compose.compiler.plugins.kotlin:featureFlag=-OptimizeNonSkippingGroups"' "$response"
grep -Fxq '"plugin:androidx.compose.compiler.plugins.kotlin:traceMarkersEnabled=false"' "$response"
DOTNET_STARTUP_HOOKS="$hook" dotnet "$out/ComposeWatchProbe.dll" early
DOTNET_STARTUP_HOOKS="$hook" dotnet "$out/ComposeWatchProbe.dll" late
