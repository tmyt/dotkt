#nullable enable
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Cir;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("DotKt.Tests.BirGraph")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("DotKt.Tests.SanityCheck")]

namespace DotKt.Bir.Lowering;

internal enum ExistentialCallableRole { None, Slot, Forwarder, DirectImplementation }

internal sealed record CallbackConversionPlan(TypeNode.Fn Selected, TypeNode.Fn From, TypeNode.Fqn To, bool Export,
    BirMemberReference? WideConstructor = null);

// These are owning values, not a view over JSON. Phase-specific facts are explicit
// properties generated from source and physical profiles. Presence is retained
// while passes establish/remove facts; no missing declaration fact is inferred.
internal abstract record BirGraphValue
{
    // A memberRef's declaring type is an open TypeDef named in the memberRef's own assembly: the wire descriptor
    // keeps that assembly beside the type rather than on it. Every traversal presents the scoped application, so
    // no consumer reads the selected owner as an unscoped spelling, and owns only its arguments: the TypeDef
    // itself was selected and stays.
    protected static TypeNode SelectedMemberOwnerView(TypeNode type, string? assembly) =>
        type is TypeNode.Fqn declaring ? declaring with { Assembly = assembly, KotlinAssembly = null } : type;

    protected static TypeNode RewriteSelectedMemberOwner(TypeNode type, string? assembly, Func<TypeNode, TypeNode> rewrite)
    {
        if (type is not TypeNode.Fqn { Args.Length: > 0 } declaring)
            return type;
        var projected = rewrite(SelectedMemberOwnerView(declaring, assembly)) as TypeNode.Fqn
            ?? throw new InvalidOperationException($"A rewrite replaced the selected memberRef owner '{declaring.Name}' with a non-nominal type");
        return declaring with { Args = projected.Args };
    }

