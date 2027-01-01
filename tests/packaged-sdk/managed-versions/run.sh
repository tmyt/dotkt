#!/usr/bin/env bash
# Compare managed version identity/attributes with the same SDK's C# output, including incremental switches.
set -euo pipefail
REPO="$(cd "$(dirname "$0")/../../.." && pwd)"
feed="$(realpath "$1")"; version="$2"
mkdir "$3" # Fresh caller-owned workspace only.
ws="$(realpath "$3")"; kt="$ws/Kotlin app"; cs="$ws/CSharp control"
mkdir "$kt" "$cs"
cat > "$ws/nuget.config" <<EOF
<configuration><config><add key="globalPackagesFolder" value="$ws/packages" /></config>
<fallbackPackageFolders><clear /></fallbackPackageFolders>
<packageSources><clear /><add key="local" value="$feed" /></packageSources></configuration>
EOF
for spec in "DotKt.Sdk/$version|$kt/App.ktproj" "Microsoft.NET.Sdk|$cs/Control.csproj"; do
  sdk="${spec%%|*}"; project="${spec#*|}"
  cat > "$project" <<'EOF'
<Project Sdk="SDK_PLACEHOLDER"><PropertyGroup>
  <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>Versioned</AssemblyName>
  <InformationalVersion Condition="'$(ProbeInfo)' != ''">$(ProbeInfo)</InformationalVersion>
  <InformationalVersion Condition="'$(SpecialVersion)' == 'true'">build &quot;quoted&quot; ' \ path &amp; Ω;tail</InformationalVersion>
</PropertyGroup>
<ItemGroup Condition="'$(CustomVersionAttributes)' == 'true'">
  <AssemblyAttribute Include="System.Reflection.AssemblyFileVersionAttribute"><_Parameter1>6.7.8.9</_Parameter1></AssemblyAttribute>
  <AssemblyAttribute Include="System.Reflection.AssemblyInformationalVersionAttribute"><_Parameter1>custom</_Parameter1></AssemblyAttribute>
</ItemGroup>
<ItemGroup Condition="'$(EmptyVersionAttributes)' == 'true'">
  <AssemblyAttribute Include="System.Reflection.AssemblyFileVersionAttribute"><_Parameter1></_Parameter1></AssemblyAttribute>
  <AssemblyAttribute Include="System.Reflection.AssemblyInformationalVersionAttribute"><_Parameter1></_Parameter1></AssemblyAttribute>
</ItemGroup>
<ItemGroup Condition="'$(EvaluatedVersionAttributes)' == 'true'">
  <AssemblyAttribute Include="System.Reflection.AssemblyInformationalVersionAttribute"><_Parameter1>$([System.String]::Concat('custom', '-evaluated'))</_Parameter1></AssemblyAttribute>
</ItemGroup>
<ItemGroup Condition="'$(ShortVersionAttributes)' == 'true'">
  <AssemblyAttribute Include="System.Reflection.AssemblyFileVersion"><_Parameter1>6.7.8.9</_Parameter1></AssemblyAttribute>
  <AssemblyAttribute Include="System.Reflection.AssemblyInformationalVersion"><_Parameter1>custom-short</_Parameter1></AssemblyAttribute>
</ItemGroup>
<ItemGroup Condition="'$(UnqualifiedVersionAttributes)' == 'true'">
  <AssemblyAttribute Include="AssemblyVersion"><_Parameter1>1.2.3.4</_Parameter1></AssemblyAttribute>
  <AssemblyAttribute Include="AssemblyFileVersionAttribute"><_Parameter1>6.7.8.9</_Parameter1></AssemblyAttribute>
  <AssemblyAttribute Include="global::System.Reflection.AssemblyInformationalVersionAttribute"><_Parameter1>custom-unqualified</_Parameter1></AssemblyAttribute>
</ItemGroup>
</Project>
EOF
  sed -i "s|SDK_PLACEHOLDER|$sdk|" "$project"
