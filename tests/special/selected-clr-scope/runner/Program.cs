using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

using (var pe = new PEReader(File.OpenRead(args[5])))
{
    var metadata = pe.GetMetadataReader();
    if (!metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Any(type =>
            metadata.GetString(type.Namespace) == "ScopeCase" && metadata.GetString(type.Name) == "ScopeSelector$selection`1"))
        throw new InvalidOperationException("The alternate assembly must define the same constructed dispatch TypeDef");
}

using (var pe = new PEReader(File.OpenRead(args[0])))
{
    var metadata = pe.GetMetadataReader();
    var expected = new HashSet<string>(["Node", "Slot`1", "IValue", "ISource`1", "CallablesKt", "Factory", "Callback",
        "Mode", "Authored`2", "Payload", "KotlinPeer`1", "KotlinPeer$star", "ScopeSelector$selection`1",
        "SuspendReceiver", "ForeignSuspendReceiver", "RestrictedReceiver", "SelectedSingleton", "ArrayNamesake",
        "Authored$companion$Companion"]);
    var expectedRangeScopes = new HashSet<string>(["DotKt.Stdlib", "ScopePublic"]);
    var expectedArrayScopes = new HashSet<string>(["System.Runtime", "ScopeShadow"]);
    var expectedFuncScopes = new HashSet<string>(["System.Runtime", "ScopePublic"]);
    var runtimeContracts = new HashSet<string>(["KotlinFunctionSource", "KotlinCallbackEntry",
        "KotlinListClassifier", "KotlinListGetSource", "KotlinListReadSlots",
        "KotlinMutableCollectionAddSlot", "KotlinMutableListSetSlot", "KotlinMutableListRemoveAtSlot"]);
    var expectedRuntimeContracts = new HashSet<string>(runtimeContracts);
    var wideDelegateSeen = false;
    // ScopeShadow declares a public namesake of each of these @ClrTypeAlias targets. Every use must name the TypeDef
    // in the alias declaration's provider, or in the target core library when the declaration names none.
    var aliasTargetScopes = new Dictionary<(string Namespace, string Name), string>
    {
        [("System", "Exception")] = "System.Runtime",
        [("System", "IDisposable")] = "System.Runtime",
        [("System", "IComparable`1")] = "System.Runtime",
        [("System.Collections.Generic", "IReadOnlyList`1")] = "System.Runtime",
        [("System.Collections.Generic", "HashSet`1")] = "System.Collections",
    };
    var unseenAliasTargets = new HashSet<(string Namespace, string Name)>(aliasTargetScopes.Keys);
    foreach (var handle in metadata.TypeReferences)
    {
        var type = metadata.GetTypeReference(handle);
        var ns = metadata.GetString(type.Namespace);
        var typeName = metadata.GetString(type.Name);
        if (aliasTargetScopes.TryGetValue((ns, typeName), out var aliasProvider))
        {
            var scope = type.ResolutionScope.Kind == HandleKind.AssemblyReference
                ? metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) : null;
            if (scope != aliasProvider)
                throw new InvalidOperationException($"CLR alias target {ns}.{typeName} was selected in {scope ?? "a non-assembly scope"}, not {aliasProvider}");
            unseenAliasTargets.Remove((ns, typeName));
        }
        if (ns == "DotKt.Runtime.CompilerServices"
            && (runtimeContracts.Contains(typeName) || typeName == "FunctionDelegate"))
        {
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != "DotKt.Stdlib")
                throw new InvalidOperationException($"Wrong runtime contract scope for {typeName}");
            expectedRuntimeContracts.Remove(typeName);
        }
        if ((ns, typeName) is ("System.Collections", "IEnumerator" or "IEnumerable")
                or ("System.Collections.Generic", "IEnumerator`1" or "ICollection`1")
            && (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != "System.Runtime"))
            throw new InvalidOperationException($"Wrong framework type scope for {ns}.{typeName}");
        if ((ns, typeName) is ("System", "Func`2") or ("DotKt.Runtime.CompilerServices", "KFunc`18"))
        {
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference)
                throw new InvalidOperationException("A delegate TypeRef must name its declaring assembly");
            var scope = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name);
            if (ns == "System")
            {
                if (!expectedFuncScopes.Remove(scope))
                    throw new InvalidOperationException($"Unexpected Func`2 declaration scope: {scope}");
            }
            else if (scope == "DotKt.Stdlib" && !wideDelegateSeen)
                wideDelegateSeen = true;
            else
                throw new InvalidOperationException($"Unexpected KFunc`18 declaration scope: {scope}");
            continue;
        }
        if (metadata.GetString(type.Namespace) == "kotlin.ranges" && metadata.GetString(type.Name) == "IntRange")
        {
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference || !expectedRangeScopes.Remove(
                    metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name)))
                throw new InvalidOperationException("The selected range has the wrong assembly scope");
            continue;
        }
        if ((ns, typeName) == ("System", "Array"))
        {
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference || !expectedArrayScopes.Remove(
                    metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name)))
                throw new InvalidOperationException("The selected array has the wrong assembly scope");
            continue;
        }
        if (metadata.GetString(type.Namespace) != "ScopeCase")
            continue;
        var name = metadata.GetString(type.Name);
        var assembly = name switch
        {
            "CallablesKt" or "Authored`2" or "Authored$star" or "Payload" or "SuspendReceiver" or "SelectedSingleton"
                or "KotlinPeer`1" or "KotlinPeer$star" or "ScopeSelector`1" or "ScopeSelector$star"
                or "ScopeSelector$selection`1" or "Authored$companion$Companion" => "ScopeLibrary",
            "ForeignSuspendReceiver" or "ArrayNamesake" => "ScopeShadow",
            _ => "ScopePublic",
        };
        if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
            metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != assembly)
            throw new InvalidOperationException($"Wrong assembly scope for {name}");
        expected.Remove(name);
    }
    if (expected.Count != 0)
        throw new InvalidOperationException($"Missing TypeRefs: {string.Join(", ", expected)}");
    if (expectedRangeScopes.Count != 0)
        throw new InvalidOperationException("Both selected IntRange TypeRefs must be emitted");
    if (expectedArrayScopes.Count != 0)
        throw new InvalidOperationException("The framework and namesake Array TypeRefs must both be emitted");
    if (expectedFuncScopes.Count != 0 || !wideDelegateSeen)
        throw new InvalidOperationException("All three selected delegate TypeRefs must be emitted");
    if (expectedRuntimeContracts.Count != 0)
        throw new InvalidOperationException($"Missing runtime contract TypeRefs: {string.Join(", ", expectedRuntimeContracts)}");
    if (unseenAliasTargets.Count != 0)
        throw new InvalidOperationException($"Missing CLR alias target TypeRefs: {string.Join(", ", unseenAliasTargets)}");

    var expectedCollectionSlots = new HashSet<(string Owner, string Member)>([
        ("KotlinFunctionSource", "dotktCreateFunctionView"),
        ("KotlinListGetSource", "dotktListGetValue"), ("KotlinListGetSource", "dotktListUsesSourceGet"),
        ("KotlinListReadSlots", "dotktSourceSize")]);
    foreach (var definition in metadata.TypeDefinitions.Select(metadata.GetTypeDefinition))
    foreach (var handle in definition.GetMethodImplementations())
    {
        var row = metadata.GetMethodImplementation(handle);
        if (row.MethodDeclaration.Kind != HandleKind.MemberReference)
            continue;
        var declaration = metadata.GetMemberReference((MemberReferenceHandle)row.MethodDeclaration);
        if (declaration.Parent.Kind != HandleKind.TypeReference)
            continue;
        var owner = metadata.GetTypeReference((TypeReferenceHandle)declaration.Parent);
        if (metadata.GetString(owner.Namespace) == "DotKt.Runtime.CompilerServices")
            expectedCollectionSlots.Remove((metadata.GetString(owner.Name), metadata.GetString(declaration.Name)));
    }
    if (expectedCollectionSlots.Count != 0)
        throw new InvalidOperationException($"Missing compiler-owned MethodImpl declarations: {string.Join(", ", expectedCollectionSlots)}");

    var relay = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
        .Single(type => metadata.GetString(type.Namespace) == "scope.consumer"
            && metadata.GetString(type.Name) == "VarianceRelay`1");
    var parameter = metadata.GetGenericParameter(relay.GetGenericParameters().Single());
    if ((parameter.Attributes & GenericParameterAttributes.VarianceMask) != GenericParameterAttributes.Covariant)
        throw new InvalidOperationException("The selected CLR base interface must preserve covariance on VarianceRelay<T>");
}

