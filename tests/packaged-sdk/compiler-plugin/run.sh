#!/usr/bin/env bash
# Exercise real Kotlin FIR and IR extensions from a NuGet dependency, not a CLR plugin assembly.
set -euo pipefail
src=$(cd "$(dirname "$0")" && pwd)
feed=$(realpath "$1"); ver=$2
mkdir "$3"; ws=$(realpath "$3"); cd "$ws"
mkdir app fixture feed native library
export NUGET_PACKAGES="$ws/packages"
cat > NuGet.Config <<EOF
<configuration><packageSources><clear/><add key="dotkt" value="$feed"/><add key="fixture" value="$ws/feed"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>
EOF
cat > global.json <<EOF
{"sdk":{"version":"10.0.100","rollForward":"latestFeature"},"msbuild-sdks":{"DotKt.Sdk":"$ver"}}
EOF
cp "$src"/{App.kt,Calls.kt,App.ktproj} app/
cp "$src"/{Library.kt,Library.ktproj} library/
cp "$src/../../interop/producer/InheritedStatics.cs" native/
cp "$src/CompositeRef.cs" native/
printf '%s\n' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../library/Library.ktproj"/></ItemGroup></Project>' > native/Native.csproj
cp "$src"/Fixture.* fixture/
# Build the plugin with the JVM compiler distributed by the package being tested.
unzip -q "$feed/DotKt.Toolchain.$ver.nupkg" 'tools/kotc/*' 'tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib'
lib="$ws/tools/kotc/lib"
jars=("$lib"/*.jar); cp_arg=$(IFS=:; echo "${jars[*]}")
java -cp "$lib/*" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -no-stdlib -no-reflect \
    -classpath "$cp_arg" "$src/Plugin.kt" "$src/HiddenArgument.kt" -d classes
jar cf fixture/probe.jar -C classes . -C "$src" META-INF
# The plugin retains the marked function but replaces its entire body. The
# old literal must not acquire an edit edge to the surviving wrapper.
bash tools/kotc/bin/kotc -classpath tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib \
    -Xplugin=fixture/probe.jar -P 'plugin:dotkt.fixture:answer=edit probe' "$src/Edits.kt" -d edits -Xdotkt-edit-origins=edits.json
jq -e 'def linked($value): (.documents[0].literals[] | select(.value == $value) | .ownerPath) as $path |
    any(.origins[]; .path == $path); linked("882") and (linked("881") | not)' edits.json >/dev/null
bash tools/kotc/bin/kotc -classpath tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib \
    -Xplugin=fixture/probe.jar -P 'plugin:dotkt.fixture:answer=from direct kotc' app/App.kt -d direct -P plugin:dotkt:bir-format=json
grep -Fq 'from direct kotc' direct/App.bir.json
jq -e '[.. | objects | select(.k? == "new" and .type.name? == "fixture.Box" and .type.args[0].name? == "kotlin.String")] |
    length == 1 and .[0].argTypes == [{"t":"fqn","name":"kotlin.String"}]' direct/App.bir.json >/dev/null
python3 "$src/worker.py" tools/kotc/bin/kotc tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib fixture/probe.jar worker
for pkg in Plugin Consumer; do dotnet pack "fixture/Fixture.$pkg.nuspec" -o feed; done
# Keep the native reference fixed; only plugin registrations may invalidate the
# incremental checks below, not a ProjectReference rebuild with different globals.
dotnet build native/Native.csproj
dotnet restore app/App.ktproj --configfile NuGet.Config
compile() { dotnet build app/App.ktproj -p:DotKtBirFormat=json --no-restore -v:minimal "$@"; }
run() { dotnet app/bin/Debug/net10.0/App.dll; }
compile > initial.log || { tail -60 initial.log; exit 1; }
# CompositeBox has one Kotlin parameter but two CLR slots. Retain the selected
# native method instead of reconstructing its open signature from that view.
jq -e 'any(.. | objects; .k? == "callStatic" and .method? == "Replace" and .target.ownerType.assembly? == "Native"
    and (.target.nativeMethodKey? | type == "string" and length > 0))' \
    app/obj/Debug/net10.0/bir/Calls.bir.json >/dev/null
test "$(run)" = 'from the package'
bash "$src/../../run-ilverify.sh" app/bin/Debug/net10.0/{App,Library}.dll
# Annotation resolution loads the dependency's type before the plugin
# announces a generated namesake. Keep the common reference and both
# platform references distinct at the FIR/BIR boundary.
DOTKT_DECLARATION_MODULE=IdentityClient bash tools/kotc/bin/kotc \
    -classpath "tools/stdlib/net10.0/kotlin-stdlib-clr-frontend.klib:app/obj/Debug/net10.0/klib/Library.klib" \
    -Xplugin=fixture/probe.jar -P 'plugin:dotkt.fixture:answer=unused in identity fixture' \
    "-Xcommon-sources=$src/IdentityCommon.kt" -Xmulti-platform \
    "$src/IdentityCommon.kt" "$src/IdentityPlatform.kt" -d classifier-identity -P plugin:dotkt:bir-format=json
jq -e '.methods[] | select(.name == "importedBox") | .ret.kotlinAssembly == "Library"' \
    classifier-identity/IdentityCommon.bir.json >/dev/null
jq -e '.methods[] | select(.name == "platformReadsImportedBox")
    | [.. | objects | select(.t? == "fqn" and (.name | startswith("pluginprobe.api.CompositeBox")))] as $types
    | ($types | length) > 0 and all($types[]; .kotlinAssembly == "Library" and (.name | contains("$dotkt$") | not))' \
    classifier-identity/IdentityPlatform.bir.json >/dev/null
# localBox uses LocalGeneratedBox in both slots. Its expansion must select the
# generated classifier in this module, not the namesake imported from Library.
jq -e '.methods[] | select(.name == "localBox") | .ret.of
    | .name == "pluginprobe.api.CompositeBox" and .kotlinAssembly == null and .assembly == null' \
    classifier-identity/IdentityPlatform.bir.json >/dev/null
dotnet msbuild app/App.ktproj -getItem:UpToDateCheckInput | grep -F 'compiler plugin.jar' >/dev/null
rsp=app/obj/Debug/net10.0/dotkt-plugins.rsp
test "$(grep -c -- '-Xplugin=' "$rsp")" = 1
compile -p:DuplicatePlugin=true > unchanged.log
! grep -Fq 'DotKt: compiling' unchanged.log || exit 1
compile '-p:FixtureAnswer=space%20a%22b%5Cc%3Bd%2Ce' -p:RepeatOption=true > changed.log
test "$(run)" = 'space a"b\c;d,e|second'
# Replace only the JAR bytes, preserving its path and mtime. Do this to a project
# file, never to a restored package. The compiler must rerun even though the
# app's Kotlin sources and the option string are unchanged.
local_jar="$ws/local,plugin.jar"
jar_property="-p:FixturePluginPath=${local_jar//,/%2C}"
cp fixture/probe.jar "$local_jar"
compile "$jar_property" > local.log
touch -r "$local_jar" jar.timestamp
touch new-resource
jar uf "$local_jar" new-resource
touch -r jar.timestamp "$local_jar"
compile "$jar_property" > replaced.log
grep -Fq 'DotKt: compiling' replaced.log
test "$(run)" = 'from the package'
# Removing inputs must invalidate the previous success. Recover between the two
# negative probes so each starts from its own green incremental build.
if compile "$jar_property" -p:WithoutOption=true > removed-option.log 2>&1; then exit 1; fi
grep -iq 'required plugin option not present: dotkt.fixture:answer' removed-option.log
compile > restored.log
if compile -p:WithoutPlugin=true -p:WithoutOption=true > removed-jar.log 2>&1; then exit 1; fi
grep -Fq 'generatedAnswer' removed-jar.log
echo 'direct, NuGet, generated runtime value and incremental registration: PASS'
