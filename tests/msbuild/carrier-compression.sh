#!/usr/bin/env bash
# The dev import owns the codec/replay matrix; the packaged SDK still runs
# a Debug consumer against a compressed DLL built by the restored Release SDK.
set -Eeuo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
work="${1:?scratch directory required}"
sdk="${2:-Microsoft.NET.Sdk}"
nuget_config="${3:-}"
mkdir -p "$work/producer" "$work/consumer"
trap 'echo "FAIL carrier-compression at line $LINENO; logs: $work" >&2' ERR
if [[ "$sdk" != Microsoft.NET.Sdk || -n "$nuget_config" ]]; then
	cp "${nuget_config:?packaged SDK smoke requires an isolated NuGet config}" "$work/nuget.config"
fi
for project in producer consumer; do
	cat > "$work/$project/$project.ktproj" <<EOF
<Project Sdk="$sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType Condition="'$project' == 'consumer'">Exe</OutputType>
    <DotKtCirFormat Condition="'$sdk' == 'Microsoft.NET.Sdk'">json</DotKtCirFormat>
    <ProduceReferenceAssembly Condition="'$project' == 'producer'">true</ProduceReferenceAssembly>
  </PropertyGroup>
EOF
	if [[ "$sdk" == Microsoft.NET.Sdk ]]; then
		printf '  <Import Project="%s/eng/KotlinClr.targets" />\n' "$ROOT" >> "$work/$project/$project.ktproj"
	fi
	if [[ "$project" == consumer ]]; then
		cat >> "$work/$project/$project.ktproj" <<'EOF'
  <ItemGroup>
    <Reference Include="producer"><HintPath>$(ProducerImage)</HintPath></Reference>
  </ItemGroup>
EOF
	fi
	if [[ "$project" == producer && "$sdk" == Microsoft.NET.Sdk ]]; then
		printf '  <Import Project="%s/tests/msbuild/backend-replay-inputs.targets" />\n' "$ROOT" >> "$work/$project/$project.ktproj"
	fi
	printf '</Project>\n' >> "$work/$project/$project.ktproj"