var loader = AssemblyLoadContext.Default;
foreach (var dependency in args[1..^1])
    loader.LoadFromAssemblyPath(dependency);
var consumer = loader.LoadFromAssemblyPath(args[0]);
var regex = consumer.GetType("scope.consumer.SelectedScopeKt", throwOnError: true)!.GetMethod("selectedRegex")!;
if (regex.ReturnType != typeof(System.Text.RegularExpressions.Regex)
    || regex.Invoke(null, null) is not System.Text.RegularExpressions.Regex)
    throw new InvalidOperationException("The selected Regex alias must retain its framework assembly");
consumer.GetType("scope.consumer.RuntimeContractProvidersKt", throwOnError: true)!
    .GetMethod("checkRuntimeContractProviders")!.Invoke(null, null);
var collection = consumer.GetType("scope.consumer.CollectionSlotsKt", throwOnError: true)!
    .GetMethod("selectedCollection")!.Invoke(null, null);
if (collection is not ICollection<string> selected || selected.Count != 2 || !selected.IsReadOnly
    || !selected.Contains("framework") || !selected.SequenceEqual(["selected", "framework"])
    || !((System.Collections.IEnumerable)selected).Cast<string>().SequenceEqual(["selected", "framework"]))
    throw new InvalidOperationException("The generated collection slots must dispatch through the framework");
