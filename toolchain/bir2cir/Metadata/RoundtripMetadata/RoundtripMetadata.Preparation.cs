using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // Grant only the current declaration occurrences at the metadata seam.
    // CompleteMetadata remains the sole interpreter/encoder of these facts.
    internal static void PrepareMetadata(BirFileDeclaration file, bool runtimeMode,
        Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration,
            BirRoundtripDeclarationIdentity> reportIdentityTransfer)
    {
        ArgumentNullException.ThrowIfNull(reportIdentityTransfer);
        file.RoundtripMetadataPending = true;
        Methods(file.Methods.OrEmpty(), null);
        Fields(file.Fields.OrEmpty());
        Properties(file.Properties.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            PrepareHeader(type, runtimeMode);
            if (!runtimeMode && type.Kind.OrDefault() == "enum") continue;
            Methods(type.Methods.OrEmpty(), type);
            Fields(type.Fields.OrEmpty());
            Properties(type.Properties.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty())
            {
                constructor.RoundtripMetadataPending = true;
                if (constructor.VersionOverload.OrDefault())
                {
                    constructor.VersionOverload = default;
                    constructor.Attrs = Add(constructor.Attrs, new BirAttribute {
                        Attr = new TypeNode.Fqn("System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
                        AttrExternal = true, AttrAssembly = "System.Runtime",
                        ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirAttributeValue>(),
                    });
                }
                // Constructor declarations own source kind and identity, not
                // a method-generic frame or reified-method parameter vectors.
                var identity = new BirRoundtripDeclarationIdentity {
                    DeclarationId = constructor.DeclarationId,
                    DeclarationSourceName = constructor.DeclarationSourceName,
                    ConstructorPrimary = constructor.Primary,
                };
                if (IdentityPresent(identity)) constructor.RoundtripDeclarationIdentity = identity;
                constructor.DeclarationId = default;
                constructor.DeclarationSourceName = default;
                constructor.Primary = default;
                Parameters(constructor.Params.OrEmpty());
            }
        }

        void Methods(BirFunctionDeclaration[] methods, IBirTypeDeclaration owner)
        {
            foreach (var method in methods)
            {
                method.RoundtripMetadataPending = true;
                // These wrappers need ordinary signature allocation, but must neither
                // enter the supplemental Kotlin callable list nor reappear in KLIB.
                if (method.VersionOverload.OrDefault())
                {
                    method.VersionOverload = default;
                    method.Generated = true;
                    method.DeclarationSourceName = default;
                }
                var published = method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault();
                if (published != null && method.DeclarationId.HasValue && method.DeclarationId.Value != published)
                    throw new InvalidOperationException("Published physical declaration identity changed during allocation");
                // A caller reads the exact CLI signature. Only an overriding
                // declaration needs to know who owns its modifiers.
                bool overrideSlot = owner != null && !method.Static.OrDefault() &&
                    (owner is BirInterfaceDefinition || method.SourceCallableVirtual ||
                     method.Virtual.OrDefault() || method.Abstract.OrDefault() || method.Override.OrDefault());
                var identity = new BirRoundtripDeclarationIdentity {
                    DeclarationId = published == null ? method.DeclarationId : OptionalField<string>.Of(published),
                    InheritedSources = method.RoundtripDeclarationIdentity.OrDefault()?.InheritedSources ?? default,
                    DeclarationSourceName = method.DeclarationSourceName,
                    DeclarationSignatureAllocation = overrideSlot ? method.DeclarationSignatureAllocation : default,
                    DeclarationSemanticSignature = method.DeclarationSemanticSignature,
                    SemanticReifiedIndices = method.SemanticReifiedIndices,
                    NullableWitnessIndices = method.NullableWitnessIndices,
                    ReflectedWitnessIndices = method.ReflectedWitnessIndices,
                    NullableRepresentationFrame = method.NullableRepresentationFrame,
                };
                if (IdentityPresent(identity)) method.RoundtripDeclarationIdentity = identity;
                // Custody is reported on the actual attached target while the
                // original raw ID is still available to the strict ledger.
                if (method.DeclarationId.HasValue) reportIdentityTransfer(file, owner, method, identity);
                method.DeclarationId = default;
                method.DeclarationSourceName = default;
                method.DeclarationSignatureAllocation = default;
                method.DeclarationSemanticSignature = default;
                method.SemanticReifiedIndices = default;
                method.NullableWitnessIndices = default;
                method.ReflectedWitnessIndices = default;
                method.NullableRepresentationFrame = default;
                if (runtimeMode) method.MethodTypeParameterBoundsPre = default;
                else if (method.MethodTypeParameterBoundsPre.IsPresent)
                {
                    method.RoundtripMethodBounds = method.MethodTypeParameterBoundsPre;
                    method.MethodTypeParameterBoundsPre = default;
                }
                Parameters(method.Params.OrEmpty());
            }
        }
        static void Fields(BirFieldDeclaration[] fields)
        { foreach (var field in fields) field.RoundtripMetadataPending = true; }
        static void Properties(BirPropertyDeclaration[] properties)
        { foreach (var property in properties) property.RoundtripMetadataPending = true; }
        static void Parameters(BirParameter[] parameters)
        { foreach (var parameter in parameters) parameter.RoundtripMetadataPending = true; }
    }

    static bool IdentityPresent(BirRoundtripDeclarationIdentity identity) => identity.DeclarationId.IsPresent
        || identity.DeclarationSourceName.IsPresent || identity.DeclarationSignatureAllocation.IsPresent
        || identity.DeclarationSemanticSignature.IsPresent || identity.SemanticReifiedIndices.IsPresent
        || identity.NullableWitnessIndices.IsPresent || identity.NullableRepresentationFrame.IsPresent
        || identity.ConstructorPrimary.IsPresent;

    static void PrepareHeader(IBirTypeDeclaration type, bool runtimeMode)
    {
        switch (type)
        {
            case BirClassDefinition value:
                value.RoundtripTypeHeaderPending = true;
                if (runtimeMode) value.KotlinSupertypesPre = default;
                else if (type.Kind.OrDefault() != "enum" && value.KotlinSupertypesPre.IsPresent)
                { value.RoundtripSupertypesPre = value.KotlinSupertypesPre; value.KotlinSupertypesPre = default; }
                break;
            case BirInterfaceDefinition value:
                value.RoundtripTypeHeaderPending = true;
                if (runtimeMode) value.KotlinSupertypesPre = default;
                else if (type.Kind.OrDefault() != "enum" && value.KotlinSupertypesPre.IsPresent)
                { value.RoundtripSupertypesPre = value.KotlinSupertypesPre; value.KotlinSupertypesPre = default; }
                break;
            case BirEnumDefinition value:
                value.RoundtripTypeHeaderPending = true;
                if (runtimeMode) value.KotlinSupertypesPre = default;
                break;
        }
    }
}