done
printf '%s\n' 'class Versioned { fun value(): String = "versioned" }' 'fun main() { println(Versioned().value()) }' > "$kt/Program.kt"
printf '%s\n' 'public class Versioned { public string value() => "versioned"; public static void Main() => System.Console.WriteLine("versioned"); }' > "$cs/Program.cs"
inspector="${4:-}"
if [[ -z "$inspector" ]]; then
  dotnet build "$REPO/tests/packaged-sdk/application-manifest/ManifestInspector.csproj" -o "$ws/inspector" -v:q --nologo > "$ws/inspector.log" 2>&1
  inspector="$ws/inspector/ManifestInspector.dll"
fi
inspect() { dotnet "$inspector" "$@"; }
cp "$REPO/tests/packaged-sdk/probe-emit-options.targets" "$kt/Directory.Build.targets"
build() {
  local project="$1" stage="$2"; shift 2
  local no_csc=()
  [[ "$project" != *.ktproj ]] || no_csc=(-p:UseSharedCompilation=false -p:CscToolExe=dotkt-csc-must-not-run)
  dotnet build "$project" -v:q --nologo "${no_csc[@]}" "$@" > "$ws/$stage.log" 2>&1
}
out="bin/Debug/net10.0"; obj="obj/Debug/net10.0"
defaults=(-p:IncludeSourceRevisionInInformationalVersion=false)
resolve() {
  local stage="$1"; shift
  dotnet msbuild "$kt/App.ktproj" -t:ProbeEmitOptions -nologo -v:q \
    -p:DotKtEmitOptionsManifest="$obj/probe.txt" -p:NoWin32Manifest=true "${defaults[@]}" "$@" > "$ws/$stage.log" 2>&1
}
options() {
  local stage="$1" identity="$2" file="$3" info="$4"; shift 4
  resolve "$stage" "$@"
  inspect --version-options "$identity" "$file" "$info" "$kt/$obj/probe.json"
}
pair() {
  local stage="$1"; shift
  build "$kt/App.ktproj" "$stage" "${defaults[@]}" "$@"
  build "$cs/Control.csproj" "control-$stage" --no-incremental "${defaults[@]}" "$@"
  inspect --managed-match "$cs/$out/Versioned.dll" "$kt/$out/Versioned.dll"
  inspect --resources "$cs/$out/Versioned.dll" "$kt/$out/Versioned.dll"
  inspect --kotlin "$kt/$out/Versioned.dll"
}
check() { inspect --managed "$@" "$kt/$out/Versioned.dll"; }
state() { stat -c '%y' "$kt/$out/Versioned.dll" "$kt/$obj/dotkt-backend.stamp" "$kt/$obj/dotkt-emit-options.txt"; }
frontend() { stat -c '%y' "$kt/$obj/bir/.stamp"; }

pair default
check 1.0.0.0 1.0.0.0 1.0.0
front_before="$(frontend)"
explicit=(-p:AssemblyVersion=2.3.4.5 -p:FileVersion=5.4.3.2 -p:InformationalVersion=7.8.9-preview+test)
pair explicit "${explicit[@]}"
check 2.3.4.5 5.4.3.2 7.8.9-preview+test
before="$(state)"
build "$kt/App.ktproj" no-op "${defaults[@]}" "${explicit[@]}"
[[ "$before" == "$(state)" ]] || { echo 'version no-op changed outputs' >&2; exit 1; }
pair changed -p:AssemblyVersion=3.4.5.6 -p:FileVersion=6.5.4.3 -p:InformationalVersion=8.9.0-test
check 3.4.5.6 6.5.4.3 8.9.0-test
options version 4.5.6.0 4.5.6.0 4.5.6-preview -p:Version=4.5.6-preview
options prefix-suffix 5.6.7.0 5.6.7.0 5.6.7-beta -p:VersionPrefix=5.6.7 -p:VersionSuffix=beta
options dotted-prerelease 5.6.7.0 5.6.7.0 5.6.7-preview.1.2 -p:VersionPrefix=5.6.7 -p:VersionSuffix=preview.1.2
options revision 1.0.0.0 1.0.0.0 1.2.3+deadbeef -p:ProbeInfo=1.2.3 -p:SourceRevisionId=deadbeef -p:IncludeSourceRevisionInInformationalVersion=true
options revision-plus 1.0.0.0 1.0.0.0 1.2.3+meta.deadbeef -p:ProbeInfo=1.2.3+meta -p:SourceRevisionId=deadbeef -p:IncludeSourceRevisionInInformationalVersion=true
options revision-disabled 1.0.0.0 1.0.0.0 1.2.3 -p:ProbeInfo=1.2.3 -p:SourceRevisionId=deadbeef
pair special -p:SpecialVersion=true
options custom-attributes 1.0.0.0 6.7.8.9 custom -p:CustomVersionAttributes=true -p:GenerateAssemblyFileVersionAttribute=false -p:GenerateAssemblyInformationalVersionAttribute=false
options evaluated-attributes 1.0.0.0 1.0.0.0 custom-evaluated -p:EvaluatedVersionAttributes=true -p:GenerateAssemblyInformationalVersionAttribute=false
options short-attributes 1.0.0.0 6.7.8.9 custom-short -p:ShortVersionAttributes=true -p:GenerateAssemblyFileVersionAttribute=false -p:GenerateAssemblyInformationalVersionAttribute=false
options unqualified-attributes 1.2.3.4 6.7.8.9 custom-unqualified -p:UnqualifiedVersionAttributes=true -p:GenerateAssemblyVersionAttribute=false -p:GenerateAssemblyFileVersionAttribute=false -p:GenerateAssemblyInformationalVersionAttribute=false
if resolve duplicate-kt -p:UnqualifiedVersionAttributes=true ||
   build "$cs/Control.csproj" duplicate-cs -p:UnqualifiedVersionAttributes=true; then
  echo 'Duplicate qualified/unqualified version attributes unexpectedly accepted' >&2; exit 1
