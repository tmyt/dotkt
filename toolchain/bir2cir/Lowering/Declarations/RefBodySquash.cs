using System;
using DotKt.Bir;
using DotKt.Cir;

// REFERENCE-build body squashing. The pure-Kotlin reference stdlib (DotKt.Private.Stdlib.dll) is a METADATA-ONLY
// surface: every declaration keeps its full signature/type/supertype/generic/attribute metadata, but its BODY is
// replaced with a single `throw NotImplementedException()` statement. The ref dll is never executed (it is loaded
// compile-time only and substituted away at app-emit), so a thrown stub is the correct, minimal body.
//
// WHY this is a prerequisite for kotc emitting bare `kotlin.Int`: in the reference build bir2cir keeps `kotlin.*`
// primitive tokens VERBATIM (they are not lowered to the CLR primitive). If a real method body were emitted, IL
// operating on such a bare-value `kotlin.Int` (arithmetic / box / conv) would have no valid CLR primitive to act
// on. Squashing every body to a throw guarantees no such IL is ever produced — the signature carries `kotlin.Int`
// purely as metadata.
//
// Mutates the declaration tree after semantic metadata capture and before physical call binding. Only the hierarchy that ilemit emits as IL
// bodies is touched: file-level methods and the current flat type declarations' methods + constructors.
// Property accessors are already represented as methods, so they are covered by the method pass.
static partial class RefBodySquash
{
    // Metadata-only primitive facades are reference classes, not native literal stack types. Historically
    // ilemit's constant switch implicitly emitted null for these slots. Scalar projection preserves the literal
    // value first; this reference-only pass then replaces executable facade values with physical null placeholders.
    // Source semantics remain in the previously captured Kotlin metadata; this image is never executed.
    public static CirFileDeclaration LowerLiteralPlaceholders(CirFileDeclaration root,
        BirTypeLowering.PhysicalTypeContext context)
    {
        // Retained prologues can construct native values. Their selected parameter
        // is a real CLR slot even while ordinary Kotlin primitive parameters remain
        // metadata facades. Preserve that literal BEFORE the placeholder walk loses
        // its payload; neither ilemit nor an argument-type guess may repair it later.
        root = CirBodyRewrite.RewriteCirFileDeclaration(root, node => node switch {
            CirNew value when value.MemberRef.HasValue => value with {
                Args = ConstructorArguments(value.Args, ConstructorParameters(value.MemberRef.Value), context),
            },
            // Local binding already closed the winning declaration's parameter
            // vector. Annotation constructors, for example, have physical scalar
            // slots even in metadata mode; do not rebind that vector here.
            CirNew value when value.LocalCtorIndex.HasValue && value.ArgTypes.HasValue => value with {
                Args = ConstructorArguments(value.Args, value.ArgTypes.Value, context),
            },
            CirNewClr value => value with {
                Args = ConstructorArguments(value.Args, ConstructorParameters(value.MemberRef), context),
            },
            _ => node,
        });
        root = root with { Types = root.Types.Select(type => type with {
            Ctors = type.Ctors.HasValue ? OptionalField<CirConstructor[]>.Of(type.Ctors.Value.Select(ctor => ctor with {
                BaseArgs = ctor.BaseArgs.HasValue ? OptionalField<ICirExpression[]>.Of(ConstructorArguments(
                    ctor.BaseArgs.Value, ctor.BaseCtorRef.HasValue ? ConstructorParameters(ctor.BaseCtorRef.Value)
                        : ctor.DelegationSig.OrDefault(), context)) : ctor.BaseArgs,
                ThisArgs = ctor.ThisArgs.HasValue ? OptionalField<ICirExpression[]>.Of(ConstructorArguments(
                    ctor.ThisArgs.Value, ctor.DelegationSig.OrDefault(), context)) : ctor.ThisArgs,
            }).ToArray()) : type.Ctors,
        }).ToArray() };
        return CirBodyRewrite.RewriteCirFileDeclaration(root, node =>
        {
            if (node is CirConstant { Type: TypeNode.Fqn scoped } constant)
            {
                var facade = VocabularyFacade(scoped, context);
                var native = BirTypeLowering.LowerSlot(facade, context, BirTypeLowering.PhysicalSlotRole.Value, force: true);
                if (native is TypeNode.Fqn physical && facade.Name != physical.Name)
                    return constant with { Type = new TypeNode.Fqn("System.Object"), Value = new AttributeArgument.NullValue() };
            }
            return node;
        });
    }

    // CIR projection has already given compiler vocabulary its defining assembly. A literal's Kotlin primitive
    // facade is still that vocabulary: read it by its unscoped spelling only when the scope is the compile stdlib's
    // own TypeDef for it, never for another reference's namesake.
    static TypeNode.Fqn VocabularyFacade(TypeNode.Fqn type, BirTypeLowering.PhysicalTypeContext context) =>
        context.References?.VocabularyOrScoped(type) ?? type;

    static TypeNode[] ConstructorParameters(MemberRefNode selected)
    {
        var arguments = (selected.DeclaringType as TypeNode.Fqn)?.Args ?? [];
        return selected.ParameterTypes?.Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter, arguments)).ToArray();
    }

    static ICirExpression[] ConstructorArguments(ICirExpression[] arguments, TypeNode[] parameters,
        BirTypeLowering.PhysicalTypeContext context)
    {
        if (parameters == null) return arguments;
        if (arguments.Length != parameters.Length)
            throw new InvalidOperationException("bir2cir: selected metadata constructor argument count changed");
        return arguments.Select((argument, index) => {
            if (argument is CirConstant { Type: TypeNode.Fqn scoped } literal)
            {
                var facade = VocabularyFacade(scoped, context);
                var parameter = parameters[index];
                // Custom modifiers remain on the selected signature, but do not
                // change the evaluation-stack type of its value operand.
                while (parameter is TypeNode.Mod modifier) parameter = modifier.Of;
                var physical = BirTypeLowering.LowerSlot(facade, context, BirTypeLowering.PhysicalSlotRole.Value, force: true);
                // Native literal slots use unscoped CLI primitives. A scoped
                // TypeDef is not a primitive token, even when its spelling
                // normalizes to one (e.g. the reference stdlib's kotlin.Int).
                if (physical != facade && parameter is TypeNode.Fqn { Assembly: null } target
                    && BirTypeLowering.LowerSlot(target, context, BirTypeLowering.PhysicalSlotRole.Value, force: true) == target
                    && DeclarationIdentityBinding.PhysicalTypeSignature(physical)
                    == DeclarationIdentityBinding.PhysicalTypeSignature(target))
                    return literal with { Type = physical };
            }
            return argument;
        }).ToArray();
    }

}
