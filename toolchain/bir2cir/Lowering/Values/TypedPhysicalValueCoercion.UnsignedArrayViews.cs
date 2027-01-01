using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static PhysicalValueCoercion;

static partial class TypedPhysicalValueCoercion
{
    sealed class UnsignedArrayOperands(Index index, UnsignedArrayView view)
    {
        readonly TypeNode.Fqn carrier = index.References.UnsignedCarrier(view, false);
        ReferenceMetadataIndex.LocalUnsignedSlots local;
        BirMemberReference ctorReference, getterReference;

        void Bind()
        {
            if (local != null || ctorReference != null) return;
            var refs = index.References;
            if (view.Classifier.DeclarationAssembly == null)
            {
                local = refs.PhysicalUnsignedSlots(view);
                return;
            }
            var constructor = refs.SelectedReferenceConstructor(view.Classifier, view.ConstructorId);
            var getter = refs.SelectedCallableReferenceMethod(view.Classifier, view.GetterId, isStatic: false);
            ctorReference = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(index.LocalTypes, refs, constructor,
                MemberRefNode.Kinds.Ctor, constructor.DeclaringType, null));
            getterReference = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(index.LocalTypes, refs, getter,
                MemberRefNode.Kinds.Method, getter.DeclaringType, null));
        }

        internal BirGraphValue Wrap(IBirExpression native)
        {
            Bind();
            var signature = new[] { local?.BackingSlot ?? ctorReference.ParameterTypes.Value.Single() };
            // The constructor owns the exact signature; a cast consumes its stack value.
            var backing = Cast(Graph(native), SignatureValueTypes.Of(signature[0]));
            var arguments = new IBirExpression[] { backing };
            if (local != null)
                return new BirNew { Type = carrier, LocalCtorIndex = local.ConstructorIndex, ArgTypes = signature, Args = arguments };
            return new BirNewClr { Type = carrier, ArgTypes = signature, Args = arguments, MemberRef = ctorReference };
        }

        internal BirCast Unwrap(IBirExpression nominal)
        {
            Bind();
            BirGraphValue read = local != null ? new BirCallInstance {
                Target = BirInstanceTarget.Lowered(carrier), Method = local.GetterName, LocalMethodDefinition = local.Getter,
                Recv = Field(nominal), Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), CalleeRet = local.GetterReturn, Virtual = false,
            } : new BirNativeInstance {
                Type = carrier, Method = getterReference.Name, MemberRef = getterReference,
                Recv = Field(nominal), Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), Dispatch = "call",
                Ret = getterReference.ReturnType, Sty = getterReference.ReturnType, ArgTypes = Array.Empty<TypeNode>(),
            };
            var result = Cast(read, view.Native);
            result.DirectUnsignedArrayView = view;
            return result;
        }

        // The selected source result is available through an opaque/generic
        // CLR slot. A non-null result must still carry this exact value class.
        internal BirValueBlock UnwrapOpaque(IBirExpression opaque)
        {
            var saved = new BirVariable { Type = Object, Init = Cast(Graph(opaque), Object) };
            BirLocal Read() => new() { Binding = saved.Binding, Sty = Object };
            BirConstant Nil(TypeNode type) => new() { Type = type, Value = new BirLiteral.NullLiteral() };
            return new BirValueBlock { Type = view.Native, Stmts = new IBirStatement[] { saved }, DirectUnsignedArrayView = view,
                Result = new BirConditional { Type = view.Native,
                    Cond = new BirBinaryOperation { Op = "==", Lhs = Read(), Rhs = Nil(Object) },
                    Then = Nil(view.Native), Else = Unwrap(Cast(Read(), carrier)),
                } };
        }
    }

    sealed partial class Index
    {
        readonly Dictionary<UnsignedArrayView, UnsignedArrayOperands> unsignedArrayOperands = new();
        internal UnsignedArrayOperands UnsignedOperands(UnsignedArrayView view) =>
            unsignedArrayOperands.TryGetValue(view, out var operands) ? operands
                : unsignedArrayOperands[view] = new(this, view);
    }

    // Some selected callable operands/results cross an Object or type-variable
    // slot first: e.g. a lifted receiver or a generic delegate result. A source
    // cast to the specialized array captures that semantic view before its
    // target becomes a direct vector. Recover the selected carrier here, not
    // by treating the opaque value as a raw vector.
    static BirGraphValue RecoverDirectUnsignedValue(BirCast cast, Scope scope, Index index)
    {
        if (index.ReferenceBuild || cast.DirectUnsignedArrayView is not { } view ||
            cast.Type.OrDefault() is not TypeNode.Array || !cast.E.HasValue) return null;
        var operand = cast.E.Value;
        var source = ExprType(Graph(operand), scope, index);
        if (source is TypeNode.Fqn && index.References.UnsignedView(source) == view)
            return index.UnsignedOperands(view).Unwrap(operand);
        if (source is TypeNode.Tv or TypeNode.Fqn { Args: null, Name: "object" or "System.Object" } ||
            source is TypeNode.Nullable && index.References.UnsignedView(source) == view)
            return index.UnsignedOperands(view).UnwrapOpaque(operand);
        return null;
    }

    static BirGraphValue ConvertUnsignedValue(BirGraphValue value, TypeNode source, TypeNode target, Index index,
        bool nativeExport = false)
    {
        if (index.ReferenceBuild || index.References == null || value is not IBirExpression expression ||
            source == null || target == null) return null;
        if (index.References.IsArrayStorageType(target) && source is TypeNode.Fqn { Name: "object" or "System.Object" })
            return Cast(ArrayRuntimeCall("nativeArrayStorage", Object, [Object], expression), target);
        if (source != target && (value.NativeArrayBoundValue || value.DirectUnsignedArrayView != null)
            && index.References.IsArrayStorageInterface(target))
            return source is TypeNode.Array ? Cast(value, target)
                : Cast(ArrayRuntimeCall("nativeArrayStorage", Object, [Object], Cast(value, Object)), target);
        var from = index.References.UnsignedView(source);
        BirGraphValue Unwrap() => source is TypeNode.Fqn ? index.UnsignedOperands(from).Unwrap(expression)
            : index.UnsignedOperands(from).UnwrapOpaque(expression);
        if (nativeExport && target is TypeNode.Fqn { Args: null, Name: "object" or "System.Object" })
        {
            // A native object slot can accept the actual native reference
            // without mistaking an already-opaque Kotlin box for that vector.
            if (from != null && value.DirectUnsignedArrayView == from)
                return Unwrap();
            if (value.NativeArrayBoundValue)
                return ArrayRuntimeCall("nativeArrayStorage", Object, [Object], Cast(value, Object));
            return null;
        }
        if (from != null && (target is TypeNode.Array || index.References.IsArrayStorageType(target))
            && value.DirectUnsignedArrayView == from)
            return Unwrap();
        if (source is not TypeNode.Array || value.DirectUnsignedArrayView is not { } view) return null;
        var targetView = index.References.UnsignedView(target);
        if (targetView == view && target is not TypeNode.Nullable)
            return index.UnsignedOperands(view).Wrap(expression);
        if (targetView != view && target is not TypeNode.Tv &&
            (!IsReferenceSlot(target, index.IsValue) || target is TypeNode.Array || index.References.IsArrayStorageType(target)))
            return null;

        // A nullable direct array uses the vector's null. Read it once and
        // preserve that null rather than creating a value class with no backing.
        var held = new BirVariable { Type = source, Init = Field(expression) };
        BirLocal Read() => new() { Binding = held.Binding, Sty = source };
        var wrapped = index.UnsignedOperands(view).Wrap(Read());
        var result = new BirConditional {
            Type = target,
            Cond = new BirBinaryOperation { Op = "==", Lhs = Read(),
                Rhs = new BirConstant { Type = source, Value = new BirLiteral.NullLiteral() } },
            Then = Cast(new BirConstant { Type = Object, Value = new BirLiteral.NullLiteral() }, target),
            Else = Cast(wrapped, target),
        };
        if (target is TypeNode.Nullable { Of: TypeNode.Fqn } nullable && targetView == view)
        {
            // A nullable carrier uses CLR's lifted value, not a carrier
            // constructed over a null backing reference.
            result.Then = new BirDefaultValue { Type = target };
            var material = NullableTvErasureCallRealign.CoerceForPhysicalNullableSlot(Expression(wrapped),
                index.References.UnsignedCarrier(view, false), nullable, index.IsValue, index.References);
            if (material is not BirGraphValue exact)
                throw new InvalidOperationException("Missing lifted array view conversion");
            ClrMemberResolution.BindNullableValueConversion(index.LocalTypes, index.References, exact);
            result.Else = Field(material);
        }
        return new BirValueBlock { Type = target, Stmts = new IBirStatement[] { held }, Result = result };
    }
}