    // The binding owner already selected this declaration. A physical clone
    // of a generic caller may need its joint-constraint entry after binding.
    internal virtual string? SelectedGenericCallable {
        get => null;
        set => throw new InvalidOperationException("Not a generic call occurrence");
    }
    // If a nominal method constraint selected a class different from the
    // physical Kotlin value, keep both facts until the entry has been chosen.
    internal virtual IReadOnlyDictionary<int, TypeNode>? MaterialMethodArguments {
        get => null;
        set => throw new InvalidOperationException("Not a generic call occurrence");
    }
    // Selected, closed native uses of a call application, before its ordinary
    // Kotlin slots become opaque. Neither vector belongs to a lexical frame.
    internal ProjectedMethodPlan.RelatedUse[]? ClosedNativeConstructionViews { get; set; }
    // Occurrence-local selection made by native interop binding. Record clones
    // keep it until final value coercion; it is not source or wire metadata.
    // Compiler-authored runtime operations are not source CLR publication sites.
    internal bool SourceClrBoundary { get; set; }
    // A selected native virtual occurrence consumes the stdlib source directive.
    // Like SourceClrBoundary, this fact does not enter source or wire metadata.
    internal bool VirtualArrayPublication { get; set; }
    // A selected physical box transports a CLR slot unchanged, without
    // converting a published delegate to its original Kotlin callable.
    internal bool BoxPhysical { get; set; }
    // A facade's selected callback conversion is consumed by final value coercion.
    // This phase-local plan describes closed slots and is not wire metadata.
    internal CallbackConversionPlan? CallbackConversion { get; set; }
    // Final checked exports and actual object-ABI result flows attest their
    // physical representation to the crossing validator, not source metadata.
    internal TypeNode? ExportedCollectionView { get; set; }
    internal TypeNode? OpaqueCollectionResult { get; set; }
    internal bool CollectionSourceRecovery { get; set; }
    // A source function parameter requires callable adaptation, unlike a nominal
    // delegate parameter. Its closed CLR type is always read from the memberRef.
    internal TypeNode.Fn?[]? SelectedFunctionParameters { get; set; }
    // A callable construction can return another Kotlin function. Its Invoke
    // result in ordinary delegate storage may have already been erased to object.
    internal TypeNode.Fn? SourceFunctionResult { get; set; }
    // A closed classifier survives delegate signature erasure without capturing a generic frame.
    internal TypeNode.Fqn? ClosedCallbackResult { get; set; }
    // For a native producer, keep the Kotlin callable contract before value
    // erasure. The closed CLR return slot still comes from the selected member.
    internal TypeNode.Fn? ProjectedFunctionResult { get; set; }
    // Selected ordinary Kotlin wide value, not an authored use of the raw
    // IFunctionN ABI. Arity survives an erased result and supplies the view;
    // the same evidence authorizes restoring Kotlin identity at an Any edge.
    internal int? WideFunctionValueArity { get; set; }
    // Reference spreads keep their array operands until physical value lowering.
    internal bool LogicalSpreadOperands { get; set; }
    // A phase-local block carrying a fresh allocation and its ordinary CLR
    // type token as graph children (so lexical frame rewrites see both).
    internal bool FreshArrayWitness { get; set; }
    // Closed over the post-inline frame, before physical array storage erasure.
    internal TypeNode.Tv? ArrayReadWitness { get; set; }
    internal (TypeNode.Tv Ordinary, TypeNode.Tv Value, bool ArrayBound)? ManagedArrayReadWitness { get; set; }
    // An occurrence keeps this Kotlin semantic view after its direct slot
    // becomes a native vector. A raw CLR vector or generic Array<U> cannot
    // acquire the fact from an otherwise identical stack type.
    internal UnsignedArrayView? DirectUnsignedArrayView { get; set; }
    internal UnsignedArrayView? UnsignedArrayExtraction { get; set; }
    internal UnsignedArrayCallableBoundary? UnsignedArrayCallable { get; set; }
    // An erased Kotlin value has a selected lexical System.Array bound. A
    // native interface conversion may use its backing vector, unlike an
    // arbitrary opaque value with the same physical stack type.
    internal bool NativeArrayBoundValue { get; set; }
    // Shared by a selected method and its same-module uses.
    // Record copies retain the identity without owning a declaration graph edge.
    internal virtual MethodDefinitionIdentity? LocalMethodDefinition { get; set; }
    // A declaration and its selected storage operands share this occurrence,
    // independent of CLR naming and of the particular declaring application.
    internal FieldDefinitionIdentity? LocalFieldDefinition { get; set; }
    // An authored runtime ABI slot, before the compiler links the declaration
    // emitted in this module. Ordinary source calls never acquire this fact.
    internal LocalRuntimeStaticSlot? RuntimeStaticSlot { get; set; }
    // Assigned by the producer of a generated closure's invoke method.
    internal MethodDefinitionIdentity? ClosureInvokeDefinition { get; set; }
    internal LocalRangeAccessors? SelectedRangeAccessors { get; set; }
    // Keep the selected application's source frame while its type arguments
    // are projected along the recorded supertype edges.
    internal TypeNode.Fqn? SourceOverrideApplication { get; set; }
    // A nominal receiver proved the selected declaring construction. Project
    // its arguments without replacing the dispatch head with a value carrier.
    internal bool ExactConstructedReceiverOwner { get; set; }
    public virtual TypeNode? ResultTypeStamp => null;
    public virtual TypeNode? FunctionTypeStamp => null;
    public virtual TypeNode? CallBindingTypeHint => null;
    public virtual TypeNode? ExplicitSourceType => null;
    // Structural own-field projection for MapVarianceRealign's existing read
    // contract. This is not StaticType/Surface inference and never reads sty.
    public virtual TypeNode? OwnTypeOrReturnStamp => null;
    public virtual OptionalField<string> DeclarationIdentityFact => default;
    public virtual bool HasDeclaredDelegateSlot => false;
    // An erased body value retains its ordinary lexical variable for later
    // constraint dispatch; consumers must not reconstruct it from storage.
    public virtual OptionalField<TypeNode> ErasedValueVariableFact
    {
        get => default;
        set => throw new InvalidOperationException("This occurrence cannot carry an erased-value origin");
    }
    public virtual OptionalField<TypeNode[]> ApplicationTypeArguments
    {
        get => default;
        set => throw new InvalidOperationException("This graph occurrence has no application type arguments");
    }
    internal virtual OptionalField<BirMethodWitness[]> MethodWitnessFacts
    {
        get => default;
        set => throw new InvalidOperationException("Not a generic method application");
    }
    internal virtual OptionalField<int[]> LocationOperandFacts
    {
        get => default;
        set => throw new InvalidOperationException("Not a projected method call");
    }
    public virtual OptionalField<TypeNode> SuspendFunctionTypeFact
    {
        get => default;
        set => throw new InvalidOperationException("This graph occurrence has no saved suspend function type");
    }
    public virtual OptionalField<TypeNode> SuspendFunctionReturnFact
    {
        get => default;
        set => throw new InvalidOperationException("This graph occurrence has no saved suspend return type");
    }
    public abstract void VisitChildren(Action<BirGraphValue> visit);
    public abstract void VisitChildSlots(Action<BirGraphSlot> visit);
    // Own scalar name/var fields and structured type leaves only. The caller
    // controls graph descent; encoded source facts and carrier bytes stay opaque.
    public abstract void VisitNameFields(Action<string> visit, bool includeVariableNames = true);
    // Direct structural leaves only; callers own graph descent. Field names
    // distinguish explicit phase facts without reflecting over CLR properties.
    public abstract void VisitOwnTypeFields(Action<string, TypeNode> visit);
    // Only selected declaration operands. Never rewrite a literal or a local name.
    // Field context is generated from the owning record's maintained schema;
    // callers choose policy without rediscovering a serialized graph shape.
    public abstract void RewriteOwnTypeFieldsInPlace(
        Func<string, BirGenericFrameRole, TypeNode, TypeNode> rewrite);
    // One maintained own-field order interleaves type slots and owning graph
    // slots. Passes with frame-sensitive side effects must not split the loops.
    public abstract void RewriteOwnFieldsInPlace(
        Func<string, BirGenericFrameRole, TypeNode, TypeNode> rewrite,
        Action<string, BirGenericFrameRole, BirGraphSlot> visit);
    // Physical projection has a narrower domain than generic/type traversal.
    // The maintained profile assigns each actual field; encoded facts stay opaque.
    public abstract void RewritePhysicalFieldsInPlace(
        Func<string, BirPhysicalTypeRole, TypeNode, TypeNode> type,
        Func<string, BirPhysicalTypeRole, TypeNode[], TypeNode[]> vector,
        Action<string, BirPhysicalTypeRole, BirGraphSlot> child);
    public virtual void ConsumePhysicalSourceFacts() { }
    public abstract void VisitOwnChildSlots(Action<string, BirGenericFrameRole, BirGraphSlot> visit);
    public virtual void ClearResultTypeStamp() { }
    // The property finalizer owns this phase. Generated own-field access keeps
    // its identity/association cleanup on the actual modeled occurrences.
    public virtual void ConsumeFinalPropertyFacts(Func<string?, string?, bool> hasIdentity) { }
    public abstract void VisitStringFields(Action<string> visit);
    public virtual void ClearSyntheticFrameFacts() { }
    // Source recognition extends declaration parameters and walks each schema
    // statement vector in its own preceding-declaration environment.
    public virtual void VisitSourceParameterBindings(Action<BirLocalBinding, TypeNode> visit) { }
    public virtual void VisitLocalBindings(Action<BirLocalBindingRole, BirLocalBinding> visit) { }
    public virtual void RewriteLocalBindingsInPlace(Func<BirLocalBindingRole, BirLocalBinding, BirLocalBinding> rewrite) { }
    public virtual void VisitSourceChildren(Action<BirGraphSlot> child, Action<BirSourceRegion> region)
        => VisitSourceChildren((_, _, slot) => child(slot), region);
    public virtual void VisitSourceChildren(Action<string, BirGenericFrameRole, BirGraphSlot> child,
        Action<BirSourceRegion> region) => VisitOwnChildSlots(child);
    // Construction operands execute in the caller; a nested declaration's body
    // does not. The maintained frame profile generates the latter overrides.
    public virtual void VisitCurrentFrameSlots(Action<BirGraphSlot> visit) => VisitChildSlots(visit);
    public void Visit(Action<BirGraphValue> visit)
    {
        Action<BirGraphValue> walk = null!;
        walk = node => { visit(node); node.VisitChildren(walk); };
        walk(this);
    }
    public abstract BirGraphValue RewriteChildren(Func<BirGraphValue, BirGraphValue> rewrite);
    // Snapshot ownership is stronger than Rewrite: every mutable graph/vector
    // occurrence, including opaque byte arrays and nested type arguments, copies.
    public abstract BirGraphValue DeepClone();
    // A physical producer can author an independently evaluated occurrence
    // while reporting its exact origin at construction, including descendants.
    public abstract BirGraphValue DeepClone(Action<BirGraphValue, BirGraphValue> born);
    // Structured type slots only. Frozen source facts encoded as strings in the
    // maintained schema are opaque to this operation, as they were on the wire.
    public abstract BirGraphValue RewriteTypeFields(Func<TypeNode, TypeNode> rewrite);
    public abstract void RewriteTypeFieldsInPlace(Func<TypeNode, TypeNode> rewrite);
    public abstract bool StructurallyEquals(BirGraphValue other);
    // The schema states which declaration owns each type-bearing occurrence.
    // Consumers choose their traversal policy; the model does not perform an
    // inline substitution or infer a frame from a field's physical spelling.
    public abstract BirGraphValue RewriteGenericFrame(
        Func<BirGenericFrameRole, TypeNode, TypeNode> type,
        Func<BirGenericFrameRole, BirGraphValue, BirGraphValue> child);
    public abstract void VisitGenericFrame(
        Action<BirGenericFrameRole, TypeNode> type,
        Action<BirGenericFrameRole, BirGraphValue> child);
    public abstract void RewriteGenericFrameInPlace(
        Func<BirGenericFrameRole, TypeNode, TypeNode> type,
        Action<BirGenericFrameRole, BirGraphValue> child);
    public abstract void RewriteRepresentationInPlace(
        Func<BirGenericFrameRole, BirRepresentationRole, TypeNode, TypeNode> type,
        Action<BirGenericFrameRole, BirRepresentationRole, BirGraphValue> child);
    public abstract void RewriteOwnershipInPlace(
        Func<BirOwnershipRole, TypeNode, TypeNode> type,
        Action<BirOwnershipRole, BirGraphValue> child);
    public virtual void RewriteRepresentationParametersInPlace(
        Func<BirRepresentationParameterRole, BirTypeParameter[], BirTypeParameter[]> rewrite) { }
    public void WriteJson(Utf8JsonWriter writer) => WriteJson(writer, new BirLocalBindings.Writer());
    internal abstract void WriteJson(Utf8JsonWriter writer, BirLocalBindings.Writer bindings);
    // Temporary frontier to the not-yet-migrated owning passes. It builds
    // nodes directly: no serialized child, parse, or generic extension-data bag.
    public JsonObject ToDom(Action<BirGraphValue, JsonObject>? projected = null) => ToDom(new BirLocalBindings.Writer(), projected);
    internal abstract JsonObject ToDom(BirLocalBindings.Writer bindings, Action<BirGraphValue, JsonObject>? projected);
    public BirGraphValue Rewrite(Func<BirGraphValue, BirGraphValue> rewrite)
        => rewrite(RewriteChildren(child => child.Rewrite(rewrite)));

