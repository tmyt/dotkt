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
        // The two independently compiled modules can use the same display name.
        const string slot = "counter";
        var callerSlot = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("Counter") };
        var payloadSlot = new BirVariable { Name = slot, Type = callerSlot.Sty, Init = new BirDefaultParameter { Idx = 0 } };
        var payload = new BirValueBlock {
            Stmts = new IBirStatement[] { payloadSlot },
            Result = new BirLocal { Binding = payloadSlot.Binding, Sty = callerSlot.Sty },
        };
        var instances = new Instances();
        BirLocalBinding SplicedSlot()
        {
            var copy = (BirValueBlock)SpliceOne(instances, payload, null, null, null, new[] { callerSlot }, new(), "Caller",
                "Caller", null, null, "bump", 1);
            var local = (BirVariable)copy.Stmts.Value.Single();
            if (((BirLocal)local.Init.Value).Binding.Value != callerSlot.Binding.Value || local.Name.Value != slot
                || local.Binding.Value == payloadSlot.Binding.Value || local.Binding.Value == callerSlot.Binding.Value
                || ((BirLocal)copy.Result.Value).Binding.Value != local.Binding.Value)
                throw new InvalidOperationException("Spliced default conflated caller and payload local bindings");
            return local.Binding.Value;
        }
        if (SplicedSlot() == SplicedSlot() || ((BirLocal)payload.Result.Value).Binding.Value != payloadSlot.Binding.Value)
            throw new InvalidOperationException("Repeated default splices shared storage or mutated the producer");

        var owned = new TypeNode.Fqn("DefaultClosure");
        var nativeNamesake = owned with { Assembly = "NativeProducer" };
        var kotlinNamesake = owned with { KotlinAssembly = "KotlinProducer" };
        var captures = new[] { nativeNamesake, kotlinNamesake };
        var scopedClosure = new BirNewClosure { ClosureType = owned, SynthClass = new BirClosureDefinition {
            Name = owned.Name, SemanticOwner = "Producer",
            Fields = captures.Select((type, index) => new BirCaptureDescriptor { Name = "capture" + index, Type = type }).ToArray(),
        } };
        var detached = (BirNewClosure)SpliceOne(instances, scopedClosure, null, null, null, [], new(), "Caller",
            "Caller", null, null, "scoped", 0);
        if (detached.ClosureType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } fresh
            || fresh.Name == owned.Name || fresh.Name != detached.SynthClass.Value.Name.Value
            || detached.SynthClass.Value.SemanticOwner.Value != "Caller"
            || !detached.SynthClass.Value.Fields.Value.Select(field => field.Type.Value).SequenceEqual(captures)
            || scopedClosure.SynthClass.Value.Name.Value != owned.Name)
            throw new InvalidOperationException("Spliced default relocation renamed a foreign namesake or lost its owned declaration");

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
        var suspendCapture = new BirCaptureDescriptor { Binding = new BirLocalBinding(), Name = "value", Type = variable };
        var sourceSuspend = new BirNewSuspendLambda {
            Arity = 0, TypeParams = new[] { new BirTypeParameter { Name = "T" } }, TypeArgs = new TypeNode[] { variable },
            Captures = new[] { suspendCapture },
            CapValues = new IBirExpression[] { new BirDefaultParameter { Idx = 0 } }, Params = Array.Empty<BirLambdaParameter>(),
            SuspendRet = variable, FuncType = suspendFunction,
            Body = new IBirStatement[] { new BirReturn { Value = new BirLocal { Binding = suspendCapture.Binding, Sty = variable } } },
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
        var callerValue = new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 1) };
        var call = new BirCallInline {
            Owner = new TypeNode.Fqn("FrameDefaults"), Callee = "FrameDefaults.defaults", DeclarationId = "defaults",
            Pc = 3, Ga = 1, TypeArgs = new TypeNode[] { new TypeNode.Tv("method", 1) }, SemanticOwner = "FrameDefaults", RetType = unit,
            Args = new IBirExpression[] { new BirLocal { Binding = callerValue.Binding, Sty = callerValue.Type }, null, null },
        };
        var caller = new BirFunctionDeclaration {
            Name = "use", DeclarationId = "use", Static = true, TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } },
            Params = new[] { callerValue }, Ret = unit,
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } },
        };
        var file = new BirFileDeclaration { FileClass = "FrameDefaults", Methods = new[] { declaration, caller }, Types = Array.Empty<IBirTypeDeclaration>() };
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var policy = GenericRepresentationPolicy.CreateSource(new[] { file }, new Dictionary<string, string>(), refs);
        var materializedSources = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var restore = PrepareInlineDefaults(new[] { file }, refs, (_, source) => {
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
            || ((BirLocal)((BirReturn)preparedSuspend.Body.Value[0]).Value.Value).Binding.Value != preparedSuspend.Captures.Value[0].Binding.Value
            || preparedSuspend.Captures.Value[0].Binding.Value == suspendCapture.Binding.Value
            || preparedSuspend.TypeFrame.Value != "dense" || preparedSuspend._suspendDeclarationTypeArgs.Value.Length != preparedSuspend.TypeParams.Value.Length
            || preparedClosure.Captures.Value[0] is not BirDefaultParameter || preparedSuspend.CapValues.Value[0] is not BirDefaultParameter
            || call.Args.Value[1] != null || call.Args.Value[2] != null
            || sourceClosure.SynthClass.Value.Name.Value != "DefaultClosure" || !sourceSuspend.Body.HasValue)
            throw new InvalidOperationException("Default frame restore lost current transformed facts, deferred tokens, source independence or live collection identity");
        Console.WriteLine("[source default frame preparation] self-test OK (null slots, independent payloads, staged frames, current-fact restore, retained declarations)");
    }
}
