using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BirTypeLowering
{
    // One owning projection. The generated field profile selects physical slots;
    // generic-frame traversal alone is deliberately not this pass's domain.
    internal static void Apply(BirFileDeclaration root, PhysicalTypeContext context,
        Func<string, SourceModuleIndex.Declaration?> selectStdlibDeclaration = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(context);
        if (!context.RefBuild) UnsignedArrayViewLowering.RecordDirectValues(root, context.References);
        Project(root, force: false);

        void Project(BirGraphValue node, bool force)
        {
            var declaration = node as IBirTypeDeclaration;
            var annotation = declaration?.Mods.OrDefault()?.Annotation.OrDefault() == true;
            var here = force || annotation || declaration?.Base.OrDefault() is TypeNode.Fqn attribute
                && attribute.Name.EndsWith("System.Attribute", StringComparison.Ordinal);
            if (node is BirMemberReference reference)
            {
                // The open declaration and signature are already CLR metadata.
                // Only the caller's arguments belong to this type projection.
                if (reference.DeclaringType.OrDefault() is TypeNode.Fqn { Args: { } args } head)
                    reference.DeclaringType = head with {
                        Args = ProjectTypes(args, BirPhysicalTypeRole.GenericArgument, here, context),
                    };
                return;
            }
            // The retained CLR obligations do not own Kotlin declarations.
            // Publish their MethodDef identities before projection consumes the selected edges.
            if (declaration?.Name.OrDefault() is string owner)
            {
                // Executable carriers can introduce fresh owned generic rows during
                // materialization. Their enclosing source constraints stay intact;
                // only the new physical declaration's constraints are projected here.
                foreach (var parameter in declaration.TypeParams.OrEmpty())
                    if (parameter.Constraints.HasValue)
                        parameter.Constraints = NullableGenericErasure.PhysicalValueBounds(parameter.Constraints.Value, context.IsValue);
                foreach (var slot in declaration.Methods.OrEmpty())
                    if (slot.FakeOverride.OrDefault() && slot.Abstract.OrDefault()
                        // Event handles publish their own getter and selected event association.
                        && slot.KotlinPropertyAccessorCarrier.OrDefault()?.Inherited.OrDefault() != true
                        && !slot.RoundtripDeclarationIdentity.HasValue
                        && RoundtripMetadata.SelectedOverrideIds(slot) is { Length: > 0 } selected)
                        RoundtripMetadata.PublishInheritedMethod(slot, owner, selected);
            }
            if (node is BirNew construction)
            {
                if (!construction.Args.HasValue || !construction.ArgTypes.HasValue)
                    throw new InvalidDataException($"{context.File}: malformed current `new`: args and argTypes are required");
                if (construction.Args.Value.Length != construction.ArgTypes.Value.Length
                    || construction.ArgTypes.Value.Any(type => type == null))
                    throw new InvalidDataException($"{context.File}: malformed current `new`: argTypes must match args");
            }
            if (node is BirConvert conversion && (!conversion.E.HasValue || !conversion.To.HasValue))
                throw new InvalidDataException($"{context.File}: malformed current `conv`: e and to are required");

            // Birth the positional metadata from ORIGINAL scalar facts, before
            // physical rewriting destroys a suspend shape or a Nothing return.
            var metadata = CapturePhysicalMetadata(node);
            // The override markers are consumed here. A declaration ID names an open method,
            // not which of its constructed interface slots the frontend selected.
            if (node is BirFunctionDeclaration method && method.Overrides.HasValue
                && (method.TypeParams.OrEmpty().Length != 0
                    || DeclarationIdentityBinding.IsInheritedAwaitProjection(method.DeclarationId.OrDefault())))
                method.ConstructedOverrideOwners = method.Overrides.Value
                    .Where(edge => edge.DeclarationId.HasValue && edge.Owner.OrDefault() is TypeNode.Fqn { Args.Length: > 0 })
                    .Select(edge => (edge.PhysicalDeclarationId.OrDefault() ?? edge.DeclarationId.Value,
                        (TypeNode.Fqn)ProjectType(edge.Owner.Value, BirPhysicalTypeRole.Owner, here, context)))
                    .Distinct().ToArray();
            if (node is BirFunctionDeclaration selectedBody
                && selectedBody.DeclarationId.HasValue && selectedBody.Overrides.HasValue)
            {
                // A view contributes a distinct virtual obligation only if it
                // publishes a MethodDef. Keep its applied owner and projection
                // identity paired; a reached declaration's ID alone is not enough.
                var cold = selectedBody.DeclarationId.Value.EndsWith("|cold", StringComparison.Ordinal);
                var views = selectedBody.Overrides.OrEmpty().Where(edge => !DeclarationIdentityBinding.SelectsMethodDefinition(edge))
                    .Select(edge => (Owner: edge.Owner.OrDefault() as TypeNode.Fqn, Targets: RoundtripMetadata.InheritedKotlinTargetIds(edge)))
                    .Where(view => view.Owner != null && view.Targets.Length != 0 && !context.References.IsAliasedOwner(view.Owner))
                    .Select(view => (Id: view.Owner.DeclarationAssembly == null
                            ? DeclarationIdentityBinding.InheritedProjectionId(view.Owner.Name, view.Targets) + (cold ? "|cold" : "")
                            : context.References.PublishedInheritedProjection(view.Owner, view.Targets, cold),
                        Owner: (TypeNode.Fqn)ProjectType(view.Owner, BirPhysicalTypeRole.Owner, here, context)))
                    .Where(view => view.Id != null);
                selectedBody.ConstructedOverrideOwners = (selectedBody.ConstructedOverrideOwners ?? []).Concat(views).Distinct().ToArray();
            }
            if (node is BirFunctionDeclaration objectOverride)
                ClrMemberResolution.CaptureObjectSlotRole(objectOverride, selectStdlibDeclaration);
            if (node is BirFunctionDeclaration nativeBody && nativeBody.Overrides.HasValue)
                nativeBody.SelectedNativeOverrides = nativeBody.Overrides.Value
                    .Where(edge => edge.NativeMethodKey.HasValue && edge.Member.HasValue && edge.Owner.OrDefault() is TypeNode.Fqn)
                    .Select(edge => (Owner: ProjectType(edge.Owner.Value, BirPhysicalTypeRole.Owner, here, context) as TypeNode.Fqn,
                        Member: edge.Member.Value, Key: edge.NativeMethodKey.Value))
                    .Where(edge => edge.Owner != null).Distinct().ToArray();
            var unitValue = node is BirConstant constant && IsUnitHead(constant.Type.OrDefault())
                || node is BirTry expression && IsUnitHead(expression.Type.OrDefault());
            if (node.ClosedNativeConstructionViews is { } constructions)
                node.ClosedNativeConstructionViews = constructions.Select(view => view with {
                    Source = (TypeNode.Fqn)ProjectType(view.Source, BirPhysicalTypeRole.Value, here, context),
                    Physical = (TypeNode.Fqn)ProjectType(view.Physical, BirPhysicalTypeRole.Value, here, context),
                }).ToArray();
            node.RewritePhysicalFieldsInPlace(
                (_, role, type) => ProjectType(type, role, here, context),
                (_, role, types) => ProjectTypes(types, role, here, context, node),
                (_, role, slot) => Project(slot.Read(), here || role == BirPhysicalTypeRole.Attributes));
            node.ConsumePhysicalSourceFacts();
            metadata();

            if (annotation)
            {
                // The CLR base is the configured core Attribute; a primary
                // constructor delegates to its one parameterless constructor.
                var references = context.References
                    ?? throw new InvalidOperationException($"{context.File}: annotation lowering has no reference universe");
                var attributeBase = ClrMemberResolution.CoreOwner(references, "System.Attribute");
                var baseConstructor = ClrMemberResolution.AuthoredConstructorKey(references, attributeBase, Array.Empty<TypeNode>());
                declaration.Base = attributeBase;
                foreach (var constructor in declaration.Ctors.OrEmpty())
                {
                    if (constructor.ThisArgs.HasValue) continue;
                    if (!constructor.BaseArgs.HasValue) constructor.BaseArgs = Array.Empty<IBirExpression>();
                    constructor.DelegationDeclarationId = default;
                    constructor.DelegationNativeKey = baseConstructor;
                }
                declaration.Mods.Value.Annotation = default;
            }
            if (unitValue)
            {
                if (node is BirConstant literal) literal.Type = VoidType;
                else ((BirTry)node).Type = VoidType;
            }
        }
    }

    static bool IsUnitHead(TypeNode type) => type is TypeNode.Fqn { Name: "kotlin.Unit" };

    static TypeNode[] ProjectTypes(TypeNode[] types, BirPhysicalTypeRole role, bool force,
        PhysicalTypeContext context, BirGraphValue declaration = null)
    {
        if (role != BirPhysicalTypeRole.Interfaces || context.RefBuild && !force)
            return types.Select(type => type == null ? null : ProjectType(type, role, force, context)).ToArray();
        // A declaration can contribute several marker facets, or share a
        // physical face with another declaration. Record the actual output
        // index while expanding, before any later representation changes.
        var facts = NullableRepresentationViews.TypeFacts(declaration);
        var rows = facts?.Interfaces == null ? null : new int[types.Length];
        var output = new List<TypeNode>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        int Add(TypeNode face)
        {
            var key = SupertypeGraph.TypeKey(face);
            if (seen.TryAdd(key, output.Count)) output.Add(face);
            return seen[key];
        }
        for (int i = 0; i < types.Length; i++)
        {
            var row = -1;
            if (types[i] is TypeNode.Fqn owner && context.InterfaceMarkers?.Invoke(owner) is { Count: > 0 } markers)
                foreach (var marker in markers)
                {
                    var facet = Add(ProjectType(marker, BirPhysicalTypeRole.Owner, force, context));
                    if (row < 0) row = facet;
                }
            else row = Add(ProjectType(types[i], BirPhysicalTypeRole.Value, force, context));
            if (rows != null) rows[i] = row;
        }
        if (rows != null) NullableRepresentationViews.SetTypeFacts(declaration, facts.RemapInterfaces(rows));
        return output.ToArray();
    }

    static TypeNode ProjectType(TypeNode type, BirPhysicalTypeRole role, bool force, PhysicalTypeContext context)
        => role switch
        {
            BirPhysicalTypeRole.Structural => ProjectTypeStructure(type, force, context),
            BirPhysicalTypeRole.Return => LowerSlot(type, context, PhysicalSlotRole.Return, force),
            BirPhysicalTypeRole.Owner => LowerSlot(type, context, PhysicalSlotRole.Owner, force),
            BirPhysicalTypeRole.Delegate => LowerSlot(type, context, PhysicalSlotRole.Delegate, force),
            BirPhysicalTypeRole.GenericArgument => LowerSlot(type, context, PhysicalSlotRole.GenericArgument, force),
            _ => LowerSlot(type, context, PhysicalSlotRole.Value, force),
        };

    // An unclassified structured Type is not an ordinary value slot. Preserve
    // its head/wrappers, but recurse over the old structural field effect: Fn
    // params/ret and Array.elem are physical slots even inside such a carrier.
    static TypeNode ProjectTypeStructure(TypeNode type, bool force, PhysicalTypeContext context)
    {
        TypeNode Structure(TypeNode value) => ProjectTypeStructure(value, force, context);
        TypeNode Value(TypeNode value) => LowerSlot(value, context, PhysicalSlotRole.Value, force);
        TypeNode Return(TypeNode value) => LowerSlot(value, context, PhysicalSlotRole.Return, force);
        return type switch
        {
            TypeNode.Fqn value => value with { Args = value.Args?.Select(Structure).ToArray() },
            TypeNode.Fn value => value with { Ret = Return(value.Ret), Params = value.Params.Select(Value).ToArray(),
                Recv = value.Recv is { } receiver ? Structure(receiver) : null,
                Ctx = value.Ctx?.Select(Structure).ToArray() },
            TypeNode.FnPtr value => value with { Ret = Return(value.Ret), Params = value.Params.Select(Value).ToArray() },
            TypeNode.Array value => value with { Elem = Value(value.Elem) },
            TypeNode.Nullable value => value with { Of = Structure(value.Of) },
            TypeNode.Oblivious value => value with { Of = Structure(value.Of) },
            TypeNode.Projection value => value with { Of = Structure(value.Of) },
            TypeNode.ByRef value => value with { Of = Structure(value.Of) },
            TypeNode.Ptr value => value with { Of = Structure(value.Of) },
            TypeNode.Mod value => value with { M = Structure(value.M), Of = Structure(value.Of) },
            _ => type,
        };
    }

    static Action CapturePhysicalMetadata(BirGraphValue node)
    {
        TypeNode Suspend(OptionalField<TypeNode> saved, TypeNode original) =>
            saved.HasValue ? BirGraphValue.CopyType(saved.Value)
            : original is TypeNode.Fn { Suspend: true } ? BirGraphValue.CopyType(original) : null;
        // These are the actual declaration metadata buyers. MethodImpls and
        // executable values do not acquire declaration-only positional facts.
        switch (node)
        {
            case BirParameter parameter:
            {
                var shape = Suspend(parameter.SuspendFnTypePre, parameter.Type.OrDefault());
                return () => { if (shape != null) parameter.SuspendFnType = shape; };
            }
            case BirFieldDeclaration field:
            {
                var shape = Suspend(field.SuspendFnTypePre, field.Type.OrDefault());
                return () => { if (shape != null) field.SuspendFnType = shape; };
            }
            case BirPropertyDeclaration property:
            {
                var shape = Suspend(property.SuspendFnTypePre, property.Type.OrDefault());
                return () => { if (shape != null) property.SuspendFnType = shape; };
            }
            case BirFunctionDeclaration method:
            {
                var shape = Suspend(method.RetSuspendFnTypePre, method.Ret.OrDefault());
                var nothing = method.Ret.OrDefault() is TypeNode.Fqn { Name: "kotlin.Nothing" };
                return () => {
                    if (shape != null) method.RetSuspendFnType = shape;
                    if (nothing) method.RetNothing = true;
                };
            }
            default: return () => { };
        }
    }
}
