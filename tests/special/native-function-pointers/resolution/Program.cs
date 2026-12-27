using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

// Metadata-only decoder unit: literal reflection metacharacters must not be
// mistaken for nesting or signature syntax. No executable PE is synthesized.
var names = new MetadataBuilder();
names.AddModule(0, names.GetOrAddString("NativeNames"), names.GetOrAddGuid(Guid.NewGuid()), default, default);
names.AddAssembly(names.GetOrAddString("NativeNames"), new Version(1, 0), default, default, default, default);
var outer = names.AddTypeDefinition(TypeAttributes.Public, names.GetOrAddString("Physical"), names.GetOrAddString("Odd+Name"),
    default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
var nested = names.AddTypeDefinition(TypeAttributes.NestedPublic, default, names.GetOrAddString("Inner[Part]*&\\,"),
    default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
names.AddNestedType(nested, outer);
var scope = names.AddAssemblyReference(names.GetOrAddString("NativeNames"), new Version(1, 0), default, default, default, default);
var outerRef = names.AddTypeReference(scope, names.GetOrAddString("Physical"), names.GetOrAddString("Odd+Name"));
var nestedRef = names.AddTypeReference(outerRef, default, names.GetOrAddString("Inner[Part]*&\\,"));
var image = new BlobBuilder();
new MetadataRootBuilder(names).Serialize(image, 0, 0);
using (var provider = MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray()))
{
    var reader = provider.GetMetadataReader();
    foreach (var handle in new EntityHandle[] { outer, outerRef })
        if (NativeSignatureReader.Type(reader, handle) != new TypeNode.Fqn("Physical.Odd\\+Name"))
            throw new Exception("Literal '+' changed the native nominal identity");
    foreach (var handle in new EntityHandle[] { nested, nestedRef })
        if (NativeSignatureReader.Type(reader, handle) != new TypeNode.Fqn("Physical.Odd\\+Name+Inner\\[Part\\]\\*\\&\\\\\\,"))
            throw new Exception("Nested native identifier escaping changed");
}
Console.WriteLine("Exact native nominal names: PASS");

// Exercise the actual resolver with a real C# reference DLL. This does not
// substitute a fake reflection type for the selected InterfaceImpl TypeSpec.
var compiler = typeof(Bir2Cir).Assembly;
var indexType = compiler.GetType("ReferenceMetadataIndex", true)!;
var inputs = File.ReadAllLines(args[1]);
var buildIndex = indexType.GetMethod("Build", BindingFlags.Static | BindingFlags.Public)!;
IDisposable OpenIndex(string[] paths) => (IDisposable)buildIndex.Invoke(null,
    [paths, /* metadataBuild */ false, /* runtimeStdlibBuild */ false, /* diagnostic */ null,
        /* traceSuspends */ false, /* targetRuntime */ null])!;
using var index = OpenIndex(inputs);
var resolverType = compiler.GetType("ClrMemberResolution", true)!;
var resolve = resolverType.GetMethod("ResolveAliasedInterfaceMethodByShape", BindingFlags.Static | BindingFlags.NonPublic)!;
var stamp = resolverType.GetMethod("ResolveInterfaceSlots", BindingFlags.Static | BindingFlags.Public)!;
// The owning BIR records are internal compiler implementation types. Construct
// the small authored MethodImpl input through their real setters, without
// changing production visibility or manufacturing external MethodDefs.
Type BirType(string name) => compiler.GetType("DotKt.Bir.Lowering." + name, true)!;
Array BirArray(string name, params object[] values)
{
    var result = Array.CreateInstance(BirType(name), values.Length);
    for (var i = 0; i < values.Length; i++) result.SetValue(values[i], i);
    return result;
}
object Bir(string name, params (string Name, object Value)[] fields)
{
    var node = Activator.CreateInstance(BirType(name))!;
    foreach (var (field, value) in fields)
    {
        var property = node.GetType().GetProperty(field)!;
        property.SetValue(node, property.PropertyType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new[] { value }));
    }
    return node;
}
object Value(object node, string field)
{
    var optional = node.GetType().GetProperty(field)!.GetValue(node)!;
    return optional.GetType().GetProperty("Value")!.GetValue(optional)!;
}
using var file = File.OpenRead(args[0]);
using var pe = new PEReader(file);
var metadata = pe.GetMetadataReader();
var definingAssembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
var expected = new Dictionary<string, TypeNode> {
    ["IPointers"] = new TypeNode.Array(new TypeNode.FnPtr(0, 0, 1, new TypeNode.Fqn("System.Void"), [new TypeNode.Fqn("System.Int32")])),
    ["IUnmanagedPointers"] = new TypeNode.Array(new TypeNode.FnPtr(1, 0, 1, new TypeNode.Fqn("System.Void"), [new TypeNode.Fqn("System.Int32")])),
    ["IArrayControl"] = new TypeNode.Array(new TypeNode.Fqn("System.Int32")),
};
// A runtime-named ancestor must resolve through the normal compile catalog's
// explicit stdlib twin mapping, even when no runtime twin was supplied.
var contextOwner = new TypeNode.Fqn("NativePointers.IContextSlot") { Assembly = definingAssembly };
using (var referenceOnly = OpenIndex(inputs.Where(path => Path.GetFileName(path) != "DotKt.Stdlib.dll").ToArray()))
{
    object[] contextCall = { null!, referenceOnly, contextOwner, "Ping", 0, Array.Empty<TypeNode>(), null!,
        null!, null!, null!, null!, null!, null!, null! };
    if (resolve.Invoke(null, contextCall) is not MethodInfo || (TypeNode)contextCall[7] != contextOwner)
        throw new Exception("Reference-only stdlib ancestor prevented binding an interface's own method");
}
Console.WriteLine("Reference-only stdlib ancestor: PASS");
var mark = new TypeNode.Fqn("kotlin.time.ComparableTimeMark");
object[] compare = { null!, index, mark, "compareTo", 0, new TypeNode[] { mark }, null!,
    null!, null!, null!, null!, null!, null!, null! };