    protected static bool EqualField<T>(OptionalField<T> left, OptionalField<T> right, Func<T, T, bool> equal)
        => left.IsPresent == right.IsPresent && left.IsNull == right.IsNull
            && (!left.HasValue || equal(left.Value, right.Value));

    protected static bool EqualItems<T>(T[]? left, T[]? right, Func<T, T, bool> equal)
        => ReferenceEquals(left, right) || left is not null && right is not null
            && left.Length == right.Length && left.Zip(right).All(pair => equal(pair.First, pair.Second));

    protected static bool EqualFrame(NullableRepresentationFrame left, NullableRepresentationFrame right)
        => left.SourceArity == right.SourceArity && left.NullableIndices.SequenceEqual(right.NullableIndices)
            && left.StorageIndices.SequenceEqual(right.StorageIndices)
            && left.NullableStorageIndices.SequenceEqual(right.NullableStorageIndices)
            && left.ElementIndices.SequenceEqual(right.ElementIndices)
            && left.NullableElementIndices.SequenceEqual(right.NullableElementIndices)
            && left.NonNullElementIndices.SequenceEqual(right.NonNullElementIndices)
            && left.NonNullIndices.SequenceEqual(right.NonNullIndices)
            && left.PhysicalOrder.SequenceEqual(right.PhysicalOrder);