done
python3 - "$work/producer/Library.kt" <<'PY'
import pathlib,sys
text = 'x' * 512 + r'\uD800\u0000\uDFFF'
pathlib.Path(sys.argv[1]).write_text('''package compression
typealias LargeAlias = (String, String, String, String, String, String, String, String) -> String
fun relay(value: LargeAlias): LargeAlias = value
class Plain(val number: Int) {
    var label: String = "label"
    var transform: (Int) -> Int = { it }
    private var saved = 0
    fun unchanged(i: Int): Int { saved = i; return saved }
}
@kotlin.clr.ClrName("PhysicalName")
fun renamed(i: Int) = i + 1
fun renamed(s: String) = s + "!"
fun renamed(p: Plain): Int = p.number
class Container<out T>(val item: T) { class Nested(val n: Int) }
class FramedContainer<out T>(@kotlin.clr.ClrField val item: T?)
class Callback(val invoke: (String) -> String)
fun renamed(p: Container.Nested): Int = p.n
fun renamed(p: Array<Container.Nested>): Int = p[0].n
fun versionOf(s: String) = System.Version(s)
fun versionOf(v: System.Version): String = v.ToString()
fun String.labelLength() = length
fun <T : Annotation> boundedIdentity(value: T): T = value
interface LocalBound { fun value(): Int }
class Cell<T : LocalBound>(val item: T)
class Dependent<A, B : A>
fun <T : LocalBound> onlyBound(i: Int): Int = i
fun <U, T : LocalBound> mixedBounds(i: Int): Int = i
fun <T> arrayIdentity(input: Array<T>): Array<T> = input
class Outer<T>(val first: T) {
    inner class Inner<U>(var second: U) {
        fun update(value: U): T { second = value; return first }
    }
}
class Hidden private constructor(val n: Int) {
    companion object { fun make() = Hidden(7) }
}
fun <U, T : U> widen(value: T): U = value
class BoundValue : LocalBound { override fun value() = 3 }
fun <T : LocalBound> T.checkedIdentity(i: Int): T { check(value() == i); return this }
fun schedule(x: () -> Unit) { x() }
fun captured(x: () -> Unit): () -> Unit = { x() }
annotation class Label(val text: String)
enum class Choice(val code: Int) { First(10), Second(20) }
inline fun <reified E : Enum<E>> lookup(name: String): E = enumValueOf<E>(name)
var counter = 0
fun next(): Int { counter += 1; return counter }
inline fun <T> ordered(value: T, action: (T) -> T, first: Int = next(), second: Int = next(), marker: String = "''' + text + '''"): T {
    check(first == 1 && second == 2 && marker.length == 515)
    return action(value)
}
fun defaultText(value: String = "''' + text + '''"): String = value
// Unlike the scalar Constant for seed, this default needs a Kotlin expression.
private inline fun evaluate(block: () -> Int) = block()
fun answer(value: Int = evaluate { 42 }) = value
// Inline defaults carry the expression itself, not a call to a published evaluator.
inline fun tiny(seed: Int = 7, value: Int = seed): Int = value
''')
# The facade header belongs to Shared.kt, its linked MethodDef to SharedClr.kt.
directory = pathlib.Path(sys.argv[1]).parent
(directory / 'Shared.kt').write_text('package compression\nclass Shared\n')
(directory / 'SharedClr.kt').write_text('package compression\nfun shared() = 42\n')
PY
cat > "$work/consumer/Main.kt" <<'EOF'
import compression.*
fun main() {
    check(shared() == 42)
    check("abc".labelLength() == 3)
    check(boundedIdentity(Label("ok")).text == "ok")
    check(onlyBound<BoundValue>(5) == 5 && widen<LocalBound, BoundValue>(BoundValue()).value() == 3)
    check(mixedBounds<String, BoundValue>(6) == 6)
    val array = arrayOf("kept")
    check(arrayIdentity(array) === array)
    val inner = Outer("outer").Inner(1)
    check(inner.update(2) == "outer" && inner.second == 2)
    check(Hidden.make().n == 7)
    val item = BoundValue()
    check(item.checkedIdentity(3) === item)
    var called = false
    schedule(captured { called = true })
    check(called)
    val plain = Plain(5)
    plain.transform = { it + 1 }
    check(plain.transform(plain.number) == 6)
    check(renamed(plain) == 5)
    val container: Container<Any> = Container(Container.Nested(9))
    check(renamed(container.item as Container.Nested) == 9)
    check(renamed(arrayOf(Container.Nested(11))) == 11)
    check(Cell(BoundValue()).item.value() == 3)
    check(Callback { it + "!" }.invoke("ok") == "ok!")
    check(versionOf(versionOf("1.2")) == "1.2")
    plain.label = renamed("ok")
    check(plain.label == "ok!" && plain.unchanged(renamed(plain.number)) == 6)
    check(Choice.values()[1] === Choice.valueOf("Second"))
    counter = 0
    check(ordered("ok", { it + "!" }) == "ok!" && counter == 2)
    val text = defaultText()
    check(text.length == 515 && text[512] == '\uD800' && text[513] == '\u0000' && text[514] == '\uDFFF')
    check(answer() == 42)
    check(tiny() == 7 && tiny(seed = 9) == 9)
    check(lookup<Choice>("Second") === Choice.Second && Choice.Second.name == "Second" && Choice.Second.ordinal == 1)
    val combine: LargeAlias = { a, b, c, d, e, f, g, h -> a + h }
    check(relay(combine)("a", "b", "c", "d", "e", "f", "g", "h") == "ah")
    println("PASS compressed Release dependency consumed by Debug")
}
EOF

producer="$work/producer/producer.ktproj"
release_dll="$work/producer/bin/Release/net10.0/producer.dll"
build() {
	local log="$1"; shift
	dotnet build "$@" -v:n --nologo > "$work/$log.log" 2>&1 \
		|| { tail -40 "$work/$log.log"; return 1; }
}
consume() {
	local image="$1" log="$2" out="$work/consumer/bin/Debug/net10.0"
	build "$log" "$work/consumer/consumer.ktproj" -c Debug -t:Rebuild \
		-p:ProducerImage="../producer/$image/producer.dll"
	cp "$release_dll" "$out/producer.dll"
	dotnet "$out/consumer.dll" | grep -Fx 'PASS compressed Release dependency consumed by Debug'
}
build inspector-build "$ROOT/tests/msbuild/carrier-inspector/Inspector.csproj" \
	--artifacts-path "$work/inspector-build" -o "$work/inspector" -p:NuGetAudit=false