if (resolve.Invoke(null, compare) is not MethodInfo || (TypeNode)compare[7] != mark || (string)compare[8] != "CompareTo")
    throw new Exception("The redeclared comparison was hidden by its emitted CLR alias");
foreach (var (name, argument) in expected)
{
    var definition = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
        .Single(type => metadata.GetString(type.Name) == name);
    var edge = (TypeNode.Fqn)NativeSignatureReader.Type(metadata,
        metadata.GetInterfaceImplementation(definition.GetInterfaceImplementations().Single()).Interface);
    var declaration = new TypeNode.Fqn("NativePointers.ISlot`1", [argument]);
    if (edge != declaration) throw new Exception($"Fixture InterfaceImpl changed: {name}: {edge}");
    // A referenced receiver carries its defining assembly, and the selected slot owner is that reference's TypeDef.
    var linkedDeclaration = declaration with { Assembly = definingAssembly };
    var receiver = new TypeNode.Fqn("NativePointers." + name) { Assembly = definingAssembly };
    foreach (var member in new[] { "Ping", "Put" })
    {
        TypeNode[] parameters = member == "Ping" ? [] : [argument];
        object[] values = { null!, index, receiver, member, 0, parameters, null!,
            null!, null!, null!, null!, null!, null!, null! };
        if (resolve.Invoke(null, values) is not MethodInfo selected || (TypeNode)values[7] != linkedDeclaration
            || (string)values[8] != member || !((TypeNode[])values[9]).SequenceEqual(parameters)
            || (TypeNode)values[10] != MemberRefNode.Void)
            throw new Exception($"Ordinary constructed slot lost its exact native signature: {name}.{member}; owner={values[7]}; return={values[10]}");
        // The final MethodImpl binder must retain the same selected owner and
        // the open MethodDef signature, not only make the shape lookup succeed.
        var descriptor = Bir("BirMethodImpl", ("Owner", values[7]), ("Member", values[8]), ("Arity", 0),
            ("Params", values[9]), ("Ret", values[10]));
        descriptor.GetType().GetProperty("SelectedReferenceMethod", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(descriptor, selected);
        var body = Bir("BirFunctionDeclaration", ("Name", "body"), ("ClrInterfaceImpls", BirArray("BirMethodImpl", descriptor)));
        var type = Bir("BirClassDefinition", ("Name", "Fixture." + name + member), ("Methods", BirArray("BirFunctionDeclaration", body)));
        var root = Bir("BirFileDeclaration", ("Types", BirArray("IBirTypeDeclaration", type)));
        stamp.Invoke(null, new object[] { null!, BirArray("BirFileDeclaration", root), index, false });
        var slot = Value(descriptor, "MemberRef");
        var openParameters = member == "Ping" ? Array.Empty<TypeNode>() : new TypeNode[] { new TypeNode.Tv("type", 0) };
        if ((TypeNode)Value(descriptor, "Owner") != linkedDeclaration || !((TypeNode[])Value(descriptor, "Params")).SequenceEqual(parameters)
            || (TypeNode)Value(slot, "DeclaringType") != declaration || (string)Value(slot, "Name") != member
            || (string)Value(slot, "Assembly") != definingAssembly
            || !((TypeNode[])Value(slot, "ParameterTypes")).SequenceEqual(openParameters))
            throw new Exception($"Final native MethodImpl changed its selected owner or open signature: {name}.{member}");
    }
    if (name != "IArrayControl")
    {
        var other = expected[name == "IPointers" ? "IUnmanagedPointers" : "IPointers"];
        object[] mismatch = { null!, index, receiver, "Put", 0, new TypeNode[] { other }, null!,
            null!, null!, null!, null!, null!, null!, null! };
        if (resolve.Invoke(null, mismatch) != null) throw new Exception("Managed and Cdecl native slots were conflated");
    }
    Console.WriteLine($"Exact inherited native array slots: {name} PASS");
}