    internal static TypeNode CopyType(TypeNode type) => type switch {
        TypeNode.Fqn value => value with {
            Args = value.Args?.Select(CopyType).ToArray(),
            Classifier = value.Classifier is { } classifier
                ? classifier with { OwnerPath = classifier.OwnerPath.ToArray() } : null,
        },
        TypeNode.Fn value => value with { Ret = CopyType(value.Ret), Params = value.Params.Select(CopyType).ToArray(),
            Recv = value.Recv is { } receiver ? CopyType(receiver) : null, Ctx = value.Ctx?.Select(CopyType).ToArray() },
        TypeNode.FnPtr value => value with { Ret = CopyType(value.Ret), Params = value.Params.Select(CopyType).ToArray() },
        TypeNode.Projection value => value with { Of = CopyType(value.Of) },
        TypeNode.Nullable value => value with { Of = CopyType(value.Of) },
        TypeNode.Oblivious value => value with { Of = CopyType(value.Of) },
        TypeNode.Array value => value with { Elem = CopyType(value.Elem),
            Sizes = value.Sizes?.ToArray(), LowerBounds = value.LowerBounds?.ToArray() },
        TypeNode.ByRef value => value with { Of = CopyType(value.Of) },
        TypeNode.Ptr value => value with { Of = CopyType(value.Of) },
        TypeNode.Mod value => value with { M = CopyType(value.M), Of = CopyType(value.Of) },
        _ => type,
    };
}

