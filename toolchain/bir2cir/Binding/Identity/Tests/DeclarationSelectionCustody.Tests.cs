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
            var forward = new BirConstructor { Params = Array.Empty<BirParameter>(), BaseArgs = Array.Empty<IBirExpression>(),
                DelegationSig = Array.Empty<TypeNode>(), Body = Array.Empty<IBirStatement>(), DelegationDeclarationId = "ctor" };
            var generated = new BirClassDefinition { Name = "G", Generated = true, Ctors = new[] { forward } };
            var other = generated with { Ctors = new[] { forward with { DelegationDeclarationId = "other" } } };
            var left = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { generated } };
            var right = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { other } };
            Require(Rejection(() => CanonicalizeInputTypes([left, right])) != null
                && Rejection(() => CanonicalizeInputTypes([right, left])) != null, "conflicting generated definitions");

            BirClassDefinition ReadsBeforeBinding(bool second)
            {
                var leftInput = new BirParameter { Name = "p", Type = integer };
                var rightInput = new BirParameter { Name = "q", Type = integer };
                var saved = new BirVariable { Name = "saved", Type = integer,
                    Init = new BirLocal { Binding = (second ? rightInput : leftInput).Binding } };
                return generated with { Methods = new[] {
                    new BirFunctionDeclaration { Name = "run", Params = new[] { leftInput, rightInput },
                        Body = new IBirStatement[] {
                            saved, new BirVariable { Name = "p", Type = integer },
                            new BirReturn { Value = new BirLocal { Binding = saved.Binding } },
                        },
                    },
                } };
            }
            Require(!Equivalent(ReadsBeforeBinding(false), ReadsBeforeBinding(true)),
                "a later local erased a parameter read in a generated method");
            BirClassDefinition Scoped(string name, BirLocalBinding free = null)
            {
                var local = new BirVariable { Name = name, Type = integer };
                var parameter = new BirLambdaParameter { Name = "x", Type = integer };
                var capture = new BirInlineCapture { Name = "cap", Mode = "binding", Binding = new BirLocalBinding(),
                    Value = new BirLocal { Binding = free ?? local.Binding.Value } };
                var loop = new BirForArray { Var = "loop-" + name };
                loop.Body = new IBirStatement[] { new BirExpressionStatement { Expr = new BirLocal { Binding = loop.Binding } } };
                return generated with { Methods = new[] { new BirFunctionDeclaration { Body = new IBirStatement[] {
                    local, new BirExpressionStatement { Expr = new BirInlineLambda {
                        Params = new[] { parameter }, Captures = new[] { capture },
                        Result = new BirLocal { Binding = parameter.Binding },
                    } }, loop,
                } } } };
            }
            var enclosing = new BirLocalBinding();
            Require(Equivalent(Scoped("x"), Scoped("fresh"))
                && !Equivalent(Scoped("x"), Scoped("fresh", enclosing))
                && Equivalent(Scoped("x", enclosing), Scoped("fresh", enclosing))
                && !Equivalent(Scoped("x", enclosing), Scoped("x", new BirLocalBinding())),
                "generated copies lost a lexical loop or capture binding");

            var inherited = new BirCallInstance { Target = BirInstanceTarget.Inherited(imported, new[] {
                new BirOverride { Owner = imported with { Name = "Contract" }, Kind = "method", DeclarationId = "m" },
            }), Method = "m" };
            var nativeInherited = inherited with { Target = BirInstanceTarget.Inherited(clr, new[] {
                new BirOverride { Owner = clr with { Name = "System.Object" }, Kind = "method", NativeMethodKey = "m" },
            }) };
            foreach (var deferred in new[] { inherited, nativeInherited })
                Require(Rejection(() => Validate(Body(deferred), Boundary.Binder, "bound", localOwners)) != null,
                    "an unprojected source override edge reached physical member resolution");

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

            // A lowering-authored operand on a foreign owner is checked at the binder.
            Require(Rejection(() => Validate(Body(new BirNewClr { Type = clr, ArgTypes = Array.Empty<TypeNode>(),
                    Args = Array.Empty<IBirExpression>() }), Boundary.Binder, "bound", LocalOwners.Of(["LocalKt"])))
                    ?.Contains("bound construction") == true,
                "an authored keyless construction reached member resolution");
        }
    }
}