fi
grep -q 'Duplicate' "$ws/duplicate-kt.log"
grep -q 'Duplicate' "$ws/duplicate-cs.log"
pair empty-attributes -p:EmptyVersionAttributes=true -p:GenerateAssemblyFileVersionAttribute=false -p:GenerateAssemblyInformationalVersionAttribute=false
check 1.0.0.0 '' ''
options no-file-version 1.0.0.0 '<absent>' 1.0.0 -p:GenerateAssemblyFileVersionAttribute=false
options no-informational-version 1.0.0.0 1.0.0.0 '<absent>' -p:GenerateAssemblyInformationalVersionAttribute=false
options no-assembly-version 0.0.0.0 1.0.0.0 1.0.0 -p:GenerateAssemblyVersionAttribute=false
pair no-assembly-info -p:GenerateAssemblyInfo=false -p:CustomVersionAttributes=true "${explicit[@]}"
check 0.0.0.0 '<absent>' '<absent>'
pair reenabled "${explicit[@]}"
check 2.3.4.5 5.4.3.2 7.8.9-preview+test
# Wildcards expand once during emission. Validate against the actual invocation's local clock interval rather
# than requiring a throwaway C# provider or comparing to a later C# compilation across a two-second boundary.
wildcard_started="$(date +%s)"
build "$kt/App.ktproj" wildcard "${defaults[@]}" '-p:AssemblyVersion=2.3.*' -p:FileVersion=2.3.0.0 -p:Deterministic=false
inspect --wildcard "$wildcard_started" "$(date +%s)" "$kt/$out/Versioned.dll"
pair library -p:OutputType=Library "${explicit[@]}"
[[ "$front_before" == "$(frontend)" ]] || { echo 'version options recompiled Kotlin' >&2; exit 1; }
for project in "$kt/App.ktproj" "$cs/Control.csproj"; do
  dotnet publish "$project" -c Debug --no-restore -v:q --nologo "${defaults[@]}" "${explicit[@]}" -p:OutputType=Library >> "$ws/publish.log" 2>&1
done
inspect --managed-match "$cs/$out/publish/Versioned.dll" "$kt/$out/publish/Versioned.dll"
publish_before="$(state)"
dotnet publish "$kt/App.ktproj" -c Debug --no-build -v:q --nologo "${defaults[@]}" "${explicit[@]}" -p:OutputType=Library > "$ws/publish-no-build.log" 2>&1
[[ "$publish_before" == "$(state)" ]] || { echo 'no-build publish regenerated the library' >&2; exit 1; }
inspect --managed-match "$cs/$out/publish/Versioned.dll" "$kt/$out/publish/Versioned.dll"
inspect --kotlin "$kt/$out/publish/Versioned.dll"