if [[ "$sdk" != Microsoft.NET.Sdk ]]; then
	build producer-Release "$producer" -c Release
	dotnet "$work/inspector/Inspector.dll" "$release_dll" > "$work/carriers-Release.json"
	jq -e '.encoding == "deflate" and
		any(.carriers[]; .name == "KotlinBodyAttribute" and .index == -1 and .encoding == "deflate") and
		any(.carriers[]; .name == "KotlinBodyAttribute" and .index == 0 and .encoding == "deflate")' \
		"$work/carriers-Release.json" >/dev/null
	grep -Fxq 'release=true' "$work/producer/obj/Release/net10.0/dotkt-backend-inputs.txt"
	consume bin/Release/net10.0 consumer-release-implementation
	grep -Fxq 'release=false' "$work/consumer/obj/Debug/net10.0/dotkt-backend-inputs.txt"
	exit 0
fi

for configuration in Debug Release; do
	build "producer-$configuration" "$producer" -c "$configuration"
	dotnet "$work/inspector/Inspector.dll" "$work/producer/bin/$configuration/net10.0/producer.dll" > "$work/carriers-$configuration.json"
	dotnet "$work/inspector/Inspector.dll" "$work/producer/obj/$configuration/net10.0/ref/producer.dll" > "$work/carriers-$configuration-ref.json"
done
python3 - "$work" <<'PY'
import base64,collections,json,pathlib,sys,zlib
p=pathlib.Path(sys.argv[1])
modules=[]
def read(configuration):
    image=json.loads((p/('carriers-'+configuration+'.json')).read_text())
    expected='deflate' if configuration.startswith('Release') else 'plain'
    assert image['encoding']==expected
    module=base64.b64decode(image['module'])
    modules.append(zlib.decompress(module,-15) if expected=='deflate' else module)
    records=image['carriers']
    assert records, 'no real DLL carriers inspected'
    for record in records:
        raw=base64.b64decode(record['content'])
        if record['encoding']=='deflate':
            decoder=zlib.decompressobj(wbits=-15)
            raw=decoder.decompress(raw)+decoder.flush()
            assert decoder.eof and not decoder.unused_data, 'not one complete raw DEFLATE stream'
        else: assert record['encoding']=='plain', record['encoding']
        record['raw']=raw
    return records
debug,release=read('Debug'),read('Release')
assert all(r['encoding']=='plain' for r in debug), 'Debug performed carrier compression'
# CarrierTransportTests checks large ABI records. These are real, small lowering deltas.
assert any(r['name']=='KotlinDotKtAbiAttribute' and len(r['raw'])<128 and r['encoding']=='plain' for r in release), 'small ABI record should stay raw'
for index in (-1, 0):
    assert any(r['name']=='KotlinBodyAttribute' and r['index']==index and r['encoding']=='deflate' for r in release), index
assert any(r['name']=='KotlinBodyAttribute' and r['index']>=0 and len(r['raw'])<128 and r['encoding']=='plain' for r in release), 'small default lost fallback'
identity=lambda rows: collections.Counter((r['name'],r['target'],r['method'],r['slotOwner'],r['index'],r['raw']) for r in rows)
assert identity(debug)==identity(release), 'Release transport changed logical payload bytes'
for configuration,implementation in (('Debug',debug),('Release',release)):
    reference=read(configuration+'-ref')
    assert identity(reference)==identity(implementation), 'reference body stripping changed carrier payloads'
    assert [r['encoding'] for r in reference]==[r['encoding'] for r in implementation], 'reference body stripping changed carrier framing'
assert len(set(modules))==1, 'transport changed FIR declarations or selected rows'
for configuration in ('Debug','Release'):
    manifest=(p/'producer/obj'/configuration/'net10.0/dotkt-backend-inputs.txt').read_text().splitlines()
    assert ('release=true' if configuration=='Release' else 'release=false') in manifest, 'target configuration was not forwarded'
