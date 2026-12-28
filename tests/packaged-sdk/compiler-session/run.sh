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

dotnet build app/App.ktproj --no-restore -v q --nologo
actual="$(dotnet app/bin/Debug/net10.0/App.dll)"
if [[ "$actual" != 'friend/generated/first' ]]; then echo "Unexpected CLI output: $actual" >&2; exit 1; fi

# The packaged gate only has the local NuGet feed, not the checkout's build/*-bin.
tools="$(dotnet msbuild app/App.ktproj -getProperty:DotKtToolchainDir -nologo)"
dotnet build "$fixture/Probe.csproj" -c Release --artifacts-path "$work/host-build" -o "$work/host" \
    "-p:RestoreConfigFile=$work/nuget.config" "-p:DotKtToolchainTools=$tools" -v q --nologo
DOTNET_MODIFIABLE_ASSEMBLIES=debug dotnet host/Probe.dll "$work/plan/plan.json" "$work/app"
