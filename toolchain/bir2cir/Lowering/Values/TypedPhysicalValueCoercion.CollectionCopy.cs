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
        TypeNode.Fqn rawCollectionView;

        internal BirValueBlock CollectionElementView(TypeNode.Fqn target, IBirExpression source)
        {
            const string owner = "System.Linq.Enumerable";
            if (collectionElementView == null)
            {
                TypeNode[] signature = [RawEnumerable];
                if (References == null || !References.TryResolveStaticMemberSignature(owner, "Cast", 1, true, signature, null,
                        out _, out var method, out var declaring))
                    throw new InvalidOperationException("Missing CLR collection element conversion");
                collectionElementView = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, References, method, "method", declaring, null));
            }
            EnsureRawCollectionView();
            // Cast<E> may otherwise reuse IEnumerable<T> through CLR covariance.
            // That face reads ordinary T, not the selected construction element E.
            // The facade forwards ONLY raw enumeration, including the original
            // IEnumerator and its disposal. It never copies or examines values.
            var temporary = ArrayNames.Next("$collectionCopy$");
            BirLocal Read() => new() { Name = temporary, Sty = RawEnumerable };
            var raw = new BirNew { Type = rawCollectionView, LocalCtorIndex = 0, Args = new IBirExpression[] { Read() } };
            var converted = new BirGenericStatic { Type = new TypeNode.Fqn(owner), Method = "Cast", TypeArgs = target.Args,
                MemberRef = collectionElementView, Args = new IBirExpression[] { raw }, Ret = target };
            // ICollection<E> is invariant: unlike IEnumerable<E>, it cannot
            // succeed merely through ordinary-T covariance. Preserve its native
            // Count/CopyTo path, including the original constructor's behavior.
            return new() { Type = target, Stmts = new IBirStatement[] { new BirVariable {
                Name = temporary, Type = RawEnumerable,
                Init = new BirCast { Type = RawEnumerable, E = OptionalField<IBirExpression>.Of(source) },
            } }, Result = new BirConditional { Type = target,
                Cond = new BirIsInstance { Type = new TypeNode.Fqn("System.Collections.Generic.ICollection", target.Args), E = Read() },
                Then = new BirCast { Type = target, E = Read() }, Else = converted,
            } };
        }

        void EnsureRawCollectionView()
        {
            if (rawCollectionView != null) return;
            var name = Declarations.FreshAdapterName(Document.FileClass.OrDefault() ?? "File", "CollectionCopySource");
            var self = rawCollectionView = new TypeNode.Fqn(name);
            var declaration = References.ResolveNetType(RawEnumerable.Name, 0);
            var method = declaration.GetMethod("GetEnumerator", Type.EmptyTypes);
            var getEnumerator = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, References, method, "method", declaration, null));
            var facade = new BirClassDefinition {
                Name = name, Kind = "class", Generated = true, Final = true, Vis = "internal",
                Base = OptionalField<TypeNode>.Null, Interfaces = new TypeNode[] { RawEnumerable },
                // This late physical owner implements exactly the same selected
                // raw slot it forwards; no downstream interface discovery.
                InterfaceSlotRefs = new[] { new BirInterfaceSlotSet {
                    Owner = getEnumerator.DeclaringType, Assembly = getEnumerator.Assembly, Slots = new[] { getEnumerator },
                } },
                Fields = new[] { new BirFieldDeclaration { Name = "source", Type = RawEnumerable, Vis = "private", InitOnly = true } },
                Ctors = new[] { new BirConstructor {
                    Vis = "public", Params = new[] { new BirParameter { Name = "source", Type = RawEnumerable } },
                    BaseArgs = OptionalField<IBirExpression[]>.Null,
                    Body = new IBirStatement[] { new BirSetField { OwnerType = self, Recv = new BirThis(), Name = "source",
                        Value = new BirLocal { Name = "source", Sty = RawEnumerable } } },
                } },
                Methods = new[] { new BirFunctionDeclaration {
                    Name = "GetEnumerator", Vis = "public", Virtual = true, ClrFinal = true,
                    Params = Array.Empty<BirParameter>(), Ret = RawEnumerator, BodyTerminates = true,
                    ClrInterfaceImpls = new[] { new BirMethodImpl { Owner = RawEnumerable, Member = "GetEnumerator",
                        Arity = 0, Params = Array.Empty<TypeNode>(), Ret = RawEnumerator } },
                    Body = new IBirStatement[] { new BirReturn { Value = new BirNativeInstance {
                        Type = RawEnumerable, Method = "GetEnumerator", Dispatch = "callvirt", MemberRef = getEnumerator,
                        Recv = new BirFieldGet { OwnerType = self, Name = "source", Recv = new BirThis() },
                        Args = Array.Empty<IBirExpression>(), Ret = RawEnumerator,
                    } } },
                } },
            };
            AddMembers(name, facade.Fields.Value, facade.Methods.Value);
            Document.Types = Document.Types.OrEmpty().Append<IBirTypeDeclaration>(facade).ToArray();
        }
    }
}
