using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A singleton-class enum has the same Kotlin comparison contract as a native CLR enum. Give it a real
// compiler-owned comparison face so dispatch works without an impossible System.Enum bound or taking over a
// user-authored CLR IComparable implementation.
// Instance reads use only fields selected by the producer's enum map, including in erased contexts.
static class RichEnumComparisonSynthesis
{
    internal const string Face = "DotKt.Runtime.CompilerServices.KotlinEnumComparison";
    const string RuntimeBase = "DotKt.Runtime.CompilerServices.KotlinEnumComparable";
    internal static BirFileDeclaration Apply(BirFileDeclaration root,
        Func<string, int, ReferenceMetadataIndex.RuntimeInstanceSlot> select, ReferenceMetadataIndex references)
    {
        if (!root.Types.HasValue) return root;
        return root with { Types = root.Types.Value.Select(type =>
        {
            if (type is not BirClassDefinition { RichEnum.HasValue: true } declaration) return type;
            var slot = select("compareEnumTo", 1);
            var face = slot.Owner;
            var selectedBase = references?.CompilerRuntimeConstructor(RuntimeBase) ?? (new TypeNode.Fqn(RuntimeBase), null);
            var owner = declaration.Name.Value;
            var ordinal = EnumValueLowering.RichInstanceField(declaration, declaration.RichEnum.Value.Ordinal.Value);
            // These bridges are named before physical allocation. Reserve both
            // the current BIR spelling and the user's fixed CLR spelling.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in declaration.Methods.OrEmpty())
            {
                if (method.Name.HasValue) names.Add(method.Name.Value);
                if (method.ExplicitClrName.HasValue) names.Add(method.ExplicitClrName.Value);
            }
            var suffix = 0;
            string FreshName()
            {
                string name;
                do { name = "$enumComparison$" + suffix++; } while (names.Contains(name));
                return name;
            }
            BirFieldGet Read(BirFieldDeclaration field, IBirExpression receiver) => LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = new TypeNode.Fqn(owner), Name = field.Name, Recv = OptionalField<IBirExpression>.Of(receiver),
            }, field);
            var other = new BirParameter { Name = "other", Type = new TypeNode.Fqn("kotlin.Any") };
            var bridge = new BirFunctionDeclaration {
                Name = FreshName(), Static = false, Virtual = true, Override = false,
                Abstract = false, Vis = "private", Generated = true, PhysicalSlotBridge = true,
                Params = new[] { other },
                Ret = new TypeNode.Fqn("kotlin.Int"),
                Body = new IBirStatement[] { new BirReturn { Value = new BirBinaryOperation {
                    Op = "-", Lhs = Read(ordinal, new BirThis()),
                    Rhs = Read(ordinal, new BirCast { Type = new TypeNode.Fqn(owner), E = new BirLocal { Binding = other.Binding } }),
                } } },
                ClrInterfaceImpls = new[] { slot.Bind(new BirMethodImpl {
                    Member = "compareEnumTo", Arity = 0,
                    Params = new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, Ret = new TypeNode.Fqn("kotlin.Int"),
                }) },
            };
            // Enum<*> and bounded generic reads use the same fields as concrete reads.
            // A real field operand remains reachable even without reflection metadata.
            BirFunctionDeclaration Reader(string member, BirFieldDeclaration field, TypeNode result) => bridge with {
                Name = FreshName(), Params = Array.Empty<BirParameter>(), Ret = result,
                Body = new IBirStatement[] { new BirReturn { Value = Read(field, new BirThis()) } },
                ClrInterfaceImpls = new[] { select(member, 0).Bind(new BirMethodImpl {
                    Member = member, Arity = 0, Params = Array.Empty<TypeNode>(), Ret = result,
                }) },
            };
            var nameField = EnumValueLowering.RichInstanceField(declaration, declaration.RichEnum.Value.Name.Value);
            return declaration with {
                Base = selectedBase.Owner,
                Ctors = declaration.Ctors.HasValue ? OptionalField<BirConstructor[]>.Of(declaration.Ctors.Value.Select(constructor =>
                    constructor.ThisArgs.HasValue ? constructor : constructor with {
                        BaseArgs = Array.Empty<IBirExpression>(), DelegationSig = Array.Empty<TypeNode>(),
                        DelegationDeclarationId = selectedBase.Identity == null ? default(OptionalField<string>) : selectedBase.Identity,
                    }).ToArray()) : declaration.Ctors,
                Interfaces = declaration.Interfaces.OrEmpty().Append(face).ToArray(),
                Methods = declaration.Methods.OrEmpty().Concat(new[] { bridge,
                    Reader("readEnumName", nameField, new TypeNode.Fqn("kotlin.String")),
                    Reader("readEnumOrdinal", ordinal, new TypeNode.Fqn("kotlin.Int")) }).ToArray(),
            };
        }).ToArray() };
    }
}
