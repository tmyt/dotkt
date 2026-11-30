using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKt.Bir;

// Exercise the actual resolver with a real C# reference DLL. This does not
// substitute a fake reflection type for the selected InterfaceImpl TypeSpec.
var compiler = typeof(TypeNode).Assembly;
var indexType = compiler.GetType("ReferenceMetadataIndex", true)!;
using var index = (IDisposable)indexType.GetMethod("Build", BindingFlags.Static | BindingFlags.Public)!
    .Invoke(null, new object[] { File.ReadAllLines(args[1]), false })!;
var resolverType = compiler.GetType("ClrMemberResolution", true)!;
var resolve = resolverType.GetMethod("TryResolveAliasedInterfaceSlotByShape", BindingFlags.Static | BindingFlags.NonPublic)!;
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
var expected = new Dictionary<string, TypeNode> {
    ["IPointers"] = new TypeNode.Array(new TypeNode.FnPtr(0, 0, 1, new TypeNode.Fqn("System.Void"), [new TypeNode.Fqn("System.Int32")])),
    ["IUnmanagedPointers"] = new TypeNode.Array(new TypeNode.FnPtr(1, 0, 1, new TypeNode.Fqn("System.Void"), [new TypeNode.Fqn("System.Int32")])),
    ["IArrayControl"] = new TypeNode.Array(new TypeNode.Fqn("System.Int32")),
};
foreach (var (name, argument) in expected)
{
    var definition = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
        .Single(type => metadata.GetString(type.Name) == name);
    var edge = (TypeNode.Fqn)NativeSignatureReader.Type(metadata,
        metadata.GetInterfaceImplementation(definition.GetInterfaceImplementations().Single()).Interface);
    var declaration = new TypeNode.Fqn("NativePointers.ISlot`1", [argument]);
    if (edge != declaration) throw new Exception($"Fixture InterfaceImpl changed: {name}: {edge}");
    var receiver = new TypeNode.Fqn("NativePointers." + name);
    foreach (var member in new[] { "Ping", "Put" })
    {
        TypeNode[] parameters = member == "Ping" ? [] : [argument];
        object[] values = { null!, index, receiver, member, 0, parameters, null!,
            null!, null!, null!, null!, null!, null!, null! };
        if (!(bool)resolve.Invoke(null, values)! || (TypeNode)values[7] != declaration
            || (string)values[8] != member || !((TypeNode[])values[9]).SequenceEqual(parameters)
            || (TypeNode)values[10] != MemberRefNode.Void)
            throw new Exception($"Ordinary constructed slot lost its exact native signature: {name}.{member}; owner={values[7]}; return={values[10]}");
        // The final MethodImpl binder must retain the same selected owner and
        // the open MethodDef signature, not only make the shape lookup succeed.
        var descriptor = Bir("BirMethodImpl", ("Owner", receiver), ("Member", member), ("Arity", 0),
            ("Params", parameters), ("Ret", MemberRefNode.Void));
        var body = Bir("BirFunctionDeclaration", ("Name", "body"), ("ClrInterfaceImpls", BirArray("BirMethodImpl", descriptor)));
        var type = Bir("BirClassDefinition", ("Name", "Fixture." + name + member), ("Methods", BirArray("BirFunctionDeclaration", body)));
        var root = Bir("BirFileDeclaration", ("Types", BirArray("IBirTypeDeclaration", type)));
        stamp.Invoke(null, new object[] { null!, BirArray("BirFileDeclaration", root), index, false });
        var set = ((Array)Value(type, "InterfaceSlotRefs")).Cast<object>().Single();
        var slot = ((Array)Value(set, "Slots")).Cast<object>().Single();
        var openParameters = member == "Ping" ? Array.Empty<TypeNode>() : new TypeNode[] { new TypeNode.Tv("type", 0) };
        if ((TypeNode)Value(descriptor, "Owner") != declaration || !((TypeNode[])Value(descriptor, "Params")).SequenceEqual(parameters)
            || (TypeNode)Value(slot, "DeclaringType") != declaration || (string)Value(slot, "Name") != member
            || !((TypeNode[])Value(slot, "ParameterTypes")).SequenceEqual(openParameters))
            throw new Exception($"Final native MethodImpl changed its selected owner or open signature: {name}.{member}");
    }
    if (name != "IArrayControl")
    {
        var other = expected[name == "IPointers" ? "IUnmanagedPointers" : "IPointers"];
        object[] mismatch = { null!, index, receiver, "Put", 0, new TypeNode[] { other }, null!,
            null!, null!, null!, null!, null!, null!, null! };
        if ((bool)resolve.Invoke(null, mismatch)!) throw new Exception("Managed and Cdecl native slots were conflated");
    }
    Console.WriteLine($"Exact inherited native array slots: {name} PASS");
}
