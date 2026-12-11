using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DefaultArgSplice
{
    internal static void SourcePreparationSelfTest()
    {
        // The two independently compiled modules both allocated the same local slot.
        const string slot = "dotkt$local0";
        var callerSlot = new BirLocal { Name = slot, Sty = new TypeNode.Fqn("Counter") };
        var payload = new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = slot, Type = callerSlot.Sty,
                Init = OptionalField<IBirExpression>.Of(new BirDefaultParameter { Idx = 0 }) } },
            Result = OptionalField<IBirExpression>.Of(new BirLocal { Name = slot, Sty = callerSlot.Sty }),
        };
        string SplicedSlot()
        {
            var copy = (BirValueBlock)SpliceOne(payload, null, null, null, new[] { callerSlot }, new(),
                new BirFileDeclaration { FileClass = "Caller" }, "Caller", null, null, "bump", 1);
            var local = (BirVariable)copy.Stmts.Value.Single();
            if (((BirLocal)local.Init.Value).Name.Value != slot || local.Name.Value == slot
                || ((BirLocal)copy.Result.Value).Name.Value != local.Name.Value)
                throw new InvalidOperationException("Spliced default conflated caller and payload local bindings");
            return local.Name.Value;
        }
        if (SplicedSlot() == SplicedSlot() || ((BirVariable)payload.Stmts.Value[0]).Name.Value != slot)
            throw new InvalidOperationException("Repeated default splices shared storage or mutated the producer");

        // Each evaluation site realizes the cells its default carries: a fresh
        // local cell type, selected by every carried operand, and nothing in the producer.
        var producerCell = new TypeNode.Fqn("dotkt$Producer$Ref$0");
        var cellCarrier = new BirDefaultCarrier {
            Expr = new BirValueBlock {
                Stmts = new IBirStatement[] { new BirVariable { Name = "count", Type = producerCell,
                    Init = new BirNew { Type = producerCell, ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.Int") },
                        Args = new IBirExpression[] { new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(40) } } } } },
                Result = new BirFieldGet { OwnerType = producerCell, Recv = new BirLocal { Name = "count" }, Name = "v", SourceFieldId = "producer-0" },
            },
            Lifted = Array.Empty<BirFunctionDeclaration>(),
            RefTypes = new[] { new BirRefTypeDeclaration { Name = producerCell.Name, Elem = new TypeNode.Fqn("kotlin.Int"),
                TypeParams = Array.Empty<BirTypeParameter>(), SourceFieldId = "producer-0" } },
        };
        var consumer = new BirFileDeclaration { FileClass = "Consumer" };
        (BirValueBlock Block, BirRefTypeDeclaration Cell) Realized()
        {
            var block = (BirValueBlock)MaterializeDefault(cellCarrier, new(), consumer);
            return (block, consumer.RefTypes.Value[^1]);
        }
        var (first, firstCell) = Realized();
        var (second, secondCell) = Realized();
        static bool Bound(BirValueBlock block, BirRefTypeDeclaration cell) =>
            block.Stmts.Value[0] is BirVariable { Type.Value: TypeNode.Fqn variableType, Init.Value: BirNew { Type.Value: TypeNode.Fqn allocated } }
            && variableType.Name == cell.Name.Value && allocated.Name == cell.Name.Value
            && block.Result.Value is BirFieldGet { OwnerType.Value: TypeNode.Fqn owner } read
            && owner.Name == cell.Name.Value && ReferenceEquals(read.LocalFieldDefinition, cell.LocalFieldDefinition)
            && read.SourceFieldId.Value == cell.SourceFieldId.Value;
        if (consumer.RefTypes.Value.Length != 2 || firstCell.Name.Value == secondCell.Name.Value
            || firstCell.Name.Value == producerCell.Name || firstCell.SourceFieldId.Value == secondCell.SourceFieldId.Value
            || !Bound(first, firstCell) || !Bound(second, secondCell)
            || cellCarrier.RefTypes.Value[0].Name.Value != producerCell.Name)
            throw new InvalidOperationException("A default's carried cells were not realized once per evaluation site");

        var variable = new TypeNode.Tv("method", 0);
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var function = new TypeNode.Fn(false, variable, Array.Empty<TypeNode>());
        var suspendFunction = new TypeNode.Fn(true, variable, Array.Empty<TypeNode>());
        var sourceClosure = new BirNewClosure {
            ClosureType = new TypeNode.Fqn("DefaultClosure", new TypeNode[] { variable }), Method = "invoke", FuncType = function,
            TypeArgs = new TypeNode[] { variable }, Captures = new IBirExpression[] { new BirDefaultParameter { Idx = 0 } },
            SynthClass = new BirClosureDefinition {
                Name = "DefaultClosure", SemanticOwner = "Producer", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
                Fields = new[] { new BirCaptureDescriptor { Name = "value", Type = variable } }, Params = Array.Empty<BirLambdaParameter>(), Ret = variable,
                Body = new IBirStatement[] { new BirReturn { Value = new BirFieldGet {
                    OwnerType = new TypeNode.Fqn("DefaultClosure", new TypeNode[] { variable }), Recv = new BirThis(), Name = "value", Sty = variable,
                } } },
            },
        };
        var sourceSuspend = new BirNewSuspendLambda {
            Arity = 0, TypeParams = new[] { new BirTypeParameter { Name = "T" } }, TypeArgs = new TypeNode[] { variable },
            Captures = new[] { new BirCaptureDescriptor { Name = "value", Type = variable } },
            CapValues = new IBirExpression[] { new BirDefaultParameter { Idx = 0 } }, Params = Array.Empty<BirLambdaParameter>(),
            SuspendRet = variable, FuncType = suspendFunction,
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Name = "value", Sty = variable } } },
        };
        var declaration = new BirFunctionDeclaration {
            Name = "defaults", DeclarationId = "defaults", Static = true, Mods = new BirModifiers { Inline = true },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ret = unit, Body = Array.Empty<IBirStatement>(),
            Params = new[] {
                new BirParameter { Name = "value", Type = variable },
                new BirParameter { Name = "action", Type = function, Attrs = new[] { DefaultBirCarrier.Create(1, sourceClosure) } },
                new BirParameter { Name = "suspendAction", Type = suspendFunction, Attrs = new[] { DefaultBirCarrier.Create(2, sourceSuspend) } },
            },
        };
        var call = new BirCallInline {
            Owner = new TypeNode.Fqn("FrameDefaults"), Callee = new TypeNode.Fqn("FrameDefaults.defaults"), DeclarationId = "defaults",
            Pc = 3, Ga = 1, TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 1) }, SemanticOwner = "FrameDefaults", RetType = unit,
            Args = new IBirExpression[] { new BirLocal { Name = "value", Sty = new TypeNode.Tv("method", 1) }, null, null },
        };
        var caller = new BirFunctionDeclaration {
            Name = "use", DeclarationId = "use", Static = true, TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } },
            Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 1) } }, Ret = unit,
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } },
        };
        var file = new BirFileDeclaration { FileClass = "FrameDefaults", Methods = new[] { declaration, caller }, Types = Array.Empty<IBirTypeDeclaration>() };
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var policy = GenericRepresentationPolicy.CreateSource(new[] { file }, new Dictionary<string, string>(), refs);
        var materializedSources = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var restore = PrepareInlineDefaults(new[] { file }, refs, source => {
            if (!materializedSources.Add(source))
                throw new InvalidOperationException("Materialized default source was admitted twice");
            return source;
        });
        var preparedClosure = (BirNewClosure)call.PreparedDefaults.Value[1];
        var preparedSuspend = (BirNewSuspendLambda)call.PreparedDefaults.Value[2];
        if (materializedSources.Count != 2 || !materializedSources.Contains(preparedClosure)
            || !materializedSources.Contains(preparedSuspend) || materializedSources.Contains(sourceClosure)
            || materializedSources.Contains(sourceSuspend))
            throw new InvalidOperationException("Default admission did not report the actual independently materialized source occurrences");
        var stagedClosure = file.Types.Value.OfType<BirClassDefinition>().Single(type => type.Name.Value == ((TypeNode.Fqn)preparedClosure.ClosureType.Value).Name);
        var stagedSuspend = file.Methods.Value.Single(method => method.DeclarationId.OrDefault() == preparedSuspend.DeclarationId.Value);
        if (call.Args.Value[1] != null || call.Args.Value[2] != null || call.PreparedDefaults.Value[0] != null
            || preparedClosure.SynthClass.IsPresent || preparedSuspend.Body.IsPresent
            || !stagedClosure.Methods.Value.Single()._preparedDelegateReturnArgument.OrDefault())
            throw new InvalidOperationException("Default preparation consumed omission slots or failed to expose independent declaration frames");
        NullableRepresentationMaterialization.Apply(new[] { file }, _ => false, refs, policy: policy);
        var expectedClosureReturn = stagedClosure.Methods.Value.Single().Ret.Value;
        var expectedSuspendReturn = stagedSuspend.Ret.Value;
        var keepMethod = new BirFunctionDeclaration { Name = "keep", Params = Array.Empty<BirParameter>(), Ret = unit, Body = Array.Empty<IBirStatement>() };
        var keepType = new BirClassDefinition { Name = "Keep", Kind = "class" };
        file.Methods = file.Methods.Value.Append(keepMethod).ToArray();
        file.Types = file.Types.Value.Append(keepType).ToArray();
        restore();
        if (!file.Methods.Value.Contains(caller, ReferenceEqualityComparer.Instance)
            || !file.Methods.Value.Contains(keepMethod, ReferenceEqualityComparer.Instance)
            || file.Methods.Value.Contains(stagedSuspend, ReferenceEqualityComparer.Instance)
            || file.Types.Value.Length != 1 || !ReferenceEquals(file.Types.Value[0], keepType)
            || preparedClosure.SynthClass.Value.Ret.Value != expectedClosureReturn
            || !preparedClosure.SynthClass.Value._syntheticFrameBound.OrDefault()
            || preparedSuspend.SuspendRet.Value != expectedSuspendReturn || preparedSuspend.DeclarationId.IsPresent
            || preparedSuspend.TypeFrame.Value != "dense" || preparedSuspend._suspendDeclarationTypeArgs.Value.Length != preparedSuspend.TypeParams.Value.Length
            || preparedClosure.Captures.Value[0] is not BirDefaultParameter || preparedSuspend.CapValues.Value[0] is not BirDefaultParameter
            || call.Args.Value[1] != null || call.Args.Value[2] != null
            || sourceClosure.SynthClass.Value.Name.Value != "DefaultClosure" || !sourceSuspend.Body.HasValue)
            throw new InvalidOperationException("Default frame restore lost current transformed facts, deferred tokens, source independence or live collection identity");
        Console.WriteLine("[source default frame preparation] self-test OK (null slots, independent payloads, staged frames, current-fact restore, retained declarations)");
    }
}
