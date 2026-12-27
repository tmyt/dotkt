#!/usr/bin/env bash
# Same SDK-resolved resources, inspected on the intermediate implementation before any post-processing.
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
feed="$(realpath "$1")"
mkdir "$3"
ws="$(realpath "$3")"
mkdir "$ws/control" "$ws/lib"
cat > "$ws/nuget.config" <<EOF
<configuration><config><add key="globalPackagesFolder" value="$ws/packages" /></config>
<fallbackPackageFolders><clear /></fallbackPackageFolders>
<packageSources><clear /><add key="local" value="$feed" /></packageSources></configuration>
EOF
for dir in "$ws/control" "$ws/lib"; do
  mkdir "$dir/Data"
  printf 'opaque\0\377' > "$dir/Data/sample file.bin"
  printf 'generated' > "$dir/blob"
  printf 'named' > "$dir/custom"
  printf 'ready' > "$dir/Generated.g.resources"
  printf 'not for embedding' > "$dir/Skip.resx"
  printf '<root><data name="Greeting"><value>Hello</value></data></root>' > "$dir/Labels.resx"
done
cat > "$ws/Resources.targets" <<'EOF'
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RootNamespace>My.Sample</RootNamespace>
    <EnableDefaultEmbeddedResourceItems>false</EnableDefaultEmbeddedResourceItems>
  </PropertyGroup>
  <ItemGroup>
    <EmbeddedResource Include="Labels.resx" />
    <EmbeddedResource Include="Skip.resx" GenerateResource="false" />
    <EmbeddedResource Include="Generated.g.resources" Type="Resx" GenerateResource="false"
                      OutputResource="Generated.g.resources" ManifestResourceName="Generated.g.resources" />
    <EmbeddedResource Include="Data/sample file.bin" Access="private" />
    <EmbeddedResource Include="custom" LogicalName="!Custom" />
    <EmbeddedResource Include="blob" LogicalName="Late.Name" Condition="'$(RemoveBlob)' != 'true' and '$(MSBuildProjectExtension)' == '.csproj'" />
    <EmbeddedResource Include="extra" LogicalName="Invalid" Access="privte" Condition="'$(BadAccess)' == 'true'" />
    <EmbeddedResource Include="extra" LogicalName="!Custom" Condition="'$(Duplicate)' == 'true'" />
    <EmbeddedResource Include="extra" LogicalName="DotKt.KotlinMetadata" Condition="'$(Reserved)' == 'true'" />
    <EmbeddedResource Include="extra.fr.txt" Condition="'$(Localized)' == 'true'" />
  </ItemGroup>
</Project>
EOF
cp "$fixture/Compare.cs" "$ws/control/"
# A package or project can add a resolved item after the SDK's own name generation.
cat > "$ws/lib/Directory.Build.targets" <<'EOF'
<Project>
  <Target Name="AddLateResource" BeforeTargets="CoreCompile" Condition="'$(RemoveBlob)' != 'true'">
    <ItemGroup><EmbeddedResource Include="blob" ManifestResourceName="Late.Name" /></ItemGroup>
  </Target>
</Project>
EOF
cat > "$ws/control/Oracle.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <Import Project="../Resources.targets" />
</Project>
EOF
printf 'class Sample\n' > "$ws/lib/Sample.kt"
printf '<Project Sdk="DotKt.Sdk/%s">\n' "$2" > "$ws/lib/Lib.ktproj"
cat >> "$ws/lib/Lib.ktproj" <<'EOF'
  <Import Project="../Resources.targets" />
  <PropertyGroup>
    <ProduceReferenceAssembly>true</ProduceReferenceAssembly>
    <TargetsTriggeredByCompilation>CheckResources</TargetsTriggeredByCompilation>
  </PropertyGroup>
  <Target Name="CheckResources">
    <Exec Command="dotnet ../control/bin/Debug/net10.0/Oracle.dll &quot;@(IntermediateAssembly)&quot; &quot;@(IntermediateRefAssembly)&quot;" />
  </Target>
</Project>
EOF

control() { dotnet build "$ws/control/Oracle.csproj" -v:q "$@"; }
build() { dotnet build "$ws/lib/Lib.ktproj" -v:minimal "$@" | tee "$ws/result.log"; }
frontend_state() { stat -c '%y' "$ws/lib/obj/Debug/net10.0/bir/.stamp"; }
check_resource_edit() {
  grep -Fq 'DotKt: lowering BIR and emitting CIL' "$ws/result.log"
  grep -q "Compared $1 resources" "$ws/result.log"
  [[ "$front_before" == "$(frontend_state)" ]] || { echo 'resource edit recompiled Kotlin' >&2; exit 1; }
  if grep -Fq 'DotKt: compiling' "$ws/result.log"; then exit 1; fi
}
control
build
grep -q 'Compared 5 resources' "$ws/result.log"
front_before="$(frontend_state)"
build --no-restore
if grep -Eq 'DotKt: (compiling|lowering|emitting)' "$ws/result.log"; then exit 1; fi
for dir in "$ws/control" "$ws/lib"; do printf 'changed' >> "$dir/Data/sample file.bin"; done
control --no-restore
build --no-restore
check_resource_edit 5
for dir in "$ws/control" "$ws/lib"; do
  printf '<root><data name="Greeting"><value>Updated</value></data></root>' > "$dir/Labels.resx"
done
control --no-restore
build --no-restore -t:Compile
check_resource_edit 5
control --no-restore -p:RemoveBlob=true
build --no-restore -p:RemoveBlob=true
check_resource_edit 4
touch "$ws/lib/extra" "$ws/lib/extra.fr.txt"
# These item errors belong to WriteAssemblyOptions. Use the restored SDK project
# without scheduling KotlinCompile or emission. Keep the empty-project build below.
options() { dotnet msbuild "$ws/lib/Lib.ktproj" -t:DotKtComputeEmitOptions -nologo -v:minimal "$@" | tee "$ws/result.log"; }
if options -p:Duplicate=true; then exit 1; fi
grep -q "duplicate manifest resource name '!Custom'" "$ws/result.log"
if options -p:Localized=true; then exit 1; fi
grep -q 'culture-specific EmbeddedResource.*extra.fr.txt' "$ws/result.log"
if options -p:BadAccess=true; then exit 1; fi
grep -q 'Access must be public or private' "$ws/result.log"
# The SDK must reserve the name even before the first Kotlin file is added.
mv "$ws/lib/Sample.kt" "$ws/lib/Sample.disabled"
if build --no-restore -p:Reserved=true; then exit 1; fi
grep -q "'DotKt.KotlinMetadata' is reserved by the compiler" "$ws/result.log"
