#!/usr/bin/env bash
# Compile a C# 15 consumer against the Kotlin library's reference assembly.
set -euo pipefail
work=$1
mkdir -p "$work/lib" "$work/csharp" "$work/kotlin"
cd "$work"
cat > lib/ExportedIndexers.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework><ProduceReferenceAssembly>true</ProduceReferenceAssembly>
  </PropertyGroup>
</Project>
EOF
cat > lib/Api.kt <<'EOF'
package exportindexers

class Bag(var number: Int = 0)

operator fun Bag.get(index: Int): Int = number + index
operator fun Bag.get(index: String): Int = number + index.length
fun Bag.get(index: Boolean): Int = number + if (index) 100 else -100

open class Payload
class Item : Payload()
class Box<T : Payload>(var value: T)

operator fun <T : Payload> Box<T>.get(index: Int): T {
    check(index == 0)
    return value
}
operator fun <T : Payload> Box<T>.set(index: Int, item: T) {
    check(index == 0)
    value = item
}
EOF
cat > lib/Writes.kt <<'EOF'
package exportindexers

operator fun Bag.set(index: Int, value: Int) { number = value - index }
operator fun Bag.set(row: Int, col: Int, value: Int) { number = value - row - col }
EOF
cat > csharp/Use.csproj <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><LangVersion>15</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../lib/ExportedIndexers.ktproj" />
    <Compile Include="obj/Negative.cs" Condition="'$(CheckNegative)' == 'true'" />
  </ItemGroup>
</Project>
EOF
cat > csharp/Program.cs <<'EOF'
using System;
using exportindexers;

var bag = new Bag(0);
bag[3] = 17;
if (bag[2] != 16 || bag["hello"] != 19 || ApiKt.get(bag, true) != 114)
    throw new Exception("Wrong indexer overload or ordinary get result");
bag[2, 3] = 12;
if (bag[0] != 7) throw new Exception("Wrong multi-index setter");
WritesKt.set(bag, 4, 31);
if (ApiKt.get(bag, 1) != 28 || bag[1] != 28)
    throw new Exception("The original static calls no longer agree with the indexer");

var initial = new Item();
var box = new Box<Item, Item>(initial);
Item first = box[0];
var replacement = new Item();
box[0] = replacement;
if (!ReferenceEquals(first, initial) || !ReferenceEquals(box[0], replacement))
    throw new Exception("Wrong generic indexer result");
EOF
dotnet build csharp/Use.csproj --nologo
dotnet csharp/bin/Debug/net11.0/Use.dll

cat > csharp/obj/Negative.cs <<'EOF'
using exportindexers;
static class Negative { public static int Read(Bag bag) => bag[true]; }
EOF
if dotnet build csharp/Use.csproj --no-restore --nologo -p:CheckNegative=true >negative.log 2>&1; then
    echo 'Unexpectedly exported an ordinary Kotlin get as a C# extension indexer' >&2
    exit 1
fi
if ! grep -m1 -E 'Negative\.cs\(2,[0-9]+\): error (CS0021|CS1503):' negative.log; then
    cat negative.log >&2
    exit 1
fi

# Consume the implementation as a DLL so Kotlin must recover the original declarations.
cat > kotlin/Use.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <Reference Include="ExportedIndexers" HintPath="../lib/bin/Debug/net11.0/ExportedIndexers.dll" />
  </ItemGroup>
</Project>
EOF
cat > kotlin/Program.kt <<'EOF'
import exportindexers.*

fun main() {
    val bag = Bag(0)
    bag[3] = 17
    check(bag[2] == 16 && bag["hello"] == 19 && bag.get(true) == 114)
    val initial = Item()
    val box = Box(initial)
    check(box[0] === initial)
    val replacement = Item()
    box[0] = replacement
    check(box[0] === replacement)
}
EOF
dotnet build kotlin/Use.ktproj --nologo
dotnet kotlin/bin/Debug/net11.0/Use.dll
