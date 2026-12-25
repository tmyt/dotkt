using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void SourceLocalConstructorsSelfTest()
    {
        static void Need(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Source local constructors: " + reason); }
        static BirConstructor Constructor(string id, params TypeNode[] parameters) => new() {
            DeclarationId = id,
            Params = parameters.Select((type, index) => new BirParameter { Name = "p" + index, Type = type }).ToArray(),
        };
        static BirExpressionStatement Evaluate(IBirExpression expression) => new() {
            Expr = OptionalField<IBirExpression>.Of(expression),
        };
        static BirNew Construct(TypeNode type, string id, TypeNode[] signature, params IBirExpression[] arguments) => new() {
            Type = type, ArgTypes = signature, Args = arguments,
            ConstructorDeclarationId = id == null ? default(OptionalField<string>) : id,
        };
        {
            var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
            var localTypes = new HashSet<string>();
            var integer = new TypeNode.Fqn("System.Int32"); var text = new TypeNode.Fqn("System.String");
            var erased = new TypeNode.Fqn("System.Object"); var unit = new TypeNode.Fqn("void");
            var ownerT = new TypeNode.Tv("type", 0); var ownerU = new TypeNode.Tv("type", 1);
            var intCtor = Constructor("box-int", integer); var genericCtor = Constructor("box-generic", ownerT);
            var box = new BirClassDefinition { Kind = "class", Name = "Box",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ctors = new[] { intCtor, genericCtor } };
            var parameterVector = genericCtor.Params.Value;
            var byIdentity = Construct(new TypeNode.Fqn("Box", new TypeNode[] { integer }), "box-generic", new TypeNode[] { integer },
                new BirLocal { Binding = new BirLocalBinding(), Sty = integer });
            byIdentity.MemberSignature = new TypeNode[] { integer };
            var byOrdinal = Construct(new TypeNode.Fqn("Box", new TypeNode[] { integer }), null, new TypeNode[] { integer },
                new BirLocal { Binding = new BirLocalBinding(), Sty = integer });
            byOrdinal.LocalCtorIndex = 1;
            byOrdinal.MemberSignature = new TypeNode[] { integer };
            var useSite = Construct(new TypeNode.Fqn("Box", new TypeNode[] { text }), "box-generic", new TypeNode[] { text },
                new BirLocal { Binding = new BirLocalBinding(), Sty = text });

            // Both physical parameter vectors are Object. The selected declaration
            // remains authoritative despite its indistinguishable storage signature.
            var intFunction = new TypeNode.Fn(false, integer, new TypeNode[] { integer });
            var textFunction = new TypeNode.Fn(false, text, new TypeNode[] { text });
            var intFunctionCtor = Constructor("function-int", erased);
            var textFunctionCtor = Constructor("function-text", erased);
            intFunctionCtor.Params.Value[0].FunctionSignatureType = intFunction;
            textFunctionCtor.Params.Value[0].FunctionSignatureType = textFunction;
            var functions = new BirClassDefinition { Kind = "class", Name = "FunctionBox",
                Ctors = new[] { intFunctionCtor, textFunctionCtor } };
            var functionValue = new BirLocal { Binding = new BirLocalBinding(), Sty = erased };
            var byFunction = Construct(new TypeNode.Fqn("FunctionBox"), "function-text", new TypeNode[] { erased }, functionValue);
            byFunction.MemberSignature = new TypeNode[] { intFunction };

            var baseCtor = Constructor("base-generic", ownerT);
            var baseType = new BirClassDefinition { Kind = "class", Name = "Base",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ctors = new[] { baseCtor } };
            var baseArgument = new BirLocal { Binding = new BirLocalBinding(), Sty = ownerU };
            var baseArguments = new IBirExpression[] { baseArgument };
            var delegated = Constructor("derived-zero");
            delegated.ThisArgs = OptionalField<IBirExpression[]>.Null;
            delegated.BaseArgs = baseArguments; delegated.DelegationSig = new TypeNode[] { ownerT };
            delegated.DelegationDeclarationId = "base-generic";
            var throughThis = Constructor("derived-one", integer);
            throughThis.ThisArgs = Array.Empty<IBirExpression>();
            throughThis.BaseArgs = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = ownerU } };
            throughThis.DelegationSig = Array.Empty<TypeNode>();
            throughThis.DelegationDeclarationId = "derived-zero";
            var derived = new BirClassDefinition { Kind = "class", Name = "Derived",
                TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } },
                Base = new TypeNode.Fqn("Base", new TypeNode[] { ownerU }), Ctors = new[] { delegated, throughThis } };

            var mutable = new TypeNode.Fqn(CollectionViewFaces.IList, new TypeNode[] { text });
            var readOnly = new TypeNode.Fqn(CollectionViewFaces.IReadOnlyList, new TypeNode[] { text });
            var listCtor = Constructor("list-view", mutable);
            var listType = new BirClassDefinition { Kind = "class", Name = "ListBox", Ctors = new[] { listCtor } };
            var evaluatedOnce = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Fixture")),
                Method = "ProduceView",
                Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(), Ret = readOnly };
            var view = Construct(new TypeNode.Fqn("ListBox"), "list-view", new TypeNode[] { readOnly }, evaluatedOnce);

            var action = new TypeNode.Fqn("System.Action");
            var callbackCtor = Constructor("callback", action);
            var callbacks = new BirClassDefinition { Kind = "class", Name = "CallbackBox", Ctors = new[] { callbackCtor } };
            var callback = new BirNewDelegate { CalleeOwner = new TypeNode.Fqn("Fixture"), Method = "Run",
                Sig = Array.Empty<TypeNode>(), FuncType = new TypeNode.Fn(false, unit, Array.Empty<TypeNode>()) };
            var callbackConstruction = Construct(new TypeNode.Fqn("CallbackBox"), "callback", new TypeNode[] { action }, callback);

            var leafCtor = Constructor("leaf");
            var leaf = new BirClassDefinition { Kind = "class", Name = "Leaf", Ctors = new[] { leafCtor } };
            var parentCtor = Constructor("parent", new TypeNode.Fqn("Leaf"));
            var parent = new BirClassDefinition { Kind = "class", Name = "Parent", Ctors = new[] { parentCtor } };
            var inner = Construct(new TypeNode.Fqn("Leaf"), "leaf", Array.Empty<TypeNode>());
            var outer = Construct(new TypeNode.Fqn("Parent"), "parent", new TypeNode[] { new TypeNode.Fqn("Leaf") }, inner);
            var attributeType = new BirClassDefinition { Kind = "class", Name = "Label",
                Ctors = new[] { Constructor("first-label", integer), Constructor("selected-label", integer) } };
            var label = new BirAttribute { Attr = new TypeNode.Fqn("Label"), ConstructorDeclarationId = "selected-label",
                ArgTypes = new TypeNode[] { integer }, Args = new IBirAttributeValue[] {
                    new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(42) },
                } };
            var importedLabel = (BirAttribute)label.DeepClone();
            importedLabel.Attr = new TypeNode.Fqn("Label") { KotlinAssembly = "Foreign" };
            var body = new IBirStatement[] { Evaluate(byIdentity), Evaluate(byOrdinal), Evaluate(useSite), Evaluate(byFunction),
                Evaluate(view), Evaluate(callbackConstruction), Evaluate(outer) };
            var method = new BirFunctionDeclaration { Name = "Use", Params = Array.Empty<BirParameter>(), Ret = unit, Body = body };
            var first = new BirFileDeclaration { FileClass = "Fixture", Methods = new[] { method },
                AssemblyAttrs = new[] { label, importedLabel },
                Types = new IBirTypeDeclaration[] { box, functions, baseType, derived, listType, callbacks, leaf, parent, attributeType } };
            box.Generated = true;
            var second = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { (BirClassDefinition)box.DeepClone() } };
            var roots = new[] { first, second };
            DeclarationSelectionCustody.CanonicalizeInputTypes(roots);
            Need(second.Types.Value.Length == 0 && ReferenceEquals(LocalConstructorDefinitions(roots)["Box"], box),
                "identical generated input did not share a single constructor vector");
            var types = first.Types.Value; var constructors = box.Ctors.Value; var methods = first.Methods.Value;
            ResolveLocalConstructors(localTypes, references, roots);
            Need(label.LocalCtorIndex.Value == 1 && !label.ConstructorDeclarationId.IsPresent
                && !importedLabel.LocalCtorIndex.IsPresent && importedLabel.ConstructorDeclarationId.Value == "selected-label",
                "attribute binding chose a same-shape constructor or replaced a scoped namesake");
            Need(byIdentity.LocalCtorIndex.Value == 1 && useSite.LocalCtorIndex.Value == 1
                && byIdentity.ArgTypes.Value.Single() == integer && useSite.ArgTypes.Value.Single() == text
                && !byIdentity.MemberSignature.IsPresent && !byIdentity.ConstructorDeclarationId.IsPresent,
                "selected declaration ID or use-site owner frame changed");
            Need(byOrdinal.LocalCtorIndex.Value == 1, "preselected constructor was rebound by its signature");
            Need(byFunction.LocalCtorIndex.Value == 1 && byFunction.ArgTypes.Value.Single() == erased
                && ReferenceEquals(byFunction.Args.Value[0], functionValue)
                && textFunctionCtor.Params.Value[0].FunctionSignatureType.Value == textFunction,
                "function signature identity was replaced by its physical carrier");
            Need(delegated.LocalCtorIndex.Value == 0 && delegated.DelegationSig.Value.Single() == ownerU
                && delegated.ThisArgs.IsNull && ReferenceEquals(delegated.BaseArgs.Value, baseArguments)
                && ReferenceEquals(delegated.BaseArgs.Value[0], baseArgument) && !delegated.DelegationDeclarationId.IsPresent,
                "base delegation confused target declaration TVs with derived-owner arguments or cloned its operands");
            Need(throughThis.LocalCtorIndex.Value == 0 && throughThis.ThisArgs.Value.Length == 0
                && throughThis.DelegationSig.Value.Length == 0 && !throughThis.DelegationDeclarationId.IsPresent,
                "present empty thisArgs did not take precedence over baseArgs");
            Need(view.Args.Value[0] is BirCast cast && cast.Type.Value == mutable && ReferenceEquals(cast.E.Value, evaluatedOnce)
                && view.ArgTypes.Value.Single() == mutable && ReferenceEquals(outer.Args.Value[0], inner)
                && inner.LocalCtorIndex.Value == 0 && outer.LocalCtorIndex.Value == 0,
                "postorder construction binding or actual view operand MOVE changed");
            Need(callback.DotktDelegateSlot.Value == action && ReferenceEquals(callbackConstruction.Args.Value[0], callback),
                "selected constructor's physical delegate parameter was not stamped on the actual argument");
            Need(ReferenceEquals(first.Types.Value, types) && ReferenceEquals(box.Ctors.Value, constructors)
                && ReferenceEquals(first.Methods.Value, methods) && ReferenceEquals(method.Body.Value, body)
                && ReferenceEquals(genericCtor.Params.Value, parameterVector) && genericCtor.DeclarationId.Value == "box-generic"
                && genericCtor.Params.Value[0].Type.Value == ownerT,
                "constructor binding replaced declarations, parameter vectors or their semantic identities");

            // A complete signature must not repair a missing selection on this current node.
            bool Refused(string message)
            {
                try { ResolveLocalConstructors(localTypes, references, roots); }
                catch (InvalidOperationException failure) when (failure.Message == message) { return true; }
                return false;
            }
            foreach (var wrong in new[] { 0, 2 })
            {
                label.ConstructorDeclarationId = "selected-label";
                label.LocalCtorIndex = wrong;
                Need(Refused($"bir2cir: selected constructor ordinal {wrong} disagrees with 'Label'"),
                    "an attribute constructor ID overwrote a conflicting ordinal");
            }
            label.LocalCtorIndex = 1;
            ResolveLocalConstructors(localTypes, references, roots);
            byIdentity.LocalCtorIndex = default;
            byIdentity.MemberSignature = new TypeNode[] { ownerT };
            Need(Refused("bir2cir: new Box has no selected local constructor on 'Box'"),
                "missing constructor selection was repaired by matching a signature");
            byIdentity.LocalCtorIndex = 1;
            delegated.LocalCtorIndex = default;
            Need(Refused("bir2cir: base-delegation in Derived has no selected local constructor on 'Base'"),
                "missing base delegation selection was repaired by matching a signature");
            delegated.LocalCtorIndex = 0;
            throughThis.LocalCtorIndex = default;
            Need(Refused("bir2cir: this-delegation in Derived has no selected local constructor on 'Derived'"),
                "missing this delegation selection was repaired by matching a signature");

            using var stdlib = ReferenceMetadataIndex.Build([], metadataBuild: true);
            stdlib.CaptureCompilerRuntimeDeclarations([new BirFileDeclaration {
                Types = new IBirTypeDeclaration[] { new BirClassDefinition {
                    Name = "kotlin.IllegalStateException",
                    Ctors = new[] {
                        Constructor("cause", new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Throwable"))),
                        Constructor("message", new TypeNode.Nullable(new TypeNode.Fqn("kotlin.String"))),
                    },
                } },
            }]);
            var failureIntrinsic = FailureIntrinsicLowering.Rewrite(new BirIrOperation {
                Op = "noWhenBranchMatchedException", Args = Array.Empty<IBirExpression>(),
            }, stdlib);
            Need(failureIntrinsic is BirThrowExpression { Value.Value: BirNew failureConstruction }
                && failureConstruction.ConstructorDeclarationId.Value == "message",
                "generated failure did not select the message declaration over the same-arity cause");
            // An application selects the constructor from the referenced stdlib's
            // own declaration; this fixture's stdlib reference defines none.
            var applicationRefused = false;
            try
            {
                FailureIntrinsicLowering.Rewrite(new BirIrOperation {
                    Op = "noWhenBranchMatchedException", Args = Array.Empty<IBirExpression>(),
                }, references);
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("'kotlin.IllegalStateException' in 'DotKt.Stdlib'"))
            { applicationRefused = true; }
            Need(applicationRefused, "application failure did not select from the stdlib's authority");
            Console.WriteLine("[source local constructors] exact IDs, ordinals, frames, presence, owned views and delegate slots: OK");
        }
    }
}