internal abstract record BirGraphNode : BirGraphValue
{
    public abstract string Tag { get; }
}

internal enum BirGenericFrameRole
{
    Lexical,
    ReferencedDeclaration,
    ResolvedDeclaration,
    OverrideDeclaration,
    SharedCaptureDeclaration,
    LocalDeclaration,
    SyntheticDeclaration,
    SyntheticApplication,
    FrozenSourceFact,
    StorageSourceType,
}

internal enum BirRepresentationRole
{
    Lexical, ValueType, TypeArguments, Element, Return, ResultStamp, DeclaredMemberType,
    Declaration, Constraint, Foreign, TypeParameterDeclarations, Attributes, InheritedImplementation,
}

internal enum BirPhysicalTypeRole
{
    Structural, Value, Return, Owner, Delegate, GenericArgument, Interfaces, Attributes,
}

internal enum BirRepresentationParameterRole { Owner, Method, SharedCell }

// Ownership normalization distinguishes a complete target declaration descriptor
// from a target signature vector, and a nested synthetic declaration from its use.
internal enum BirOwnershipRole { Lexical, ForeignVector, MemberDescriptor, SyntheticDeclaration, FrozenFact }

// A short-lived address into an owning typed graph, not a string-key property
// view. Generated setters retain each declared child role. Replacements change
// the owning occurrence; use Rewrite when taking an independent graph snapshot.
internal readonly record struct BirGraphSlot(Func<BirGraphValue> Read, Action<BirGraphValue> Replace)
{
    public BirGraphValue Value => Read();
}

// A result belongs to the final environment of its own statement sequence,
// not to another region or to the surrounding declaration's environment.
internal readonly record struct BirSourceRegion(IBirStatement[] Statements, BirGraphSlot? Result = null,
    Action<IBirStatement[]>? ReplaceStatements = null);

internal interface IBirExpression : IBirAttributeValue;
internal interface IBirStatement;
internal interface IBirTypeDeclaration
{
    OptionalField<string> DefinitionKey { get; set; }
    TypeMetadata? RoundtripTypeFacts { get; set; }
    OptionalField<string> Name { get; set; }
    OptionalField<string> Kind { get; set; }
    OptionalField<bool> Generated { get; set; }
    OptionalField<string> SemanticOwner { get; set; }
    OptionalField<string> NestedIn { get; set; }
    OptionalField<string> Vis { get; set; }
    OptionalField<BirModifiers> Mods { get; set; }
    OptionalField<BirTypeParameter[]> TypeParams { get; set; }
    OptionalField<BirTypeParameter[]> CapturedTypeParams { get; set; }
    OptionalField<TypeNode> Base { get; set; }
    OptionalField<TypeNode[]> Interfaces { get; set; }
    OptionalField<BirFieldDeclaration[]> Fields { get; set; }
    OptionalField<BirConstructor[]> Ctors { get; set; }
    OptionalField<BirFunctionDeclaration[]> Methods { get; set; }
    OptionalField<BirPropertyDeclaration[]> Properties { get; set; }
    OptionalField<BirClrEventBacking[]> ClrEvents { get; set; }
    OptionalField<BirAttribute[]> Attrs { get; set; }
    OptionalField<BirStaticCarrier> StaticCarrier { get; set; }
    OptionalField<BirCompanionCarrier> CompanionCarrier { get; set; }
}
internal interface IBirAttributeValue;
// A saved source graph is metadata, not another live source declaration for
// declaration-level capture or representation passes to reinterpret.
internal interface IBirExecutablePayload;

