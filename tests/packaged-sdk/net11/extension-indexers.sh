#!/usr/bin/env bash
# Invoked under the packaged .NET 11 gate's NuGet config and global.json.
set -euo pipefail
work=$1
mkdir -p "$work/lib" "$work/implementation" "$work/reference"
cd "$work"
cat > lib/Indexers.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework><LangVersion>15</LangVersion>
    <Nullable>enable</Nullable><ProduceReferenceAssembly>true</ProduceReferenceAssembly>
  </PropertyGroup>
</Project>
EOF
cat > lib/Indexers.cs <<'EOF'
using System.Runtime.CompilerServices;
namespace ExtensionIndexers;
public sealed class Bag { public int Number; }
public sealed class NullableBag;
public sealed class Plain { public int this[int i] => i + 40; }
public class Payload(int value) { public int Value = value; }
public sealed class Box<T>(T initial) { public T Value = initial; }
public static class Extras
{
    extension(Bag bag)
    {
        public int this[int i] { get => bag.Number + i; set => bag.Number = value - i; }
        public int this[long i] { set => bag.Number = value - (int)i; }
        public static int Default() => 21;
    }
    extension(Bag other)
    {
        public int this[string i] => other.Number + i.Length;
        public int this[short i] { get => other.Number; private set => other.Number = value; }
        public static int Extra => 23;
    }
    extension(NullableBag bag)
    {
        public int this[string? i] => 1;
        public int this[object? i] => 2;
    }
    extension<T>(Box<T> box) where T : Payload
    {
        [IndexerName("Slot")]
        public T this[int i] { get => box.Value; set => box.Value = value; }
    }
    extension(Plain plain) { public int this[int i] => -i; }

    public static int get_Item(Bag bag, double i) => -1;
    public static int get_Item(this NullableBag bag, string i, params object[] rest) => 3;
    public static int Current(this Bag bag) => bag.Number;
}
EOF
cat > Use.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <Reference Include="Indexers" HintPath="$(IndexersDll)" />
    <KotlinCompile Include="obj/Negative.kt" Condition="'$(CheckNegative)' == 'true'" />
  </ItemGroup>
</Project>
EOF
cat > Use.kt <<'EOF'
import ExtensionIndexers.*

fun nullableIndex(bag: NullableBag, index: String?) = bag[index]

fun main() {
    val bag = Bag()
    bag[3] = 17
    check(bag[2] == 16)
    check(bag["hello"] == 19)
    check(Bag.Default() + Bag.Extra == 44)
    bag[5L] = 15
    check(bag.Current() == 10)
    check(bag[0.toShort()] == 10)
    check(Extras.get_Item(bag, 2.0) == -1)
    val nullable = NullableBag()
    check(nullableIndex(nullable, null) == 1)
    check(nullable.get_Item("x") == 3)
    check(Plain()[2] == 42)
    val box = Box(Payload(3))
    check(box[0].Value == 3)
    box[0] = Payload(7)
    check(box[0].Value == 7)
}
EOF

dotnet build lib/Indexers.csproj --nologo
impl="$PWD/lib/bin/Debug/net11.0/Indexers.dll"
ref="$PWD/lib/obj/Debug/net11.0/ref/Indexers.dll"
for mode in implementation reference; do
    cp Use.ktproj Use.kt "$mode/"
    compile="$impl"
    if [[ $mode == reference ]]; then compile="$ref"; fi
    dotnet build "$mode/Use.ktproj" --nologo -p:IndexersDll="$compile"
    cp "$impl" "$mode/bin/Debug/net11.0/Indexers.dll"
    dotnet "$mode/bin/Debug/net11.0/Use.dll"
done

cat > implementation/obj/Negative.kt <<'EOF'
import ExtensionIndexers.*
fun unmarked(bag: Bag) = bag[2.0]
fun readOnly(bag: Bag) { bag["hello"] = 3 }
fun privateSetter(bag: Bag) { bag[0.toShort()] = 3 }
EOF
if dotnet build implementation/Use.ktproj --nologo -p:IndexersDll="$impl" -p:CheckNegative=true >negative.log 2>&1; then
    echo 'Unexpectedly accepted an unmarked accessor or a write to a read-only extension indexer' >&2
    exit 1
fi
grep -m1 -E 'Negative\.kt\(2,[0-9]+\): error (UNRESOLVED_REFERENCE|NONE_APPLICABLE|ARGUMENT_TYPE_MISMATCH)' negative.log
grep -m1 -E 'Negative\.kt\(3,[0-9]+\): error (UNRESOLVED_REFERENCE|NONE_APPLICABLE|ARGUMENT_TYPE_MISMATCH)' negative.log
grep -m1 -E 'Negative\.kt\(4,[0-9]+\): error (UNRESOLVED_REFERENCE|NONE_APPLICABLE|ARGUMENT_TYPE_MISMATCH)' negative.log
