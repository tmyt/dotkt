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
@kotlin.clr.ClrName("ReadOffset")
operator fun Bag.get(index: Int, @IntroducedAt("2") key: String = ""): Int = number + index + key.length + 100
operator fun Bag.get(index: String): Int = number + index.length
fun Bag.get(index: Boolean): Int = number + if (index) 100 else -100

open class Payload
class Item : Payload()
class Box<T : Payload>(var value: T)

operator fun <T : Payload> T.get(index: Int): Int = index
operator fun <T : Payload> Box<T>.get(index: Int): T {
    check(index == 0)
    return value
}
operator fun <T : Payload> Box<T>.get(index: String): T? = if (index == "value") value else null
operator fun Bag.get(index: Double): Box<*> = Box(Item())
operator fun <T : Payload> Box<T>.set(index: Int, item: T) {
    check(index == 0)
    value = item
}

class Token<T>
inline operator fun <reified T> Token<T>.get(x: Any?): Boolean = x is T

class VarargBag
operator fun VarargBag.get(vararg indices: Int): Int = indices.size
EOF
cat > lib/Writes.kt <<'EOF'
package exportindexers

operator fun Bag.set(index: Int, value: Int) { number = value - index }
operator fun Bag.set(row: Int, col: Int, value: Int) { number = value - row - col }
operator fun Bag.set(key: () -> Int, value: Int) { number = value }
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
if (bag[0] != 7 || bag[2, "abc"] != 112)
    throw new Exception("Wrong authored one- or two-index accessor");
WritesKt.set(bag, 4, 31);
if (ApiKt.get(bag, 1) != 28 || bag[1] != 28)
    throw new Exception("The original static calls no longer agree with the indexer");

var initial = new Item();
var box = new Box<Item>(initial);
Item first = box[0];
var replacement = new Item();
box[0] = replacement;
Item nullable = box["value"];
if (!ReferenceEquals(first, initial) || !ReferenceEquals(box[0], replacement)
    || !ReferenceEquals(nullable, replacement) || box["missing"] is not null)
    throw new Exception("Wrong generic indexer result");
if (new Item()[9] != 9 || new VarargBag()[1, 2, 3] != 3)
    throw new Exception("Wrong constrained receiver or vararg indexer result");
Func<object> key = () => 1;
bag[key] = 23;
if (bag[0] != 23) throw new Exception("The function-indexed setter moved");
EOF
dotnet build csharp/Use.csproj --nologo
mkdir -p frozen-csharp
cp -a csharp/bin/Debug/net11.0/. frozen-csharp/
dotnet frozen-csharp/Use.dll

cat > csharp/obj/Negative.cs <<'EOF'
using exportindexers;
static class Negative
{
    public static int ReadOrdinary(Bag bag) => bag[true];
    public static object ReadProjected(Bag bag) => bag[1.5];
}
EOF
if dotnet build csharp/Use.csproj --no-restore --nologo -p:CheckNegative=true >negative.log 2>&1; then
    echo 'Unexpectedly exported ordinary and projected Kotlin getters as C# extension indexers' >&2
    exit 1
fi
for line in 4 5; do
    if ! grep -m1 -E "Negative\.cs\($line,[0-9]+\): error (CS0021|CS1503):" negative.log; then
        cat negative.log >&2
        exit 1
    fi
done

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
    val projected: Box<*> = bag[1.5]
    check(projected.value is Item)
}
EOF
dotnet build kotlin/Use.ktproj --nologo
dotnet kotlin/bin/Debug/net11.0/Use.dll

# Evolve the original String getter while giving fresh source a different
# short overload. Also add complementary reads and a disjoint receiver.
# A frozen C# call must keep its selected implementation in every case.
sed -i 's/^operator fun Bag.get(index: String): Int = number + index.length$/operator fun Bag.get(index: String, @IntroducedAt("2") offset: Int = 1): Int = number + index.length + offset - 1/' lib/Api.kt
grep -Fq 'operator fun Bag.get(index: String, @IntroducedAt("2")' lib/Api.kt
cat > lib/Reads.kt <<'EOF'
package exportindexers

operator fun Bag.get(index: String): Int = -1
operator fun Bag.get(row: Int, col: Int): Int = number + row + col
operator fun Bag.get(key: kotlin.reflect.KFunction0<Int>): Int = number
open class OtherPayload
operator fun <T : OtherPayload> T.get(index: Int): Int = index + 1
EOF
dotnet build lib/ExportedIndexers.ktproj --no-restore --nologo -o "$PWD/replacement"
if cmp -s replacement/ExportedIndexers.dll frozen-csharp/ExportedIndexers.dll; then
    echo 'The replacement is identical to the original DLL' >&2
    exit 1
fi
cp replacement/ExportedIndexers.dll frozen-csharp/ExportedIndexers.dll
dotnet frozen-csharp/Use.dll
