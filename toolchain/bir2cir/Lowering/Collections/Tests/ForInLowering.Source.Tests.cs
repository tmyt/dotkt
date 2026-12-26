using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ForInLowering
{
    internal static void SelfTestTypedRangePrefix()
    {
        // Each test identity names one stdlib facade declaration; only `downTo` itself is the descending factory.
        bool SelectsStdlibRanges(string id, string owner, string name, int parameters, bool isStatic) =>
            owner == RangesFacade && parameters == 2 && isStatic
            && (id, name) is ("stdlib-range-overload", "downTo") or ("stdlib-range-step", "step");
        TypeNode.Fqn SelectsStdlibType(TypeNode.Fqn type) => type.DeclarationAssembly is null or "DotKt.Private.Stdlib"
            ? type with { KotlinAssembly = "DotKt.Private.Stdlib" } : null;
        TypeNode.Fqn SelectedProgression() => new(IntProgressionFqn) { KotlinAssembly = "DotKt.Private.Stdlib" };
        BirVariable Iterator(IBirExpression receiver) => new() {
            Name = "cursor", Init = new BirCallInstance {
                Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Source"), "selected-iterator"),
                Method = "iterator", Recv = OptionalField<IBirExpression>.Of(receiver), Args = Array.Empty<IBirExpression>(),
            },
        };
        BirForIn Loop(string type) => new() {
            SrcType = new TypeNode.Fqn(type), Iterator = Iterator(Input()), Var = "item",
            Elem = new TypeNode.Fqn("kotlin.Int"), Body = Array.Empty<IBirStatement>(),
            HasNext = Input(), Next = Input(),
        };
        bool UsesProtocol(IBirStatement lowered, BirForIn original) =>
            lowered is BirBlock { Body.Value: [BirVariable cursor, BirWhile loop] }
            && ReferenceEquals(cursor, original.Iterator.Value)
            && ReferenceEquals(loop.Cond.Value, original.HasNext.Value)
            && ReferenceEquals(((BirVariable)loop.Body.Value[0]).Init.Value, original.Next.Value);
        var range = Loop("kotlin.ranges.IntRange");
        var progression = Loop("kotlin.ranges.IntProgression");
        var sequence = Loop("kotlin.sequences.Sequence");
        var concrete = Loop("ConcreteSequence");
        var user = Loop("UserIterable");
        var file = File(range, progression, sequence, concrete, user);
        var method = file.Methods.Value[0];
        var originalBody = method.Body.Value;
        if (!ReferenceEquals(Apply(file, true, SelectsStdlibRanges, SelectsStdlibType), file)
            || !ReferenceEquals(file.Methods.Value[0], method) || !ReferenceEquals(method.Body.Value, originalBody)
            || method.Body.Value[0] is not BirForRange { RangeType.Value: TypeNode.Fqn { Name: "kotlin.ranges.IntRange" } }
            || method.Body.Value[1] is not BirForRange
            || !UsesProtocol(method.Body.Value[2], sequence)
            || !UsesProtocol(method.Body.Value[3], concrete)
            || !UsesProtocol(method.Body.Value[4], user))
            throw new InvalidOperationException("forIn rewrote an iterator without a selected native protocol or changed declaration ownership");
        var appConcrete = Loop("ConcreteSequence");
        var appFile = File(appConcrete);
        Apply(appFile, false, SelectsStdlibRanges, SelectsStdlibType);
        if (!UsesProtocol(appFile.Methods.Value[0].Body.Value[0], appConcrete))
            throw new InvalidOperationException("App forIn unexpectedly used the stdlib-only subtype fast path");

        // The retained stdlib form selects the real getter declarations even
        // if unrelated methods use those physical spellings.
        BirFunctionDeclaration Getter(string role, string name) => new() {
            Name = name, PropertyName = role, PropertyAccessor = "get", Params = Array.Empty<BirParameter>(),
            Ret = new TypeNode.Fqn("System.Int32"), Static = false,
        };
        var first = Getter("first", "renamedFirst");
        var last = Getter("last", "renamedLast");
        var step = Getter("step", "renamedStep");
        var decoyGetter = new BirFunctionDeclaration { Name = "get_first", Params = Array.Empty<BirParameter>(), Ret = first.Ret };
        file.Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = IntProgressionFqn,
            Methods = new[] { decoyGetter, step, last, first } } };
        var selected = RangeForLowering.SelectLocalAccessors(new[] { file });
        ReferenceMetadataIndex.RuntimeInstanceSlot SelectGetter(string role) => new(SelectedProgression(), "range-" + role, role, true);
        RangeForLowering.Apply(file, SelectGetter, () => selected);
        RuntimeMethodDefinitions.BindLocalSlots(new[] { file });
        var stdlibRange = (BirForRange)method.Body.Value[0];
        if (stdlibRange.RangeType.IsPresent || stdlibRange.AccessOwner.Value is not TypeNode.Fqn { Name: "kotlin.ranges.IntProgression" }
            || !stdlibRange.FirstSlot.HasValue || stdlibRange.FirstSlot.Value != first.LocalMethodDefinitionSlot.Value
            || !stdlibRange.LastSlot.HasValue || stdlibRange.LastSlot.Value != last.LocalMethodDefinitionSlot.Value
            || !stdlibRange.StepSlot.HasValue || stdlibRange.StepSlot.Value != step.LocalMethodDefinitionSlot.Value
            || decoyGetter.LocalMethodDefinitionSlot.IsPresent || !stdlibRange.Label.IsNull)
            throw new InvalidOperationException("Stdlib range realization lost accessor roles or field presence");
        var source = new BirCallStatic {
            Target = BirStaticTarget.Lowered(OptionalField<TypeNode>.Null),
            Method = "makeRange", Args = Array.Empty<IBirExpression>() };
        var appRange = Loop("kotlin.ranges.IntRange");
        appRange.Iterator = Iterator(source);
        appRange.Label = "loop";
        var appRangeFile = File(appRange);
        Apply(appRangeFile, false, SelectsStdlibRanges, SelectsStdlibType);
        RangeForLowering.Apply(appRangeFile, SelectGetter);
        var block = (BirBlock)appRangeFile.Methods.Value[0].Body.Value[0];
        var captured = (BirVariable)block.Body.Value[0];
        var counted = (BirFor)block.Body.Value[1];
        if (!ReferenceEquals(captured.Init.Value, source)
            || captured.Type.Value is not TypeNode.Fqn { Name: "kotlin.ranges.IntRange", KotlinAssembly: "DotKt.Private.Stdlib" }
            || counted.Label.Value != "loop" || counted.Cmp.Value != "<=" || counted.Step.Value != 1
            || counted.From.Value is not BirCallInstance { Prop.Value: "get", Method.Value: "first", DeclarationId.Value: "range-first", Recv.Value: BirLocal from }
            || counted.To.Value is not BirCallInstance { Prop.Value: "get", Method.Value: "last", DeclarationId.Value: "range-last", Recv.Value: BirLocal to }
            || ((BirCallInstance)counted.From.Value).OwnerType.Value != SelectedProgression()
            || ((BirCallInstance)counted.To.Value).OwnerType.Value != SelectedProgression()
            || from.Binding.Value != captured.Binding.Value || to.Binding.Value != captured.Binding.Value)
            throw new InvalidOperationException("App range did not capture its source exactly once for the two accessors");

        // Nested rewritten loops keep distinct source bindings.
        BirForIn DownTo(string variable, string declaration = "stdlib-range-overload") => new() {
            SrcType = new TypeNode.Fqn("kotlin.ranges.IntProgression"), Var = variable,
            Iterator = Iterator(new BirCallStatic {
                Target = BirStaticTarget.Kotlin(declaration, owner: OptionalField<TypeNode>.Null),
                Method = "downTo",
                Sig = new TypeNode[] { new TypeNode.Fqn("kotlin.Int"), new TypeNode.Fqn("kotlin.Int") },
                Args = new IBirExpression[] { Input(), Input() } }),
            HasNext = Input(), Next = Input(), Body = Array.Empty<IBirStatement>(),
        };
        var outer = DownTo("item");
        var inner = DownTo("item");
        outer.Body = new IBirStatement[] { inner };
        var descendingFile = File(outer);
        Apply(descendingFile, false, SelectsStdlibRanges, SelectsStdlibType);
        var outerBlock = (BirBlock)descendingFile.Methods.Value[0].Body.Value[0];
        var outerFor = (BirFor)outerBlock.Body.Value[2];
        var innerBlock = (BirBlock)outerFor.Body.Value[0];
        var innerFor = (BirFor)innerBlock.Body.Value[2];
        if (((BirLocal)outerFor.From.Value).Binding.Value != ((BirVariable)outerBlock.Body.Value[0]).Binding.Value
            || ((BirLocal)innerFor.From.Value).Binding.Value != ((BirVariable)innerBlock.Body.Value[0]).Binding.Value
            || ((BirLocal)innerFor.From.Value).Binding.Value == ((BirLocal)outerFor.From.Value).Binding.Value
            || outerFor.Binding.Value != outer.Binding.Value || innerFor.Binding.Value != inner.Binding.Value
            || outerFor.Cmp.Value != ">=" || outerFor.Step.Value != -1)
            throw new InvalidOperationException("Descending loop order or selected counter/endpoint bindings changed");
        var shadowed = DownTo("shadowed", "external-range-overload");
        var shadowedFile = File(shadowed);
        Apply(shadowedFile, false, SelectsStdlibRanges, SelectsStdlibType);
        if (!UsesProtocol(shadowedFile.Methods.Value[0].Body.Value[0], shadowed))
            throw new InvalidOperationException("A same-named external progression factory lost its authored iterator path");

        var otherFacadeMember = DownTo("other", "stdlib-range-step");
        var otherFacadeFile = File(otherFacadeMember);
        Apply(otherFacadeFile, false, SelectsStdlibRanges, SelectsStdlibType);
        if (!UsesProtocol(otherFacadeFile.Methods.Value[0].Body.Value[0], otherFacadeMember))
            throw new InvalidOperationException("A different selected ranges-facade member spelled downTo became a descending loop");

        var namesake = Loop(IntRangeFqn);
        namesake.SrcType = new TypeNode.Fqn(IntRangeFqn) { Assembly = "Namesake" };
        var namesakeFile = File(namesake);
        Apply(namesakeFile, false, SelectsStdlibRanges, SelectsStdlibType);
        if (!UsesProtocol(namesakeFile.Methods.Value[0].Body.Value[0], namesake))
            throw new InvalidOperationException("A scoped range namesake lost its authored iterator path");

        MembershipAndConstruction();
        Console.WriteLine("[typed range prefix] self-test OK (source classification, ordering, slots, width, and ownership)");
    }

    static void MembershipAndConstruction()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var longType = new TypeNode.Fqn("kotlin.Long");
        bool SelectsMember(string id, string owner, string name, int parameters, bool isStatic) =>
            id == "stdlib-member:" + owner + "." + name + "/" + parameters + (isStatic ? "s" : "");
        bool SelectsType(TypeNode.Fqn owner) => owner.DeclarationAssembly is null or "DotKt.Private.Stdlib";
        BirPrimitiveOperation Bounds(string method, TypeNode primitive, IBirExpression lo, IBirExpression hi) => new() {
            OwnerType = primitive, Op = method, Sig = new[] { primitive },
            Recv = OptionalField<IBirExpression>.Of(lo), Args = new[] { hi },
        };
        BirCallInstance Membership(IBirExpression range, IBirExpression subject, TypeNode primitive, string rangeName) => new() {
            Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn(rangeName), "stdlib-member:" + rangeName + ".contains/1"), Method = "contains", Sig = new[] { primitive },
            Recv = OptionalField<IBirExpression>.Of(range), Args = new[] { subject },
        };
        var lo = new BirCallStatic { Method = "lo", Target = BirStaticTarget.Lowered(OptionalField<TypeNode>.Null),
        Args = Array.Empty<IBirExpression>() };
        var hi = new BirCallStatic { Method = "hi", Target = BirStaticTarget.Lowered(OptionalField<TypeNode>.Null),
        Args = Array.Empty<IBirExpression>() };
        var subject = new BirCallStatic { Method = "subject", Target = BirStaticTarget.Lowered(OptionalField<TypeNode>.Null),
        Args = Array.Empty<IBirExpression>() };
        var contains = Membership(Bounds("rangeUntil", longType, lo, hi), subject, longType, "kotlin.ranges.LongRange");
        var statement = new BirExpressionStatement { Expr = contains };
        var file = File(statement);
        RangeMembershipLowering.Apply(file, SelectsMember, SelectsType);
        var block = (BirValueBlock)statement.Expr.Value;
        var variables = block.Stmts.Value.Cast<BirVariable>().ToArray();
        if (variables.Length != 3 || !ReferenceEquals(variables[0].Init.Value, lo)
            || !ReferenceEquals(variables[1].Init.Value, hi) || !ReferenceEquals(variables[2].Init.Value, subject)
            || variables.Any(variable => variable.Type.Value is not TypeNode.Fqn { Name: "kotlin.Long" })
            || block.Result.Value is not BirConditional { Then.Value: BirBinaryOperation { Op.Value: "<", Lhs.Value: BirLocal thenSubject } }
            || thenSubject.Binding.Value != variables[2].Binding.Value)
            throw new InvalidOperationException("Membership failed lo/hi/subject evaluation order or declared Long slot widths");
        var literal = new BirExpressionStatement { Expr = Membership(Bounds("rangeTo", integer, Integer(1), Integer(3)),
            Integer(2), integer, "kotlin.ranges.IntRange") };
        RangeMembershipLowering.Apply(File(literal), SelectsMember, SelectsType);
        if (literal.Expr.Value is not BirConditional { Then.Value: BirBinaryOperation { Op.Value: "<=" } })
            throw new InvalidOperationException("Stable range operands unnecessarily changed their fast-path form");
        var declaredBounds = new BirCallInstance { Target = BirInstanceTarget.Lowered(integer), Method = "rangeTo", Sig = new[] { integer },
            Recv = Integer(1), Args = new IBirExpression[] { Integer(3) } };
        var declaredMembership = Membership(declaredBounds, Integer(2), integer, IntRangeFqn);
        var declaredStatement = new BirExpressionStatement { Expr = declaredMembership };
        declaredBounds.Target = declaredBounds.Target.WithDeclarationId("different-selected-declaration");
        RangeMembershipLowering.Apply(File(declaredStatement), SelectsMember, SelectsType);
        if (!ReferenceEquals(declaredStatement.Expr.Value, declaredMembership))
            throw new InvalidOperationException("A different selected primitive rangeTo was treated as a stdlib member");
        declaredBounds.Target = declaredBounds.Target.WithDeclarationId("stdlib-member:kotlin.Int.rangeTo/1");
        RangeMembershipLowering.Apply(File(declaredStatement), SelectsMember, SelectsType);
        if (declaredStatement.Expr.Value is not BirConditional { Then.Value: BirBinaryOperation { Op.Value: "<=" } })
            throw new InvalidOperationException("A rangeTo with its stdlib source declaration ID did not expand");
        var until = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("not-stdlib", owner: OptionalField<TypeNode>.Null),
            Method = "until",
            Sig = new TypeNode[] { integer, integer }, Args = new IBirExpression[] { Integer(1), Integer(3) } };
        var shadowedContains = Membership(until, Integer(2), integer, "kotlin.ranges.IntRange");
        var shadowedStatement = new BirExpressionStatement { Expr = shadowedContains };
        RangeMembershipLowering.Apply(File(shadowedStatement), SelectsMember, SelectsType);
        if (!ReferenceEquals(shadowedStatement.Expr.Value, shadowedContains))
            throw new InvalidOperationException("A different selected until was treated as a range intrinsic");
        until.Target = until.Target.WithDeclarationId("stdlib-member:" + RangesFacade + ".until/2s");
        var selectedUntil = new BirExpressionStatement { Expr = shadowedContains };
        RangeMembershipLowering.Apply(File(selectedUntil), SelectsMember, SelectsType);
        if (selectedUntil.Expr.Value is not BirConditional { Then.Value: BirBinaryOperation { Op.Value: "<" } })
            throw new InvalidOperationException("A selected stdlib until was not expanded as a half-open interval");
        var foreignRange = Membership(until, Integer(2), integer, IntRangeFqn);
        foreignRange.Target = foreignRange.Target.WithOwnerType(new TypeNode.Fqn(IntRangeFqn) { Assembly = "Namesake" });
        var foreignRangeStatement = new BirExpressionStatement { Expr = foreignRange };
        var foreignPrimitive = Bounds("rangeTo", integer with { Assembly = "Namesake" }, Integer(1), Integer(3));
        var foreignBounds = Membership(foreignPrimitive, Integer(2), integer, IntRangeFqn);
        var foreignBoundsStatement = new BirExpressionStatement { Expr = foreignBounds };
        RangeMembershipLowering.Apply(File(foreignRangeStatement, foreignBoundsStatement), SelectsMember, SelectsType);
        if (!ReferenceEquals(foreignRangeStatement.Expr.Value, foreignRange)
            || !ReferenceEquals(foreignBoundsStatement.Expr.Value, foreignBounds))
            throw new InvalidOperationException("A foreign classifier with an intrinsic spelling enabled membership lowering");
        var namedLikeContains = Membership(until, Integer(2), integer, IntRangeFqn);
        namedLikeContains.Target = namedLikeContains.Target.WithDeclarationId("not-stdlib");
        var unresolvedMembership = new BirExpressionStatement { Expr = namedLikeContains };
        RangeMembershipLowering.Apply(File(unresolvedMembership), SelectsMember, SelectsType);
        if (!ReferenceEquals(unresolvedMembership.Expr.Value, namedLikeContains))
            throw new InvalidOperationException("A different selected contains was treated as a range intrinsic");

        var otherMember = Membership(Bounds("rangeTo", integer, Integer(1), Integer(3)), Integer(2), integer, IntRangeFqn);
        otherMember.Target = otherMember.Target.WithDeclarationId("stdlib-member:" + IntRangeFqn + ".containsAll/1");
        var otherStatement = new BirExpressionStatement { Expr = otherMember };
        RangeMembershipLowering.Apply(File(otherStatement), SelectsMember, SelectsType);
        if (!ReferenceEquals(otherStatement.Expr.Value, otherMember))
            throw new InvalidOperationException("A different selected range member spelled like contains was expanded");
        var mixed = new BirPrimitiveOperation { OwnerType = integer, Op = "rangeTo", Sig = new[] { longType },
            Recv = OptionalField<IBirExpression>.Of(lo), Args = new[] { hi } };
        var mixedStatement = new BirExpressionStatement { Expr = mixed };
        RangeConstructionLowering.Apply(File(mixedStatement),
            name => (new TypeNode.Fqn(name) { KotlinAssembly = "DotKt.Private.Stdlib" }, "selected-range-ctor"));
        if (mixedStatement.Expr.Value is not BirNew { Type.Value: TypeNode.Fqn { Name: "kotlin.ranges.LongRange" },
                Args.Value: [BirConvert { To.Value: TypeNode.Fqn { Name: "kotlin.Long" }, E.Value: var widened }, var longEnd] }
            || !ReferenceEquals(widened, lo) || !ReferenceEquals(longEnd, hi))
            throw new InvalidOperationException("Int.rangeTo(Long) did not build the LongRange its selected overload returns");

        var construction = new BirExpressionStatement { Expr = Bounds("rangeUntil", longType, lo, hi) };
        var user = Bounds("rangeTo", new TypeNode.Fqn("UserRange"), Integer(0), Integer(1));
        var userStatement = new BirExpressionStatement { Expr = user };
        var decoy = Bounds("rangeTo", new TypeNode.Fqn("kotlin.Long") { Assembly = "Foreign" }, lo, hi);
        var decoyStatement = new BirExpressionStatement { Expr = decoy };
        RangeConstructionLowering.Apply(File(construction, userStatement, decoyStatement),
            name => (new TypeNode.Fqn(name) { KotlinAssembly = "DotKt.Private.Stdlib" }, "selected-range-ctor"));
        if (construction.Expr.Value is not BirCallStatic { Args.Value: [var start, var end],
                RuntimeStaticSlot: { Owner.Name: RangesFacade, Name: "until",
                    Parameters: [TypeNode.Fqn { Name: "System.Int64" }, TypeNode.Fqn { Name: "System.Int64" }],
                    Return: TypeNode.Fqn { Name: "kotlin.ranges.LongRange", ProducerRelative: true } } } created
            || !ReferenceEquals(start, lo) || !ReferenceEquals(end, hi)
            || created.Sig.Value.Any(type => type is not TypeNode.Fqn { Name: "kotlin.Long" })
            || !ReferenceEquals(userStatement.Expr.Value, user) || !ReferenceEquals(decoyStatement.Expr.Value, decoy))
            throw new InvalidOperationException("Range construction lost endpoint evaluation, width or user-operator identity");

        var currentRange = new BirClassDefinition {
            Name = "kotlin.ranges.LongRange",
            Ctors = new[] {
                new BirConstructor { DeclarationId = "not-primary", Primary = false },
                new BirConstructor { DeclarationId = "range-primary", Primary = true },
            },
        };
        var localConstruction = new BirExpressionStatement { Expr = Bounds("rangeTo", longType, lo, hi) };
        RangeConstructionLowering.Apply(File(localConstruction), RangeConstructionLowering.SelectConstructors(
            [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { currentRange } }], null, local: true));
        if (localConstruction.Expr.Value is not BirNew { ConstructorDeclarationId.Value: "range-primary" })
            throw new InvalidOperationException("Local range construction did not select the primary declaration");
    }

    static BirFileDeclaration File(params IBirStatement[] statements) => new() {
        FileClass = "RangePrefixProbe", Methods = new[] { new BirFunctionDeclaration {
            Name = "probe", Static = true, DeclarationId = "range-prefix-probe",
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("kotlin.Unit"), Body = statements,
        } },
    };
    static BirLocal Input() => new() { Binding = new BirLocalBinding() };
    static BirConstant Integer(long value) => new() {
        Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(value),
    };
}
