#!/usr/bin/env bash
# Invoked by net11/run.sh; its enclosing workspace selects SDK 11 and the isolated feed.
set -euo pipefail
work=$1
mkdir -p "$work/native"
cd "$work"
cat > native/ClosedLibrary.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <LangVersion>15.0</LangVersion>
    <ProduceReferenceAssembly>true</ProduceReferenceAssembly>
  </PropertyGroup>
</Project>
EOF
cat > native/Hierarchy.cs <<'EOF'
namespace ClosedLibrary;

public closed class Root
{
    public int Code => 42;
}
public class Branch : Root;
public closed class GenericRoot<T>;
public class IntBranch : GenericRoot<int>;
public abstract class OpenRoot
{
    public int Code => 7;
}
EOF
dotnet build native/ClosedLibrary.csproj -c Release -v q --nologo
implementation="$PWD/native/bin/Release/net11.0/ClosedLibrary.dll"
reference="$PWD/native/obj/Release/net11.0/ref/ClosedLibrary.dll"
[[ -f "$implementation" && -f "$reference" ]]

for variant in implementation reference; do
    case "$variant" in
        implementation) selected="$implementation" ;;
        reference) selected="$reference" ;;
    esac
    mkdir -p "$variant"
    cat > "$variant/App.ktproj" <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <Reference Include="ClosedLibrary" HintPath="$(ClosedLibraryPath)" />
    <KotlinCompile Remove="Main.kt" Condition="'$(InvalidSource)' == 'true'" />
    <KotlinCompile Remove="Closed.kt" Condition="'$(InvalidSource)' != 'true'" />
  </ItemGroup>
</Project>
EOF
    cat > "$variant/Main.kt" <<'EOF'
import ClosedLibrary.Branch
import ClosedLibrary.OpenRoot
import ClosedLibrary.Root

class Indirect : Branch()
class Ordinary : OpenRoot()

fun code(root: Root): Int = root.Code

fun main() {
    check(code(Branch()) == 42)
    check(code(Indirect()) == 42)
    check(Ordinary().Code == 7)
}
EOF
    cat > "$variant/Closed.kt" <<'EOF'
import ClosedLibrary.Branch
import ClosedLibrary.GenericRoot
import ClosedLibrary.Root

typealias IntRoot = GenericRoot<Int>
class Direct : Root()
class ThroughAlias : IntRoot()
fun anonymous(): Root = object : Root() {}

fun notExhaustive(root: Root): Int = when (root) {
    is Branch -> 1
}
EOF
    dotnet build "$variant/App.ktproj" -p:ClosedLibraryPath="$selected" -v q --nologo
    cp "$implementation" "$variant/bin/Debug/net11.0/"
    dotnet "$variant/bin/Debug/net11.0/App.dll"

    log="$variant/invalid.log"
    if dotnet build "$variant/App.ktproj" --no-restore -p:ClosedLibraryPath="$selected" \
        -p:InvalidSource=true -v q --nologo > "$log" 2>&1; then
        echo "Direct Kotlin inheritance from a closed CLR class was accepted ($variant DLL)." >&2
        exit 1
    fi
    if ! grep -Eq "Closed.kt\(6,[0-9]+\): error UNSUPPORTED: .*closed CLR class 'Root'" "$log" ||
       ! grep -Eq "Closed.kt\(7,[0-9]+\): error UNSUPPORTED: .*closed CLR class 'GenericRoot'" "$log" ||
       ! grep -Eq "Closed.kt\(8,[0-9]+\): error UNSUPPORTED: .*closed CLR class 'Root'" "$log" ||
       ! grep -Fq "error NO_ELSE_IN_WHEN:" "$log"; then
        echo "Unexpected Kotlin diagnostics against the $variant DLL:" >&2
        cat "$log" >&2
        exit 1
    fi
done