# These options must not advertise the removed C# compiler's nonexistent XML output to publish or pack.
for operation in build publish; do
  dotnet "$operation" "$kt/App.ktproj" -v:q --nologo "${defaults[@]}" "${explicit[@]}" -p:OutputType=Library -p:GenerateDocumentationFile=true > "$ws/documentation-$operation.log" 2>&1
done
documentation_before="$(state)"
dotnet publish "$kt/App.ktproj" --no-build -v:q --nologo -p:GenerateDocumentationFile=true -p:OutputType=Library > "$ws/documentation-no-build.log" 2>&1
dotnet pack "$kt/App.ktproj" --no-build -v:q --nologo -p:GenerateDocumentationFile=true -p:OutputType=Library -p:IsPackable=true -o "$ws/documentation-pack" > "$ws/documentation-pack.log" 2>&1
# Check the published dependencies, not just the producer's restore inputs.
python3 - "$version" "$ws/documentation-pack/"*.nupkg <<'PY'
import sys, xml.etree.ElementTree as ET, zipfile
_, version, package = sys.argv
with zipfile.ZipFile(package) as archive:
    spec, = (name for name in archive.namelist() if name.endswith(".nuspec"))
    dependencies = ET.fromstring(archive.read(spec)).findall(".//{*}dependency")
dotkt = [(row.get("id"), row.get("version")) for row in dependencies if row.get("id").startswith("DotKt.")]
if dotkt != [("DotKt.Stdlib", version)]:
    sys.exit(f"Expected only a minimum DotKt.Stdlib {version} dependency, got {dotkt}")
PY
[[ "$documentation_before" == "$(state)" ]] || { echo 'no-build documentation operations regenerated the library' >&2; exit 1; }
[[ ! -e "$kt/$out/Versioned.xml" && ! -e "$kt/$out/publish/Versioned.xml" ]]
inspect --kotlin "$kt/$out/publish/Versioned.dll"

# An irrelevant C# compiler-host option may come from shared props; it must not introduce missing file inputs.
build "$kt/App.ktproj" framework-option "${defaults[@]}" "${explicit[@]}" -p:OutputType=Library -p:BuildWithNetFrameworkHostedCompiler=true
framework_before="$(state)"
build "$kt/App.ktproj" framework-option-noop "${defaults[@]}" "${explicit[@]}" -p:OutputType=Library -p:BuildWithNetFrameworkHostedCompiler=true
[[ "$framework_before" == "$(state)" ]] || { echo 'C# compiler host option broke no-op emission' >&2; exit 1; }
[[ "$front_before" == "$(frontend)" ]] || { echo 'documentation/host options recompiled Kotlin' >&2; exit 1; }

# Separately compiled Kotlin and C# consumers must encode the producer's nonzero AssemblyRef version and run.
for spec in "DotKt.Sdk/$version|Kotlin consumer|Consumer.ktproj" "Microsoft.NET.Sdk|CSharp consumer|Consumer.csproj"; do
  sdk="${spec%%|*}"; rest="${spec#*|}"; consumer="$ws/${rest%%|*}"; project="${rest#*|}"
  mkdir "$consumer"
  cat > "$consumer/$project" <<EOF
<Project Sdk="$sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
<ItemGroup><Reference Include="Versioned"><HintPath>$kt/$out/Versioned.dll</HintPath></Reference></ItemGroup></Project>
EOF
  if [[ "$project" == *.ktproj ]]; then printf '%s\n' 'fun main() { println(Versioned().value()) }' > "$consumer/Program.kt"
  else printf '%s\n' 'System.Console.WriteLine(new Versioned().value());' > "$consumer/Program.cs"; fi
  build "$consumer/$project" "${rest%%|*}"
  inspect --reference-version Versioned 2.3.4.5 "$consumer/$out/Consumer.dll"
  [[ "$(dotnet "$consumer/$out/Consumer.dll")" == versioned ]] || { echo 'versioned consumer failed' >&2; exit 1; }
  bash "$REPO/tests/run-ilverify.sh" "$consumer/$out/Consumer.dll"
done
bash "$REPO/tests/run-ilverify.sh" "$kt/$out/Versioned.dll"
echo 'managed-versions: PASS (SDK/C# parity, opt-outs, revision IDs, wildcards, incremental, publish and DLL consumers)'
