using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using FieldTypes = System.Collections.Generic.Dictionary<FieldDefinitionIdentity, DotKt.Bir.TypeNode>;

// bir2cir — GenericDelegateInstantiation (#191): a delegated property backed by a GENERIC user delegate
// (`var x by D<T>(…)`, whose `operator fun getValue(…): T` / `setValue(…, nv: T)` are generic over T)
// miscompiles — BadImageFormatException at load / ilverify `found 'string' expected '!0'`.
//
// kotc emits the delegate's `getValue`/`setValue` dispatch with the delegate class's BARE FQN identity as the
// `ownerType` (`"D"`, no type args — the kotc-purity contract: it names the type, bir2cir derives the CLR
// resolution) while the backing `$delegate` field/local carries the CONCRETE instantiation `D<String>`. With a
// bare open owner ilemit builds the method reference against the OPEN generic `D`1` (getValue returns `!0`,
// setValue takes `!0`), but the receiver on the stack is the constructed `D`1<string>` — ECMA-335 §II.9.8: the
// effective member signature comes from the CONSTRUCTED declaring type, so an open owner mismatches the
// constructed receiver (ilverify StackUnexpected, load BadImageFormatException). A NON-generic delegate has no
// type args to lose, so it already worked.
//
// Fix (exactly bir2cir's job — the delegated-property analog of GenericSelfInstantiation): for a delegate
// accessor call (`getValue`/`setValue`/`provideDelegate`) whose `ownerType` is a bare generic FQN, recover the
// receiver's static instantiation and, when it instantiates that very owner (`D<String>`), rewrite `ownerType`
// to the constructed token. Runs BEFORE BirTypeLowering, which then lowers `D<kotlin.String>` to the CLR
// constructed generic consistently with the receiver field/local — so the `!0` slot binds to the concrete arg
// on both sides.
//
// Two receiver shapes recover the instantiation differently under #122's sty/lexical-scope model:
//   • a `local` `$delegate` (a `val x by D(…)` LOCAL property) carries its declared `D<…>` via the lexical
//     environment, so BirGraphStaticType.Surface resolves it directly.
//   • a `field`/`staticField` `$delegate` (a MEMBER / TOP-LEVEL property) is a bare read carrying no `sty`/`ret`
//     stamp (#122 dropped the global field-type collect that used to answer it). Its constructed type is the
//     DECLARED field type from the BIR type table (`types[].fields[]` / top-level `fields[]`), a carried
//     frontend fact — NOT a ref.dll re-resolution. When the enclosing class is generic (`class C<T>{var x by D(…)}`),
//     that declared type is `D<!type#0>`; we substitute the enclosing type-vars with the receiver-owner's own
//     actual args (`C<String>` -> `D<String>`).
static partial class GenericDelegateInstantiation
{
    static readonly HashSet<string> Accessors = new(System.StringComparer.Ordinal)
        { "getValue", "setValue", "provideDelegate" };

    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots)
    {
        var fields = CollectFieldTypes(roots);
        foreach (var root in roots)
        {
            // BirGraphStaticType.Surface reads the frontend `sty` stamp via lexical scope — no global
            // Refs/LocalTypes collect setup is needed (that re-inference machinery was removed). A bare
            // `field`/`staticField` `$delegate` read carries no stamp, so its declared type comes from `fields`.
            Walk(root, ImmutableDictionary.Create<string,TypeNode>(System.StringComparer.Ordinal), fields);
        }
    }

    static FieldTypes CollectFieldTypes(IReadOnlyList<BirFileDeclaration> roots)
    {
        var fields = new FieldTypes();
        foreach (var root in roots)
        foreach (var field in root.Fields.OrEmpty().Concat(root.Types.OrEmpty().SelectMany(type => type.Fields.OrEmpty())))
            if (field.LocalFieldDefinition is { } selected) fields.Add(selected, field.Type.Value);
        return fields;
    }

    static void Walk(BirGraphValue node, ImmutableDictionary<string,TypeNode> scope, FieldTypes fields)
    {
        if (node == null || node is IBirExecutablePayload) return;
        var child = scope;
        node.VisitSourceParameters((name, type) => child = child.SetItem(name, type));
        // Preserve preorder: this accessor first closes its direct field receiver, then its own owner.
        if (node is BirCallInstance call) Rewrite(call, child, fields);
        node.VisitSourceChildren(slot => Walk(slot.Value, child, fields), region => {
            var current = child;
            foreach (var statement in region.Statements)
            {
                Walk((BirGraphValue)statement, current, fields);
                // A declaration enters only its subsequent siblings, never its own initializer or another vector.
                if (statement is BirVariable { Name.HasValue: true, Type.HasValue: true } variable)
                    current = current.SetItem(variable.Name.Value, variable.Type.Value);
            }
            // The old walk gave sibling result fields the incoming scope, not the completed statement-vector scope.
            if (region.Result is { } result) Walk(result.Value, child, fields);
        });
    }

    static void Rewrite(BirCallInstance call, IReadOnlyDictionary<string,TypeNode> scope, FieldTypes fields)
    {
        if (!call.Method.HasValue || !Accessors.Contains(call.Method.Value) || !call.Recv.HasValue) return;
        var recv = call.Recv.Value;
        // (a) The `$delegate` field itself, when the ENCLOSING class is generic (`class C<T> { var x by D(…) }`
        //     accessed as `c.x` from outside): kotc emits the field read with a BARE owner (`C`, no args) while the
        //     receiver is the constructed `C<String>`. A bare field owner loads the OPEN field type (`D<!0>`),
        //     mismatching the constructed-`D<String>` getValue call below. Instantiate the field owner from its own
        //     receiver so the load yields `D<String>`.
        if (recv is BirFieldGet field) InstantiateOwnerFromRecv(field, scope);
        // (b) The delegate accessor names the bare classifier. An already constructed owner, such as the
        //     stdlib ReadWriteProperty application, states its own frame and must stay untouched.
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn owner) return;
        if (owner.Args is { Length: > 0 }) return;
        // The receiver IS the delegate instance; its static type is the constructed `D<…>`. Rewrite only when it
        // instantiates this very owner (including its declaration scope), so a subtype/unrelated recovery never rewrites the owner.
        if (RecoverDelegateType(recv, scope, fields) is not TypeNode.Fqn { Args: { Length: > 0 } } inst) return;
        if ((inst with { Args = owner.Args }) != owner) return;
        call.Target = call.Target.WithOwnerType(BirGraphValue.CopyType(inst));
    }

    // The delegate instance receiver's constructed static type. A `field`/`staticField` read has no `sty`/`ret` stamp,
    // so its type is the DECLARED field type (with the enclosing type's type-vars substituted by the receiver-owner's
    // actual args — the field owner was just instantiated by InstantiateOwnerFromRecv). Every other receiver shape
    // (a `local` `$delegate`, a `provideDelegate` temp) resolves through the sty/lexical-scope Surface as before.
    static TypeNode RecoverDelegateType(IBirExpression recv, IReadOnlyDictionary<string,TypeNode> scope, FieldTypes fields)
    {
        var owner = recv switch {
            BirFieldGet field => field.OwnerType.OrDefault(),
            BirStaticFieldGet field => field.OwnerType.OrDefault(),
            _ => null,
        };
        if (owner is TypeNode.Fqn { DeclarationAssembly: null } fqn
            && recv is BirGraphValue { LocalFieldDefinition: { } selected } && fields.TryGetValue(selected, out var declared))
            return SupertypeGraph.SubstOwnerTvs(declared, fqn.Args ?? []);
        return BirGraphStaticType.Surface(recv, scope);
    }

    // Instantiate a BARE generic owner on a `field` read from its OWN receiver's static type (`x$delegate` on a bare
    // `C` -> `C<String>` when the receiver `c` is `C<String>`). Scoped to a delegate accessor's receiver; the same
    // scoped definition check as the call rewrite (only the receiver's own instantiation, never a foreign one).
    static void InstantiateOwnerFromRecv(BirFieldGet field, IReadOnlyDictionary<string,TypeNode> scope)
    {
        if (field.OwnerType.OrDefault() is not TypeNode.Fqn owner || owner.Args is { Length: > 0 }
            || !field.Recv.HasValue) return;
        if (BirGraphStaticType.Surface(field.Recv.Value, scope) is not TypeNode.Fqn { Args: { Length: > 0 } } inst) return;
        if ((inst with { Args = owner.Args }) != owner) return;
        field.OwnerType = BirGraphValue.CopyType(inst);
    }
}
