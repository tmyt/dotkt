using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A singleton-class enum has the same Kotlin comparison contract as a native CLR enum. Give it a real
// compiler-owned comparison face so dispatch works without an impossible System.Enum bound or taking over a
// user-authored CLR IComparable implementation.
// The ordinal field comes only from the producer's explicit enum map, never from a physical-name convention.
static class RichEnumComparisonSynthesis
{
    internal const string Face = "DotKt.Runtime.CompilerServices.KotlinEnumComparison";
    const string RuntimeBase = "DotKt.Runtime.CompilerServices.KotlinEnumComparable";
    internal static BirFileDeclaration Apply(BirFileDeclaration root,
        Func<ReferenceMetadataIndex.RuntimeInstanceSlot> selectComparison, ReferenceMetadataIndex references)
    {
        if (!root.Types.HasValue) return root;
        return root with { Types = root.Types.Value.Select(type =>
        {
            if (type is not BirClassDefinition { RichEnum.HasValue: true } declaration) return type;
            var slot = selectComparison();
            var face = slot.Owner;
            var selectedBase = references?.CompilerRuntimeConstructor(RuntimeBase) ?? (new TypeNode.Fqn(RuntimeBase), null);
            var owner = declaration.Name.Value;
            var ordinal = EnumValueLowering.RichInstanceField(declaration, declaration.RichEnum.Value.Ordinal.Value);
            var names = declaration.Methods.OrEmpty().Select(method => method.Name.OrDefault()).ToHashSet();
            var suffix = 0;
            string name;
            do { name = "$enumComparison$" + suffix++; } while (names.Contains(name));
            BirFieldGet Ordinal(IBirExpression receiver) => LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = new TypeNode.Fqn(owner), Name = ordinal.Name, Recv = OptionalField<IBirExpression>.Of(receiver),
            }, ordinal);
            var bridge = new BirFunctionDeclaration {
                Name = name, Static = false, Virtual = true, Override = false,
                Abstract = false, Vis = "private", Generated = true, PhysicalSlotBridge = true,
                Params = new[] { new BirParameter { Name = "other", Type = new TypeNode.Fqn("kotlin.Any") } },
                Ret = new TypeNode.Fqn("kotlin.Int"),
                Body = new IBirStatement[] { new BirReturn { Value = new BirBinaryOperation {
                    Op = "-", Lhs = Ordinal(new BirThis()),
                    Rhs = Ordinal(new BirCast { Type = new TypeNode.Fqn(owner), E = new BirLocal { Name = "other" } }),
                } } },
                ClrInterfaceImpls = new[] { new BirMethodImpl {
                    Owner = face, Member = "compareEnumTo", Arity = 0,
                    Params = new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, Ret = new TypeNode.Fqn("kotlin.Int"),
                    SelectedReferenceMethod = slot.Reference,
                    LocalOverrideTarget = slot.Reference == null ? slot.Identity : null,
                } },
            };
            return declaration with {
                Base = selectedBase.Owner,
                Ctors = declaration.Ctors.HasValue ? OptionalField<BirConstructor[]>.Of(declaration.Ctors.Value.Select(constructor =>
                    constructor.ThisArgs.HasValue ? constructor : constructor with {
                        BaseArgs = Array.Empty<IBirExpression>(), DelegationSig = Array.Empty<TypeNode>(),
                        DelegationDeclarationId = selectedBase.Identity == null ? default(OptionalField<string>) : selectedBase.Identity,
                    }).ToArray()) : declaration.Ctors,
                Interfaces = declaration.Interfaces.OrEmpty().Append(face).ToArray(),
                Methods = declaration.Methods.OrEmpty().Append(bridge).ToArray(),
            };
        }).ToArray() };
    }
}