internal static partial class BirGraphJson
{
    delegate T Reader<T>(ref Utf8JsonReader reader);

    internal static BirFileDeclaration ReadFile(ReadOnlySpan<byte> content)
        => BirCarrier.ReadJsonBody(content, ReadBirFileDeclaration);

    internal static void WriteOptional<T>(Utf8JsonWriter writer, string name, OptionalField<T> field,
        Action<Utf8JsonWriter, T> write)
    {
        if (!field.IsPresent) return;
        writer.WritePropertyName(name);
        if (field.IsNull) writer.WriteNullValue();
        else write(writer, field.Value);
    }

    // The old owning DOM consumers call GetValue<int/long/double> on numeric
    // tokens. Retain that token behavior at this temporary leaf frontier, without
    // rebuilding/parsing an enclosing executable tree or choosing a CLR type.
    internal static JsonNode? LiteralToDom(BirLiteral value) => value switch {
        BirLiteral.IntegerLiteral number => JsonValue.Create(JsonSerializer.SerializeToElement(number.Value)),
        BirLiteral.UnsignedIntegerLiteral number => JsonValue.Create(JsonSerializer.SerializeToElement(number.Value)),
        BirLiteral.RealLiteral number => JsonValue.Create(JsonSerializer.SerializeToElement(number.Value)),
        _ => value.ToDom(),
    };

    static T[] ReadArray<T>(ref Utf8JsonReader reader, Reader<T> read)
    {
        Require(reader, JsonTokenType.StartArray);
        var values = new List<T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            values.Add(read(ref reader));
        Require(reader, JsonTokenType.EndArray);
        return values.ToArray();
    }

    static string ReadString(ref Utf8JsonReader reader)
    {
        Require(reader, JsonTokenType.String);
        return reader.GetString()!;
    }

    static TypeNode ReadFrozenType(ref Utf8JsonReader reader) => TypeNode.Parse(ReadString(ref reader));

    static void Require(Utf8JsonReader reader, JsonTokenType type)
    {
        if (reader.TokenType != type) throw new FormatException();
    }

    static void Seen(ref ulong seen, ulong field)
    {
        if ((seen & field) != 0) throw new FormatException();
        seen |= field;
    }

    static void Seen(ref UInt128 seen, UInt128 field)
    {
        if ((seen & field) != 0) throw new FormatException();
        seen |= field;
    }

    static string Discriminator(Utf8JsonReader reader, string name)
    {
        Require(reader, JsonTokenType.StartObject);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            Require(reader, JsonTokenType.PropertyName);
            var property = reader.GetString();
            if (!reader.Read()) throw new FormatException();
            if (property == name) return ReadString(ref reader);
            reader.Skip();
        }
        throw new FormatException();
    }

    static bool HasProperty(Utf8JsonReader reader, string name)
    {
        Require(reader, JsonTokenType.StartObject);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            Require(reader, JsonTokenType.PropertyName);
            var property = reader.GetString();
            if (!reader.Read()) throw new FormatException();
            if (property == name) return true;
            reader.Skip();
        }
        return false;
    }
}

internal static class BirMemberReferenceOwners
{
    // A memberRef names its declaring TypeDef in the memberRef's own assembly; the wire keeps that assembly beside the
    // head rather than on it. A consumer that reads the head as an owner reads this scoped application, never a bare
    // spelling that another reference could answer.
    internal static TypeNode? SelectedOwner(this BirMemberReference? member) =>
        member?.DeclaringType.OrDefault() is TypeNode.Fqn declaring && member.Assembly.OrDefault() is { Length: > 0 } assembly
            ? declaring with { Assembly = assembly } : member?.DeclaringType.OrDefault();
}
