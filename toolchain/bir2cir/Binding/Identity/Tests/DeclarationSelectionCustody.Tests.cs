using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSelectionCustody
{
    internal static void SelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Declaration selection custody: " + message); }
        static string Rejection(Action check)
        {
            try { check(); }
            catch (InvalidOperationException error) { return error.Message; }
            return null;
        }
        {
            var localOwners = LocalOwners.Of(["LocalKt", "Local"]);
            var imported = new TypeNode.Fqn("Producer") { KotlinAssembly = "ProducerLibrary" };
            var clr = new TypeNode.Fqn("System.Version") { Assembly = "System.Runtime" };
            var integer = new TypeNode.Fqn("kotlin.Int");
            BirGraphValue Body(params IBirExpression[] expressions) => new BirFileDeclaration {
                FileClass = "LocalKt",
                Methods = new[] { new BirFunctionDeclaration { Name = "use",
                    Body = expressions.Select(expression => (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray() } },
            };
            string Input(params IBirExpression[] expressions) =>
                Rejection(() => Validate(Body(expressions), Boundary.Input, "input", localOwners));

            var invocation = new BirFunctionInvoke {
                InvokedType = new TypeNode.Fn(false, integer, []), Recv = new BirLocal { Name = "f" },
                Args = Array.Empty<IBirExpression>(),
            };
            var wrongArity = invocation with { Args = new IBirExpression[] { new BirLocal { Name = "arg" } } };
            Require(Input(invocation) == null && Input(invocation with { InvokedType = imported }) != null
                && Input(wrongArity) != null && Rejection(() => Validate(Body(wrongArity),
                    Boundary.Materialized, "payload", localOwners)) != null, "function operation type and operand count");

            // Every node kind that names another module's declaration needs its selection.
            var keyless = new IBirExpression[] {
                new BirCallStatic { Target = BirStaticTarget.Lowered(imported), Method = "f" },
                new BirCallInstance { Target = BirInstanceTarget.Lowered(imported), Method = "m", Recv = new BirLocal { Name = "r" } },
                new BirNew { Type = imported, ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() },
                new BirNewClr { Type = clr, ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() },
                new BirNewDelegate { CalleeOwner = imported, Method = "f" },
                new BirNewBoundDelegate { OwnerType = imported, Method = "m" },
                new BirPropertyGet { Type = clr, Name = "Major" },
                new BirPropertySet { Type = clr, Name = "Major" },
                new BirNativeStatic { Type = clr, Method = "Parse" },
                new BirClrStaticDelegate { ClrType = clr, Method = "Parse" },
                new BirStaticFieldGet { OwnerType = clr, Name = "Empty" },
            };
            foreach (var node in keyless)
                Require(Input(node)?.Contains("carries no selected declaration") == true,
                    $"keyless {((BirGraphNode)node).Tag} on another module's owner was accepted");

            var create = new BirNew { Type = imported, ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), ConstructorDeclarationId = "ctor" };
            var forward = new BirConstructor { Params = Array.Empty<BirParameter>(), BaseArgs = Array.Empty<IBirExpression>(),
                DelegationSig = Array.Empty<TypeNode>(), Body = Array.Empty<IBirStatement>(), DelegationDeclarationId = "ctor" };
            var attribute = new BirAttribute { Attr = imported, Args = Array.Empty<IBirAttributeValue>(),
                ArgTypes = Array.Empty<TypeNode>(), ConstructorDeclarationId = "ctor" };
            void CheckConstructor(BirGraphValue selected, BirGraphValue conflicting)
            {
                ValidateInput(selected, "input");
                Admit(selected, "payload");
                const string conflict = "conflicting constructor selections";
                Require(Rejection(() => ValidateInput(conflicting, "input"))?.Contains(conflict) == true
                    && Rejection(() => Admit(conflicting, "payload"))?.Contains(conflict) == true,
                    "constructor selection must not depend on which key the consumer reads first");
            }
            CheckConstructor(create, create with { ConstructorNativeKey = "other" });
            CheckConstructor(forward, forward with { DelegationNativeKey = "other" });
            CheckConstructor(attribute, attribute with { ConstructorNativeKey = "other" });
            var link = new BirMemberReference { Name = ".ctor" };
            CheckConstructor(create, create with { MemberRef = link });
            CheckConstructor(forward, forward with { BaseCtorRef = link });
            CheckConstructor(attribute, attribute with { MemberRef = link });
            var nativeCtor = new BirNewClr { Type = clr, ConstructorNativeKey = "selected" };
            CheckConstructor(nativeCtor, nativeCtor with { MemberRef = link });
            var generated = new BirClassDefinition { Name = "G", Generated = true, Ctors = new[] { forward } };
            var other = generated with { Ctors = new[] { forward with { DelegationDeclarationId = "other" } } };
            var left = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { generated } };
            var right = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { other } };
            Require(Rejection(() => CanonicalizeInputTypes([left, right])) != null
                && Rejection(() => CanonicalizeInputTypes([right, left])) != null, "conflicting generated definitions");

            BirClassDefinition ReadsBeforeBinding(string read) => generated with { Methods = new[] {
                new BirFunctionDeclaration { Name = "run", Params = new[] {
                    new BirParameter { Name = "p", Type = integer }, new BirParameter { Name = "q", Type = integer },
                }, Body = new IBirStatement[] {
                    new BirVariable { Name = "saved", Type = integer, Init = new BirLocal { Name = read } },
                    new BirVariable { Name = read, Type = integer },
                    new BirReturn { Value = new BirLocal { Name = "saved" } },
                } },
            } };
            Require(!Equivalent(ReadsBeforeBinding("p"), ReadsBeforeBinding("q")),
                "a later local erased a parameter read in a generated method");
            BirClassDefinition Scoped(string name, string read) => generated with { Methods = new[] {
                new BirFunctionDeclaration { Body = new IBirStatement[] {
                    new BirVariable { Name = name, Type = integer },
                    new BirExpressionStatement { Expr = new BirInlineLambda {
                        Params = new[] { new BirLambdaParameter { Name = "x", Type = integer } },
                        Captures = new[] { new BirInlineCapture { Name = "cap", Value = new BirLocal { Name = read } } },
                        Result = new BirLocal { Name = "x" },
                    } },
                    new BirForArray { Var = "loop-" + name, Body = new IBirStatement[] {
                        new BirExpressionStatement { Expr = new BirLocal { Name = "loop-" + name } },
                    } },
                } },
            } };
            Require(Equivalent(Scoped("x", "x"), Scoped("fresh", "fresh"))
                && !Equivalent(Scoped("x", "x"), Scoped("fresh", "x")),
                "generated copies lost a lexical loop or capture binding");

            var inherited = new BirCallInstance { Target = BirInstanceTarget.Inherited(imported, new[] {
                new BirOverride { Owner = imported with { Name = "Contract" }, Kind = "method", DeclarationId = "m" },
            }), Method = "m" };
            var nativeInherited = inherited with { Target = BirInstanceTarget.Inherited(clr, new[] {
                new BirOverride { Owner = clr with { Name = "System.Object" }, Kind = "method", NativeMethodKey = "m" },
            }) };
            // The selection, not the spelling, is what passes.
            Require(Input(new BirCallStatic { Target = BirStaticTarget.Kotlin("f", owner: imported), Method = "f" },
                new BirNew { Type = imported, ArgTypes = Array.Empty<TypeNode>(), ConstructorDeclarationId = "ctor" },
                new BirNewClr { Type = clr, ArgTypes = Array.Empty<TypeNode>(), ConstructorNativeKey = "ctor" },
                new BirPropertyGet { Type = clr, Name = "Major", MemberRef = new BirMemberReference { Name = "get_Major" } },
                inherited, nativeInherited,
                new BirStaticFieldGet { OwnerType = clr, Name = "Empty", NativeFieldKey = "field" }) == null,
                "selected operands were rejected");
            Require(Input(inherited with { Target = inherited.Target.WithOwnerType(clr) }) != null,
                "a CLR call was admitted with only a Kotlin override edge");
            foreach (var deferred in new[] { inherited, nativeInherited })
                Require(Rejection(() => Validate(Body(deferred), Boundary.Binder, "bound", localOwners)) != null,
                    "an unprojected source override edge reached physical member resolution");

            // A pending standard-library singleton names its classifier's one
            // object; a lateinit check names no field itself, only its read does.
            Require(Input(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("kotlin.Unit"), PendingStdlibSingleton = "kotlin.Unit" },
                new BirLateinitGet { Name = "late", Value = OptionalField<IBirExpression>.Of(
                    new BirStaticFieldGet { OwnerType = clr, Name = "Empty", NativeFieldKey = "field" }) }) == null,
                "a pending singleton or a lateinit check around a selected read was rejected");
            Require(Input(new BirLateinitGet { Name = "late", Value = OptionalField<IBirExpression>.Of(
                    new BirStaticFieldGet { OwnerType = clr, Name = "Empty" }) })?.Contains("field access 'System.Version.Empty'") == true,
                "a lateinit check hid its keyless read");

            // An event names exactly one selection: a Kotlin declaration identity
            // (also on another Kotlin module's owner) or a CLR native binding.
            Require(Input(new BirEventGet { Type = imported, Name = "Changed", EventDeclarationId = "changed" }) == null,
                "a Kotlin event selected on a Kotlin-scoped owner was rejected");
            Require(Input(new BirEventGet { Type = clr, Name = "Changed", EventDeclarationId = "changed" })?.Contains("exactly one selected declaration") == true
                && Input(new BirEventGet { Type = imported, Name = "Changed" })?.Contains("exactly one selected declaration") == true,
                "a CLR event selected by a Kotlin identity, or a keyless event, was accepted");

            // An unscoped owner the module does not declare is no selection either.
            Require(Input(new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Elsewhere")),
                Method = "f" }) != null,
                "an unscoped foreign owner was accepted as local");
            Require(Input(new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("LocalKt")),
                Method = "f" }) == null,
                "a module-local call was rejected at input");

            // Roles name no declaration; they are checked as roles, not exempted.
            var equality = new BirIrOperation { Op = "EQEQ", Args = new IBirExpression[] {
                new BirLocal { Name = "x" }, new BirLocal { Name = "y" } } };
            Require(Input(equality with { Op = "unknown" }) != null
                && Input(equality with { Args = Array.Empty<IBirExpression>() }) != null,
                "an unknown or wrong-arity IR operation was accepted");
            var primitive = new BirPrimitiveOperation { OwnerType = integer, Op = "plus",
                Recv = new BirLocal { Name = "n" }, Ret = integer,
                Sig = new TypeNode[] { integer }, Args = new IBirExpression[] { new BirLocal { Name = "x" } } };
            Require(Input(primitive, primitive with { Op = "compareTo" }, primitive with { Op = "rangeTo", Ret = new TypeNode.Fqn("kotlin.ranges.IntRange") },
                equality,
                new BirCallInstance { Target = BirInstanceTarget.ObjectSlot(imported), Method = "toString" }) == null,
                "primitive, intrinsic or Object-slot roles were rejected");
            Require(Input(primitive with { Op = "rangeTo" }) != null
                && Input(primitive with { Op = "unknown" }) != null
                && Input(primitive with { Args = Array.Empty<IBirExpression>() }) != null,
                "unknown or wrong-arity members passed as primitive operations");
            Require(Input(new BirCallInstance { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn("kotlin.String")), Method = "plus" }) != null,
                "a non-primitive keyless member passed as a primitive operation");
            Require(Input(new BirCallInstance { Target = BirInstanceTarget.ObjectSlot(imported), Method = "toString",
                    Args = new IBirExpression[] { new BirLocal { Name = "x" } } }) != null,
                "an Object-slot role with the wrong arity was accepted");
            Require(Input(new BirStaticFieldGet { OwnerType = clr, Name = "Empty", SourceFieldId = "kotlin-field" }) != null,
                "a Kotlin source field identity was accepted on a CLR owner");

            // A materialized payload is admitted under the same contract.
            var payload = new BirInlinePayload { V = 1, Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = new BirCallStatic {
                    Target = BirStaticTarget.Lowered(imported),
                    Method = "f" } } } };
            Require(Rejection(() => Admit(payload, "inline payload of Producer.g"))
                    ?.Contains("materialized payload call 'Producer.f'") == true,
                "a keyless materialized inline payload was admitted");
            Require(Rejection(() => Admit(new BirNewClr { Type = clr,
                    ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() }, "default payload")) != null,
                "a keyless materialized default payload was admitted");

            // An outgoing payload loses module-local carriers: a local
            // definition is no selection for a consumer.
            var local = new BirCallStatic { Target = BirStaticTarget.Lowered(new TypeNode.Fqn("LocalKt")), Method = "helper",
                LocalMethodDefinition = new MethodDefinitionIdentity() };
            Require(Rejection(() => Publish(local, "inline payload of LocalKt.g"))?.Contains("outgoing payload call 'LocalKt.helper'") == true,
                "an outgoing payload published a call whose only selection is module-local");
            Require(Rejection(() => Validate(local, Boundary.Binder, "bound", localOwners)) == null,
                "a local definition was rejected inside its own module");
            Require(Rejection(() => Publish(local with { Target = local.Target.WithDeclarationId("helper") }, "inline payload of LocalKt.g")) == null,
                "an outgoing call carrying its declaration identity was rejected");
            var keylessView = local with { LocalMethodDefinition = null };
            Require(Rejection(() => Admit(keylessView, "referenced payload")) != null
                && Rejection(() => Admit(keylessView, "local snapshot", localOwners)) == null,
                "a foreign payload acquired the consuming module's unscoped owner");
            Require(Rejection(() => Validate(keylessView, Boundary.Binder, "bound", localOwners))
                    ?.Contains("bound call 'LocalKt.helper'") == true,
                "a local owner replaced a selected method at the physical binder");
            Require(Rejection(() => DefaultBirCarrier.Create(0, new BirNew { Type = new TypeNode.Fqn("Local"),
                    ArgTypes = Array.Empty<TypeNode>(), LocalCtorIndex = 0 })) != null,
                "an outgoing default published a module-local constructor index");
            var defaultCall = new BirCallStatic {
                Target = BirStaticTarget.Kotlin("selected-default", owner: new TypeNode.Fqn("Producer") { ProducerRelative = true }),
                Method = "f" };
            var defaultCodec = ExecutableBirCodec.Codec;
            var selectedDefault = DefaultBirCarrier.Import(defaultCodec, ExecutableBirCodec.EncodeExpression(defaultCodec, defaultCall),
                "ProducerLibrary", "default payload fixture");
            Require(selectedDefault is BirCallStatic { DeclarationId.Value: "selected-default",
                Owner.Value: TypeNode.Fqn { KotlinAssembly: "ProducerLibrary" } }, "a default import changed its selected declaration");
            var missingId = """{"k":"callStatic","target":{"kind":"kotlin","owner":{"t":"fqn","name":"Producer"}},"method":"f","args":[]}""";
            try
            {
                DefaultBirCarrier.Import(BirCarrier.JsonV1, System.Text.Encoding.UTF8.GetBytes(missingId),
                    "ProducerLibrary", "default payload fixture");
                throw new InvalidOperationException("A default import accepted a keyless call");
            }
            catch (FormatException) { }

            // A lowering-authored operand on a foreign owner is checked at the binder.
            Require(Rejection(() => Validate(Body(new BirNewClr { Type = clr, ArgTypes = Array.Empty<TypeNode>(),
                    Args = Array.Empty<IBirExpression>() }), Boundary.Binder, "bound", LocalOwners.Of(["LocalKt"])))
                    ?.Contains("bound construction") == true,
                "an authored keyless construction reached member resolution");
        }
    }
}