consumer.GetType("scope.consumer.AliasTargetsKt", throwOnError: true)!.GetMethod("checkAliasTargets")!.Invoke(null, null);
var aliasVersion = consumer.GetType("scope.consumer.AliasTargetVersion", throwOnError: true)!;
if (consumer.GetType("scope.consumer.AliasTargetFailure", throwOnError: true)!.BaseType != typeof(Exception)
    || !aliasVersion.GetInterfaces().Contains(typeof(IComparable<>).MakeGenericType(aliasVersion))
    || !consumer.GetType("scope.consumer.AliasTargetResource", throwOnError: true)!.GetInterfaces().Contains(typeof(IDisposable)))
    throw new InvalidOperationException("A CLR alias supertype linked a namesake instead of its declared provider's TypeDef");
var localContract = consumer.GetType("scope.consumer.LocalTextSink", throwOnError: true)!;
var localBody = consumer.GetType("scope.consumer.LocalInheritedSink", throwOnError: true)!;
var load = localContract.GetMethod("load", [typeof(string)])!;
var result = await (Task<string>)load.Invoke(Activator.CreateInstance(localBody, nonPublic: true), ["selected"])!;
if (result != "selected")
    throw new InvalidOperationException($"The inherited local slot invoked a different overload: {result}");
var builder = new System.Text.StringBuilder("selected");
var alias = loader.LoadFromAssemblyPath(args[^1]);
var relayBuilder = alias.GetType("System.Text.BuilderNamesakeKt", throwOnError: true)!.GetMethod("selectedBuilder")!;
if (alias.GetType("System.Text.StringBuilder", throwOnError: true) == builder.GetType()
    || relayBuilder.ReturnType != builder.GetType() || !ReferenceEquals(relayBuilder.Invoke(null, [builder]), builder))
    throw new InvalidOperationException("The selected stdlib alias signature linked the local CLR namesake");
var main = consumer.EntryPoint!;
main.Invoke(null, main.GetParameters().Length == 0 ? null : [Array.Empty<string>()]);
