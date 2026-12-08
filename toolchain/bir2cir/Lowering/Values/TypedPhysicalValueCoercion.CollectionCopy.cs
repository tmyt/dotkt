using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class TypedPhysicalValueCoercion
{
    static readonly TypeNode.Fqn RawEnumerable = new("System.Collections.IEnumerable");
    static readonly TypeNode.Fqn RawEnumerator = new("System.Collections.IEnumerator");

    sealed partial class Index
    {
        BirMemberReference collectionElementView;

        internal BirValueBlock CollectionElementView(TypeNode.Fqn target, IBirExpression source)
        {
            const string owner = "System.Linq.Enumerable";
            if (collectionElementView == null)
            {
                TypeNode[] signature = [RawEnumerable];
                if (References == null || !References.TryResolveStaticMemberSignature(new TypeNode.Fqn(owner), "Cast", 1, true, signature,
                        out var method, out var declaring))
                    throw new InvalidOperationException("Missing CLR collection element conversion");
                collectionElementView = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, References, method, "method", declaring, null));
            }
            // The source-view selector preserves its exact GetEnumerator and
            // Current. Only a compiler-owned Kotlin cursor exposes an erased
            // payload independent of ordinary T; foreign cursors stay typed.
            var temporary = ArrayNames.Next("$collectionCopy$");
            BirLocal Read() => new() { Name = temporary, Sty = RawEnumerable };
            var runtimeOwner = new TypeNode.Fqn("DotKt.Runtime.CompilerServices.KotlinCollectionCopyKt");
            const string methodName = "collectionCopySource";
            var prepared = new BirCallStatic { Owner = runtimeOwner, Method = methodName,
                Sig = new[] { Object, Object }, Ret = Object,
                Args = new IBirExpression[] { Read(), new BirClassReference { Type = target } } };
            if (!LocalCollectionCopyRuntime)
                prepared.MemberRef = new BirMemberReference { Assembly = "DotKt.Stdlib", Kind = "method",
                    DeclaringType = runtimeOwner, Name = methodName, GenericArity = 0, CallingConvention = "static",
                    ParameterTypes = new[] { Object, Object }, ReturnType = Object };
            var converted = new BirGenericStatic { Type = new TypeNode.Fqn(owner), Method = "Cast", TypeArgs = target.Args,
                MemberRef = collectionElementView,
                Args = new IBirExpression[] { new BirCast { Type = RawEnumerable, E = prepared } }, Ret = target };
            // Keep the selected constructor's own null and ICollection<E>
            // Count/CopyTo behavior. Array covariance follows the CLR's actual
            // interface test here; no generic-interface invariance is presumed.
            return new() { Type = target, Stmts = new IBirStatement[] { new BirVariable {
                Name = temporary, Type = RawEnumerable,
                Init = new BirCast { Type = RawEnumerable, E = OptionalField<IBirExpression>.Of(source) },
            } }, Result = new BirConditional { Type = target,
                Cond = new BirBinaryOperation { Op = "==", Lhs = Read(),
                    Rhs = new BirConstant { Type = Object, Value = new BirLiteral.NullLiteral() } },
                Then = new BirCast { Type = target, E = Read() },
                Else = new BirConditional { Type = target,
                    Cond = new BirIsInstance { Type = new TypeNode.Fqn("System.Collections.Generic.ICollection", target.Args), E = Read() },
                    Then = new BirCast { Type = target, E = Read() }, Else = converted,
                },
            } };
        }
    }
}