print('PASS actual DLL framing, raw DEFLATE, small fallback, identical logical BIR and target configuration')
PY
# Check semantic deltas once, on the ordinary image. The transport matrix
# above establishes the same logical records in the other three images.
build abi-inspector-build "$ROOT/tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj" \
	--artifacts-path "$work/abi-inspector-build" -o "$work/abi-inspector" -p:NuGetAudit=false
dotnet "$work/abi-inspector/CompanionMetadataInspector.dll" --carrier-abi-deltas \
	"$work/producer/bin/Debug/net10.0/producer.dll"
# Each configuration owns its explicit exports. Switching back to Release
# must retain Release carrier encoding even after an intervening Debug build.
switch=0
for configuration in Release Debug Release; do
	build "switch-$((++switch))-$configuration" "$producer" -c "$configuration" \
		-p:DotKtIntermediateCirPath="$work/export/$configuration"
	dotnet "$work/inspector/Inspector.dll" "$work/producer/bin/$configuration/net10.0/producer.dll" > "$work/shared.json"
	python3 - "$work/shared.json" "$configuration" <<'PY'
import json,sys
records=json.load(open(sys.argv[1]))['carriers']
if sys.argv[2]=='Release':
    assert any(r['name']=='KotlinBodyAttribute' and r['encoding']=='deflate' for r in records), 'Release build reused Debug transport'
else:
    assert records and all(r['encoding']=='plain' for r in records), 'Debug build reused Release transport'
PY
done
# Move every linked definition table in just the implementation image.
ilemit="$(dotnet msbuild "$producer" -getProperty:DotKtIlEmit -nologo)"
echo "REPLAY shifted Release TypeDef, MethodDef and FieldDef rows with standalone ilemit"
python3 - "$work" "$ilemit" <<'PY'
import base64,json,pathlib,struct,subprocess,sys,zlib
p=pathlib.Path(sys.argv[1]).resolve()
out=p/'shifted'
out.mkdir(exist_ok=True)
shift=out/'shift.cir.json'
shift.write_text(json.dumps(dict(fileClass='Shift',fields=[],methods=[],types=[
    dict(kind='class',name='Shift.Only',abstract=True,implementationOnly=True,
         fields=[dict(name='state',type=dict(t='fqn',name='System.Int32'),vis='private')],
         methods=[dict(name='run',params=[],ret=dict(t='fqn',name='System.Void'),body=[],
                       vis='public',static=False,override=False,virtual=True,abstract=True)])])))
inputs=sorted((p/'export/Release').glob('*.cir.json'))
obj=p/'producer/obj/Release/net10.0'
def refs(kind): return ';'.join((obj/f'replay-{kind}-refs.txt').read_text().splitlines())
subprocess.run(['dotnet',sys.argv[2],out,'producer','--reference-assembly',out/'ref.dll',
                '--compile-refs',refs('compile'),'--runtime-refs',refs('runtime'),
                '--assembly-options',obj/'dotkt-resolved-emit-options.json',shift,*inputs],check=True)
def read(name):
    data=json.loads(subprocess.check_output(['dotnet',p/'inspector/Inspector.dll',out/name]))
    return zlib.decompress(base64.b64decode(data['module']),-15)
ref=read('ref.dll')
impl=read('producer.dll')
expected=bytearray(ref)
resource,=[r for f in inputs for r in json.loads(f.read_text()).get('linkedResources',[]) if r['name']=='DotKt.KotlinMetadata']
moved=set()
for offset in resource['tokenOffsets']:
    token,=struct.unpack_from('<I',ref,offset)
    actual,=struct.unpack_from('<I',impl,offset)
    assert token>>24==actual>>24
    if token!=actual: moved.add(token>>24)
    # The inspector below follows both operands. File-facade members can
    # precede the inserted type, so not all tokens move by the same amount.
    struct.pack_into('<I',expected,offset,actual)
assert moved=={2,4,6} and impl==expected, 'expected only relocated token sites in all three definition tables'
PY
# Match exposed operations, not MethodDef/TypeDef ordinals. A runtime-only
# definition in the shifted image is not an additional reference obligation.
dotnet "$work/abi-inspector/CompanionMetadataInspector.dll" --compare-roles \
	"$work/shifted/ref.dll" "$work/shifted/producer.dll"
consume bin/Release/net10.0 consumer-release-implementation
consume obj/Debug/net10.0/ref consumer-debug-reference
