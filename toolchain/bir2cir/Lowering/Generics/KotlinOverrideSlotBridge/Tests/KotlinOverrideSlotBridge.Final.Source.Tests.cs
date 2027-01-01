using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinOverrideSlotBridge
{
    internal static void FinalSourceSelfTest()
    {
        SelectedDefaultMethodApplicationSelfTest();
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var obj = new TypeNode.Fqn("System.Object");
        var boolean = new TypeNode.Fqn("kotlin.Boolean");
        var text = new TypeNode.Fqn("System.String");
        static void Require(bool condition,string message)
        { if (!condition) throw new InvalidOperationException("Final owning override: "+message); }
        BirFunctionDeclaration Method(string name,string id,TypeNode result,params TypeNode[] parameters) => new() {
            Name=name, DeclarationId=id, Virtual=true, Vis="public", Ret=result,
            Params=parameters.Select((type,index)=>new BirParameter { Name="p"+index, Type=type }).ToArray(),
            Body=new IBirStatement[] { new BirReturn { Value=OptionalField<IBirExpression>.Of(new BirDefaultValue { Type=result }) } },
        };
        BirOverride Edge(string owner,string member,string id) => new() {
            Owner=new TypeNode.Fqn(owner), Member=member, Kind="method", DeclarationId=id,
        };
        void Apply(IReadOnlyList<BirFileDeclaration> files,
            Action<BirFileDeclaration,IBirTypeDeclaration,BirFunctionDeclaration,BirGraphValue> callback=null,
            IReadOnlySet<CovariantInterfaceReturnBridge.SourceBridgedSlot> covariant=null)
            => ApplyAll(files,_=>false,references,files.SelectMany(file=>file.Types.OrEmpty()).Select(type=>type.Name.Value).ToHashSet(),
                false,new GenericRepresentationPolicy(new Dictionary<string,string>()),covariant,null,_=>true,callback);

        {
            string Key(TypeNode.Fqn owner, TypeNode parameter, TypeNode result, BirTypeParameter[] generics = null)
            {
                var body = Method("body", "selected-body", result, parameter);
                body.TypeParams = generics ?? [];
                return SelectedSlotKey(new(owner, owner, true, true, false, "Read", "Read", null,
                    [parameter], result, new OverrideMethod(body), generics));
            }
            var integer = new TypeNode.Fqn("System.Int32");
            var outerGeneric = new TypeNode.Fqn("NestedArityInterop.SegmentCollisionOuter`1+Contract`1", [integer, text]);
            var innerGeneric = new TypeNode.Fqn("NestedArityInterop.SegmentCollisionOuter+Contract`2", [integer, text]);
            var owned = new HashSet<string> { Key(outerGeneric, obj, integer) };
            Require(!owned.Contains(Key(innerGeneric, obj, integer)), "slot priority collapsed nested TypeDef segment arity");
            Require(Key(outerGeneric, new TypeNode.Fqn("int"), new TypeNode.Fqn("int"))
                == Key(outerGeneric, integer, integer), "slot priority did not normalize physical primitive spelling");
            Require(Key(new TypeNode.Fqn("Face`1", [integer]), obj, integer)
                != Key(new TypeNode.Fqn("Face`1", [text]), obj, integer), "slot priority collapsed constructed owner arguments");
            var marker = new TypeNode.Fqn("SignatureMarker");
            Require(Key(outerGeneric, new TypeNode.Mod(false, marker, obj), integer)
                != Key(outerGeneric, obj, integer), "slot priority lost optional signature modifiers");
            Require(Key(outerGeneric, obj, integer, [new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { new TypeNode.Fqn("System.IComparable") } }])
                != Key(outerGeneric, obj, integer, [new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { new TypeNode.Fqn("System.IDisposable") } }]),
                "slot priority collapsed method generic constraints");

            var nativeList = new TypeNode.Fqn("System.Collections.Generic.IList", [obj]);
            var kotlinList = new TypeNode.Fqn("kotlin.collections.MutableList", [obj]);
            var voidType = new TypeNode.Fqn("void");
            var insert = new OverrideMethod(Method("add", "body", voidType, integer, obj));
            var slot = new SelectedSlot(nativeList, nativeList, true, true, false, "add", "Insert", null,
                [integer, obj], voidType, insert, null);
            Require(IsSourceInsertCandidate(slot with { SelectedReferenceOverride = new(kotlinList, "add", "method", 0, "selected", null) })
                && !IsSourceInsertCandidate(slot with { SelectedReferenceOverride = new(nativeList, "Insert", "method", 0, "native", null) }),
                "reached native interface overrode the selected source operation identity");
        }

        {
            // A method/accessor whose signature does not use T cannot distinguish two
            // TypeSpecs by signature. The selected owner application must do so.
            var definitions = new Dictionary<string, SupertypeGraph.Def>();
            var definition = new SupertypeGraph.Def { Name = "NativeImplementation" };
            var declaration = new BirClassDefinition { Name = definition.Name };
            var views = new OverrideViews(new Dictionary<string, IBirTypeDeclaration>());
            var bodyOwner = new OverrideOwner(definition, declaration, views);
            var mapping = new NullableRepresentationTypes(null, null, new Dictionary<string, NullableRepresentationFrame>());
            foreach (var (interfaceType, member, keyName, kind, result) in new (Type, string, string, string, TypeNode)[] {
                (typeof(IObserver<>), "OnCompleted", "OnCompleted", "method", MemberRefNode.Void),
                (typeof(IReadOnlyCollection<>), "Count", "get_Count", "getter", new TypeNode.Fqn("System.Int32")),
            })
            {
                var selected = ReferenceMetadataIndex.ClrDefinitionType(interfaceType) with { Args = [text] };
                definitions[selected.Name] = new SupertypeGraph.Def { Name = selected.Name, Kind = "interface", Arity = 1 };
                var target = references.ResolveNetType(selected).GetMethod(keyName);
                var implementation = Method(member, "selected", result);
                implementation.Overrides = new[] { new BirOverride {
                    Owner = selected, Member = member, Kind = kind, NativeMethodKey = references.NativeMethodKeyOf(target),
                } };
                List<SelectedSlot> Select(TypeNode.Fqn spec, Phase phase = Phase.PhysicalBridges)
                {
                    var slots = new List<SelectedSlot>();
                    SelectReferenceSlots(bodyOwner, definitions, spec, true, [views.Method(implementation)], [], _ => false,
                        references, phase, mapping, null, slots.Add);
                    return slots;
                }
                var bound = Select(selected).Single();
                Require(bound.NativeInterfaceMethod == target && bound.DescriptorSpec.Args.Single() == text,
                    "the selected CLR interface MethodDef lost its owner application");
                Require(Select(selected with { Args = [obj] }).Count == 0,
                    "the selected CLR interface MethodDef acquired a sibling TypeSpec");
                if (kind == "method")
                {
                    implementation.Overrides.Value[0].Member = "sourceSpelling";
                    Require(Select(selected, Phase.DeclarationMoves).Single().NativeInterfaceMethod == target
                        && Select(selected with { Args = [obj] }, Phase.DeclarationMoves).Count == 0,
                        "early binding of a selected CLR MethodDef depended on its spelling or accepted a sibling application");
                }
                implementation.Overrides.Value[0].NativeMethodKey = default;
                var rejected = false;
                try { Select(selected); }
                catch (InvalidOperationException error) when (error.Message.Contains("carries no declaration identity")) { rejected = true; }
                Require(rejected, "a CLR interface edge without a declaration must fail loudly, never authorize a slot by shape");
            }
        }

        {
            var (index, alias, lineage) = ReferenceMetadataIndex.InheritedAliasSelectionFixture();
            using var scopedIndex = index;
            var integer = new TypeNode.Fqn("System.Int32");
            var definition = new SupertypeGraph.Def { Name = "AliasImplementation" };
            var views = new OverrideViews(new Dictionary<string, IBirTypeDeclaration>());
            var bodyOwner = new OverrideOwner(definition, new BirClassDefinition { Name = definition.Name }, views);
            var mapping = new NullableRepresentationTypes(null, null, new Dictionary<string, NullableRepresentationFrame>());
            var implementation = Method("pick", "body", integer, integer);
            var inherited = new BirOverride { Owner = alias, Member = "pick", Kind = "method", InheritedTargets = lineage };
            implementation.Overrides = new[] { inherited };
            Require(index.TryResolveClrOwner(alias, out var target, out _) && target == typeof(IList<>).FullName,
                "test alias lacks its scoped representation: " + target);
            var extensionReceiver = MemberCallSubstitution.ProjectAliasApplication(index, alias);
            Require(extensionReceiver.Assembly == typeof(IList<>).Assembly.GetName().Name
                && ClrMemberResolution.TryResolveIntrinsicExtensionTarget(index, extensionReceiver, "RemoveAt",
                    [integer], out var extensionMethod)
                && extensionMethod.DeclaringType.FullName == typeof(IList<>).FullName,
                "intrinsic extension matching must use the selected alias TypeDef, not its source namesake");
            var collectionFace = ReferenceMetadataIndex.ClrDefinitionType(typeof(ICollection<>)) with { Args = [integer] };
            var faces = new SupertypeGraph.Def { Interfaces = [alias] };
            var definitions = new Dictionary<string, SupertypeGraph.Def>();
            Require(ReachesFromDeclaredPhysicalInterface(faces, collectionFace, definitions, index, _ => false, null)
                && !ReachesFromDeclaredPhysicalInterface(faces, collectionFace with { Args = [text] },
                    definitions, index, _ => false, null),
                "transitive reachability must preserve the selected CLR alias and its constructed arguments");
            List<SelectedSlot> Select(TypeNode.Fqn spec)
            {
                var slots = new List<SelectedSlot>();
                SelectReferenceSlots(bodyOwner, new Dictionary<string, SupertypeGraph.Def>(), spec, true,
                    [views.Method(implementation)], [], _ => false, index, Phase.PhysicalBridges, mapping, null, slots.Add,
                    nativeAliases: true);
                return slots;
            }
            foreach (var order in new[] { lineage, lineage.Reverse().ToArray() })
            {
                inherited.InheritedTargets = order;
                var selected = Select(alias);
                Require(selected.Select(slot => slot.NativeInterfaceMethod?.Name).Order(StringComparer.Ordinal).SequenceEqual(new[] { "IndexOf", "get_Item" })
                    && selected.All(slot => slot.NativeInterfaceMethod.DeclaringType.FullName == typeof(IList<>).FullName
                        && slot.DescriptorSpec.Args.Single() == integer),
                    "unexpected inherited alias slots: " + string.Join(", ", selected.Select(slot =>
                        slot.NativeInterfaceMethod?.Name + " on " + SupertypeGraph.TypeKey(slot.DescriptorSpec))));
            }
            Require(Select(alias with { Args = [text] }).Count == 0,
                "inherited alias lineage authorized a sibling CLR construction");
            inherited.InheritedTargets = new[] { lineage[0], lineage[1] with { Indirect = true } };
            Require(Select(alias).Single().NativeInterfaceMethod?.Name == "get_Item",
                "an override behind a nearer declaration supplied a second CLR alias slot");

            var localFace = new TypeNode.Fqn(alias.Name, [integer]);
            var localSlot = Method("testItem", "LocalTestItem", boolean, integer);
            localSlot.Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrIntrinsic"),
                Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral("Contains") } } } };
            var localBody = Method("testItem", "TestItemBody", boolean, integer);
            localBody.Overrides = new[] { Edge(alias.Name, "testItem", "LocalTestItem") with { Owner = localFace } };
            var localParent = new SupertypeGraph.Def { Name = alias.Name, Kind = "interface", Arity = 1 };
            var localDerived = new SupertypeGraph.Def { Name = "LocalAliasImplementation", Kind = "class", Interfaces = [localFace] };
            var defs = new Dictionary<string, SupertypeGraph.Def> { [localParent.Name] = localParent, [localDerived.Name] = localDerived };
            var localDeclaration = new BirInterfaceDefinition { Name = localParent.Name, Kind = "interface",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { localSlot } };
            var localViews = new OverrideViews(new Dictionary<string, IBirTypeDeclaration> {
                [localParent.Name] = localDeclaration,
                [localDerived.Name] = new BirClassDefinition { Name = localDerived.Name, Methods = new[] { localBody } },
            });
            var owner = localViews.Owner(localDerived);
            // The module under test is the stdlib. Its own row, including an absent alias, wins over its twin.
            index.SetLocalEmittedTypes(defs.Keys.ToHashSet());
            index.AsFixtureCompileStdlib("name-only-alias", compiling: true);
            var localFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { localDeclaration } };
            index.CaptureCompilerRuntimeDeclarations([localFile]);
            Require(!index.TryResolveClrOwner(localFace, out _, out _),
                "a captured declaration without an alias borrowed its reference twin's binding");
            localDeclaration.Attrs = new[] { new BirAttribute {
                Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias"),
                Args = new IBirAttributeValue[] { new BirConstant { Value = new BirLiteral.TextLiteral(typeof(ICollection<>).FullName) } },
            } };
            index.CaptureCompilerRuntimeDeclarations([localFile]);
            NullableRepresentationViews.SetTypeFacts(localDeclaration,
                SourceTypeFacts.Empty.MergeNullableFrame(new(1, [0], physicalOrder: [1, 0])));
            index.CaptureLocalAliasFrames([localFile]);
            var materialized = localFace with { Args = [text, integer] };
            Require(MemberCallSubstitution.ProjectAliasApplication(index, materialized).Args.Single() == integer
                && MemberCallSubstitution.ClrOwnerType(index, materialized) is TypeNode.Fqn { Args: [var ordinary] }
                && ordinary == integer,
                "the local alias application took its arguments from the twin's frame instead of the declaration's frame");
            NullableRepresentationViews.SetTypeFacts(localDeclaration, SourceTypeFacts.Empty);
            index.CaptureLocalAliasFrames([localFile]);
            SelectedSlot LocalSelection(bool refBuild)
            {
                var slots = new List<SelectedSlot>();
                SelectSlots(owner, defs, localViews, owner.Methods, [], _ => false, index, Phase.PhysicalBridges,
                    refBuild, defs.Keys.ToHashSet(), mapping, null, null, slots.Add);
                return slots.Single();
            }
            var collection = index.ResolveNetType(ReferenceMetadataIndex.ClrDefinitionType(typeof(ICollection<>)));
            var runtimeSlot = LocalSelection(false);
            Require(runtimeSlot.NativeInterfaceMethod == collection.GetMethod("Contains")
                    && runtimeSlot.DescriptorSpec.Args.Single() == integer,
                "expected the selected local declaration's ICollection<int>.Contains, got "
                + runtimeSlot.NativeInterfaceMethod + " on " + SupertypeGraph.TypeKey(runtimeSlot.DescriptorSpec));
            Require(LocalSelection(true).SelectedLocal?.DeclarationId == "LocalTestItem",
                "the metadata twin projected a local Kotlin declaration into its runtime alias");
        }

        foreach (var isInterface in new[] { false,true })
        {
            var source=Method("NativeAccept","selected-base",boolean,obj);
            source.KotlinSourceMember="accept"; source.Abstract=true; source.Body=default;
            IBirTypeDeclaration parent=isInterface
                ? new BirInterfaceDefinition { Name="Base", Kind="interface", Methods=new[] { source } }
                : new BirClassDefinition { Name="Base", Kind="class", Abstract=true, Methods=new[] { source } };
            var implementation=Method("accept","selected-body",boolean,obj);
            implementation.Override=true; implementation.Overrides=new[] { Edge("Base","accept","selected-base") };
            var body=implementation.Body.Value;
            var derived=new BirClassDefinition { Name="Derived", Kind="class", Methods=new[] { implementation } };
            if (isInterface) derived.Interfaces=new TypeNode[] { new TypeNode.Fqn("Base") };
            else derived.Base=new TypeNode.Fqn("Base");
            var file=new BirFileDeclaration { Types=new[] { parent,derived } };
            var descriptors=new List<BirMethodImpl>();
            Apply(new[] { file },(actualFile,owner,method,descriptor)=> {
                Require(ReferenceEquals(actualFile,file) && ReferenceEquals(owner,derived),"wrong materialized owner");
                Require(method==null,"exact renamed slot unexpectedly created a bridge");
                var attached=(BirMethodImpl)descriptor;
                Require((isInterface ? implementation.ClrInterfaceImpls : implementation.ClrBaseImpls).Value.Any(value=>ReferenceEquals(value,attached)),
                    "callback preceded actual descriptor attachment");
                descriptors.Add(attached);
            });
            var descriptor=descriptors.Single();
            Require(descriptor.Member.Value=="NativeAccept" && descriptor.Params.Value.Single()==obj
                && ReferenceEquals(implementation.Body.Value,body) && ReferenceEquals(derived.Methods.Value.Single(),implementation),
                "selected renamed class/interface slot changed source identity/body");
            Require(implementation.SignatureOverrideDeclarations.Value.SequenceEqual(new[] { "selected-base" }),"selected local ID handoff lost");
            // The owning signature owner retargets this SAME selected relation.
            var modified=new TypeNode.Mod(false,new TypeNode.Fqn("SignatureMarker"),obj);
            implementation.Params.Value[0].Type=modified;
            var retired=new List<BirMethodImpl>();
            DeclarationSignatureIdentity.BindSelectedOverridesSource(new[] { file },
                new DeclarationSignatureIdentity.SignatureAllocationPlan(new Dictionary<string,TypeNode[]> {
                    ["selected-body"]=new TypeNode[] { modified },
                }),references,_=>false,(_,_,_)=> { },_=> { },actual=>retired.Add(actual));
            var members=derived.Methods.Value;
            var originalRelations=isInterface ? members[0].ClrInterfaceImpls.Value : members[0].ClrBaseImpls.Value;
            var bridgeRelations=isInterface ? members[1].ClrInterfaceImpls.Value : members[1].ClrBaseImpls.Value;
            Require(members.Length==2 && originalRelations.Length==0
                && members[1].Params.Value[0].Type.Value==obj && bridgeRelations.Length==1
                && bridgeRelations[0].Member.Value=="NativeAccept"
                && retired.Count==1 && ReferenceEquals(retired[0],descriptor),
                "owning nominal-signature repair lost selected MethodImpl or exact retirement");
        }

        foreach (var (baseParameter, faceParameter, inheritsClassSlot) in new[] {
            (obj, text, false), (obj, obj, false), (text, obj, true),
        })
        {
            var baseMethod = Method("accept", "class-slot", boolean, baseParameter);
            var faceMethod = Method("accept", "face-slot", boolean, faceParameter);
            baseMethod.Abstract = faceMethod.Abstract = true;
            baseMethod.Body = faceMethod.Body = default;
            var parent = new BirClassDefinition { Name = "Parent", Kind = "class", Abstract = true, Methods = new[] { baseMethod } };
            var face = new BirInterfaceDefinition { Name = "Face", Kind = "interface", Methods = new[] { faceMethod } };
            var body = Method("accept", "continuing-body", boolean, text);
            body.Override = true;
            var edges = new[] { Edge("Parent", "accept", "class-slot"), Edge("Face", "accept", "face-slot") };
            body.Overrides = edges;
            var owner = new BirClassDefinition { Name = "Child", Kind = "class", Base = new TypeNode.Fqn("Parent"),
                Interfaces = new TypeNode[] { new TypeNode.Fqn("Face") }, Methods = new[] { body } };
            Apply([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { parent, face, owner } }]);
            Require(body.Virtual.Value && body.Override.OrDefault() == inheritsClassSlot
                && body.Overrides.OrEmpty().SequenceEqual(edges) && body.ClrBaseImpls.OrEmpty().Length == 0,
                "implicit class reuse followed the source override or an interface slot instead of physical class ownership");
            if (!inheritsClassSlot)
                Require(owner.Methods.OrEmpty().Where(method => !ReferenceEquals(method, body))
                    .SelectMany(method => method.ClrBaseImpls.OrEmpty()).Single().LocalOverrideTarget == "class-slot",
                    "adapted body lost its separate selected class implementation");
            else
                Require(body.LocalMethodDefinition?.ImplicitDispatchSlots?.Any(edge => !edge.IsInterface) == true
                    && owner.Methods.OrEmpty().Where(method => !ReferenceEquals(method, body))
                        .SelectMany(method => method.ClrInterfaceImpls.OrEmpty()).Single().LocalOverrideTarget == "face-slot",
                    "interface adaptation displaced a still-exact implicit class override");
        }

        {
            var owner = references.PlatformTypeNode("System.Exception");
            var method = references.ResolveNetType(owner).GetProperty("Message")!.GetMethod!;
            var key = references.NativeMethodKeyOf(method);
            var implementation = Method("get_SelectedMessage", "selected-message", text);
            implementation.PropertyName = "message";
            implementation.PropertyAccessor = "get";
            implementation.PropertyAssociation = "selected-message-property";
            implementation.Override = true;
            implementation.PendingOverrideOwner = owner;
            implementation.PendingOverrideNativeKey = key;
            implementation.Overrides = new[] { new BirOverride {
                Owner = owner, Member = "Message", Kind = "getter", Arity = 0, NativeMethodKey = key,
            } };
            var derived = new BirClassDefinition { Name = "NativeDerived", Kind = "class",
                Base = owner, Methods = new[] { implementation } };
            Apply([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { derived } }]);
            var attached = derived.Methods.Value.SelectMany(body => body.ClrBaseImpls.OrEmpty()).Single();
            Require(attached.SelectedReferenceMethod == method
                && !implementation.PendingOverrideOwner.IsPresent && !implementation.PendingOverrideNativeKey.IsPresent,
                "attaching the selected native MethodImpl must discharge the pending obligation at the actual owner");
        }

        // Pin the final owner's capability lookup to the SAME actual source handle, not equal record values.
        // With no matching capability the object seam must publish its authored bridge before the descriptor.
        {
            var slot=Method("accept","object-slot",boolean,obj); slot.Abstract=true; slot.Body=default;
            var contract=new BirInterfaceDefinition { Kind="interface",Name="ObjectSink",Methods=new[] { slot } };
            var implementation=Method("accept","string-body",boolean,text);
            implementation.Overrides=new[] { Edge("ObjectSink","accept","object-slot") };
            var originalBody=implementation.Body.Value;
            var owner=new BirClassDefinition { Kind="class",Name="StringSink",Methods=new[] { implementation },
                Interfaces=new TypeNode[] { new TypeNode.Fqn("ObjectSink") } };
            var file=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { contract,owner } };
            var key=CovariantInterfaceReturnBridge.DescriptorKey(new TypeNode.Fqn("ObjectSink"),"accept",0,
                new TypeNode[] { obj },boolean,references,_=>false);
            var capabilities=new HashSet<CovariantInterfaceReturnBridge.SourceBridgedSlot>(new CovariantInterfaceReturnBridge.SourceSlotComparer()) {
                new(implementation,key),
            };
            Apply(new[] { file },(_,_,_,_)=>throw new InvalidOperationException("A selected covariant capability materialized a duplicate final slot"),capabilities);
            Require(owner.Methods.Value.Length==1 && ReferenceEquals(owner.Methods.Value[0],implementation),
                "matching covariant source handle did not suppress final allocation");
            var foreign=implementation with { };
            Require(!ReferenceEquals(foreign,implementation) && foreign.Equals(implementation),"reference-identity probe no longer has equal record values");
            capabilities.Clear(); capabilities.Add(new(foreign,key));
            var order=new List<string>();
            BirFunctionDeclaration published=null;
            Apply(new[] { file },(actualFile,actualOwner,method,descriptor)=> {
                Require(ReferenceEquals(actualFile,file) && ReferenceEquals(actualOwner,owner),"bridge publication selected another owner/file");
                if (method!=null)
                {
                    Require(descriptor==null && published==null && owner.Methods.Value.Length==2
                        && ReferenceEquals(owner.Methods.Value[^1],method) && method.PhysicalSlotBridge.Value
                        && method.ClrInterfaceImpls.Value.Length==0,"bridge callback did not observe the exact completed append");
                    published=method; order.Add("method");
                }
                else
                {
                    Require(published!=null && descriptor is BirMethodImpl exact
                        && ReferenceEquals(published.ClrInterfaceImpls.Value.Single(),exact),"descriptor callback preceded its actual attachment");
                    order.Add("descriptor");
                }
            },capabilities);
            Require(order.SequenceEqual(new[] { "method","descriptor" }) && published!=null
                && published.ClrInterfaceImpls.Value.Single().Member.Value=="accept"
                && ReferenceEquals(owner.Methods.Value[0],implementation) && ReferenceEquals(implementation.Body.Value,originalBody),
                "foreign covariant handle suppressed allocation or publication copied the continuing body");
        }

        // A single selected source declaration has two CURRENT physical obligations after Cold.
        foreach (var reverse in new[] { false,true })
        {
            var taskResult=new TypeNode.Fqn("System.Threading.Tasks.Task",new TypeNode[] { obj });
            var continuation=new TypeNode.Fqn("kotlin.coroutines.Continuation",new TypeNode[] { obj });
            var task=Method("NativeRun","source-run",taskResult,obj);
            var cold=Method("NativeRun$dotkt_suspend","source-run|cold",obj,obj,continuation);
            task.KotlinSourceMember="run"; cold.KotlinSourceMember="run";
            task.Abstract=true; cold.Abstract=true; task.Body=default; cold.Body=default;
            task.SuspendSourceParams=new TypeNode[] { obj }; cold.SuspendSourceParams=new TypeNode[] { obj };
            task.SuspendSourceRet=obj; cold.SuspendSourceRet=obj;
            var contract=new BirInterfaceDefinition { Kind="interface", Name="Run", Methods=new[] { task,cold } };
            var taskBody=Method("run","body-run",taskResult,obj);
            var coldBody=Method("run$dotkt_suspend","body-run|cold",obj,obj,continuation);
            taskBody.KotlinSourceMember="run"; coldBody.KotlinSourceMember="run";
            taskBody.SuspendSourceParams=new TypeNode[] { obj }; coldBody.SuspendSourceParams=new TypeNode[] { obj };
            taskBody.SuspendSourceRet=obj; coldBody.SuspendSourceRet=obj;
            taskBody.Overrides=new[] { Edge("Run","run","source-run") };
            coldBody.Overrides=new[] { Edge("Run","run","source-run") };
            coldBody.Overrides.Value[0].PhysicalDeclarationId="source-run|cold";
            var taskOnly=Method("taskOnlyBridge",null,taskResult,obj);
            taskOnly.Generated=true; taskOnly.PhysicalSlotBridge=true; taskOnly.SuspendTaskOnlyBridge=true;
            var owner=new BirClassDefinition { Kind="class",Name="Runner",Interfaces=new TypeNode[] { new TypeNode.Fqn("Run") },
                Methods=new[] { taskBody,coldBody,taskOnly } };
            var first=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { contract } };
            var second=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { owner } };
            Apply(reverse ? new[] { second,first } : new[] { first,second });
            Require(!taskOnly.SuspendTaskOnlyBridge.IsPresent && !taskBody.SuspendTaskOnlyBridge.IsPresent && !coldBody.SuspendTaskOnlyBridge.IsPresent,
                "final-only suspend marker escaped owning stage");
            Require(ReferenceEquals(owner.Methods.Value[0],taskBody) && ReferenceEquals(owner.Methods.Value[1],coldBody),
                "Task/cold source membership reordered");
            Require(taskBody.ClrInterfaceImpls.Value.Single().Member.Value=="NativeRun"
                && coldBody.ClrInterfaceImpls.Value.Single().Member.Value=="NativeRun$dotkt_suspend",
                "Task/cold projections did not retain separate final physical obligations");
        }

        // A selected local property's MethodDef is not replaced by a
        // same-spelled property in a referenced Kotlin assembly.
        {
            var slot=Method("ReadLocal","local-slot",obj);
            slot.Abstract=true; slot.Body=default; slot.PropertyName="value"; slot.PropertyAccessor="get";
            var contract=new BirInterfaceDefinition { Kind="interface",Name="LocalSurface",Methods=new[] { slot } };
            var implementation=Method("ReadBody","local-body",obj);
            implementation.PropertyName="value"; implementation.PropertyAccessor="get";
            var edge=Edge("LocalSurface","value","local-slot"); edge.Kind="getter";
            implementation.Overrides=new[] { edge };
            var owner=new BirClassDefinition { Kind="class",Name="LocalConsumer",Methods=new[] { implementation },
                Interfaces=new TypeNode[] { new TypeNode.Fqn("LocalSurface") } };
            var file=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { contract,owner } };
            var metadata=new ReferenceDotKtMetadata();
            metadata.Declare("LocalSurface",kind:"interface",kotlin:true);
            metadata.Member("LocalSurface",new("LocalSurface","ReadForeign",0,null,true,false,ParamTypeNodes:[],
                ReturnTypeNode:obj,SourcePropertyName:"value",AccessorKind:"get",AssociatedPropertyName:"value"));
            using var namesakes=ReferenceMetadataIndex.DefaultDemandTestIndex(metadata);
            var localTypes=new HashSet<string> { "LocalSurface","LocalConsumer" };
            namesakes.SetLocalEmittedTypes(localTypes);
            ApplyAll([file],_=>false,namesakes,localTypes,
                false,new GenericRepresentationPolicy(new Dictionary<string,string>()),null,null,_=>true);
            var descriptor=owner.Methods.Value.SelectMany(method=>method.ClrInterfaceImpls.OrEmpty()).Single();
            Require(descriptor.Member.Value=="ReadLocal" && descriptor.LocalOverrideTarget=="local-slot",
                "same-spelled referenced accessor displaced the selected local MethodDef");
        }

        // The class-level DIM repair consumes the live exact interface descriptor only AFTER every owner allocates.
        foreach (var reverse in new[] { false,true })
        {
            var getter=Method("get_Source","source-get",obj);
            getter.PropertyName="value"; getter.PropertyAccessor="get"; getter.PropertyAssociation="source-value";
            var namesake=Method("get_Other","other-get",obj);
            namesake.PropertyName="value"; namesake.PropertyAccessor="get"; namesake.PropertyAssociation="other-value";
            var exact=Method("exact-get",null,obj);
            exact.PhysicalSlotBridge=true; exact.ClrInterfaceSlotBridge=true;
            KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(exact,"value","get","source-value");
            exact.ClrInterfaceImpls=new[] { SourceImplDescriptor(new TypeNode.Fqn("Defaults"),"get_Value",0,[],obj,null,false) };
            var contract=new BirInterfaceDefinition { Kind="interface",Name="Defaults",
                Methods=reverse ? new[] { namesake,getter,exact } : new[] { getter,namesake,exact } };
            var ordinary=Method("get_Value","ordinary",obj);
            var owner=new BirClassDefinition { Kind="class",Name="DefaultUser",Methods=new[] { ordinary },
                Interfaces=new TypeNode[] { new TypeNode.Fqn("Defaults") },
                InheritedDefaultAccessors=new[] { new BirInheritedDefaultAccessor {
                    PropertyName="value",PropertyAccessor="get",Params=Array.Empty<TypeNode>(),Ret=obj,
                    Implementation=new BirInheritedImplementation { Owner=new TypeNode.Fqn("Defaults"),Member="value",
                        Kind="getter",Arity=0,DeclarationId="source-get" },
                } } };
            var first=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { contract } };
            var second=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { owner } };
            Apply(reverse ? new[] { second,first } : new[] { first,second });
            var bridge=owner.Methods.Value.Single(method=>method.PhysicalSlotBridge.OrDefault());
            Require(bridge.ClrInterfaceImpls.Value.Single().Member.Value=="get_Value"
                && bridge.KotlinPropertyAccessorCarrier.Value.SourceAssociation.Value=="source-value"
                && bridge.Body.Value.Single() is BirReturn { Value.HasValue:true } returned
                && returned.Value.Value is BirCallInstance call && call.Method.Value=="get_Source" && call.Virtual.Value,
                "inherited DIM property lost exact association, resolved descriptor or selected live target");
            Require(ReferenceEquals(owner.Methods.Value[0],ordinary) && owner.Properties.OrEmpty().Length==0,
                "DIM repair replaced an ordinary body or invented a public property surface");
        }

        // Reserve only the Kotlin iterator provider's physical enumeration slots, using current typed facts.
        var iterator=Method("iterator","bag-iterator",new TypeNode.Fqn("kotlin.collections.Iterator",new TypeNode[] { text }));
        iterator.RetKotlinType=iterator.Ret;
        var bag=new BirClassDefinition { Kind="class",Name="Bag",Methods=new[] { iterator },
            Interfaces=new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IEnumerable",new TypeNode[] { text }),new TypeNode.Fqn(KotlinCollectionIdentitySynthesis.IterableIdentity) },
            IteratorImplementation=new BirInheritedImplementation { Owner=new TypeNode.Fqn("Bag"),Member="iterator",Kind="method",Arity=0,
                TypeParams=Array.Empty<BirTypeParameter>(),DeclarationId="bag-iterator" } };
        var bagFile=new BirFileDeclaration { Types=new IBirTypeDeclaration[] { bag } };
        var inventory=CreateSourceSelection(new[] { bagFile });
        var reservation=ReverseEnumeratorBridgeSynthesis.ReserveSlots(inventory.Definitions["Bag"],inventory.Definitions,references,inventory.Declarations);
        Require(reservation!=null && reservation.Elements.Single() == text,"typed iterator reader lost provider/element selection");
        Require(reservation.Owns(new TypeNode.Fqn("System.Collections.Generic.IEnumerable",new TypeNode[] { text }),"GetEnumerator",0,[],
            new TypeNode.Fqn("System.Collections.Generic.IEnumerator",new TypeNode[] { text }),type=>type,references),"enumerator slot reservation changed");
        DeclarationSignatureIdentity.PhysicalSlotSourceSelfTest();
        Console.WriteLine("[final owning override slots] self-test OK");
    }

    static void SelectedDefaultMethodApplicationSelfTest()
    {
        var scratch = Directory.CreateTempSubdirectory("dotkt-default-application-");
        try
        {
            const string scope = "DefaultApplicationProvider";
            const string owner = "DefaultApplication.Face`1";
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(scope), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(scope);
            var face = module.DefineType(owner,
                TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            var ownerParameter = face.DefineGenericParameters("T").Single();
            var method = face.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                typeof(int), Type.EmptyTypes);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            var bounded = face.DefineMethod("Bounded", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot,
                typeof(void), Type.EmptyTypes);
            bounded.DefineGenericParameters("U").Single().SetBaseTypeConstraint(ownerParameter);
            bounded.GetILGenerator().Emit(OpCodes.Ret);
            // Pick(T) and Pick(string) are different MethodDefs even on Face<string>.
            foreach (var parameter in new Type[] { ownerParameter, typeof(string) })
            {
                var pick = face.DefineMethod("Pick", method.Attributes, typeof(int), [parameter]).GetILGenerator();
                pick.Emit(OpCodes.Ldc_I4_1);
                pick.Emit(OpCodes.Ret);
            }
            var definition = face.CreateType();
            const string viewName = "DefaultApplication.View";
            var view = module.DefineType(viewName, TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            view.AddInterfaceImplementation(definition.MakeGenericType(typeof(string)));
            view.AddInterfaceImplementation(definition.MakeGenericType(typeof(int)));
            view.CreateType();
            var path = Path.Combine(scratch.FullName, scope + ".dll");
            assembly.Save(path);
            using var references = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path]);
            var open = new TypeNode.Fqn(owner) { Assembly = scope };
            var integer = new TypeNode.Fqn("System.Int32");
            var selected = open with { Args = [new TypeNode.Fqn("System.String")] };
            var sibling = open with { Args = [integer] };
            var selectedRead = references.ResolveSelectedType(open).GetMethod("Read");
            var sourceAlias = new TypeNode.Fqn("kotlin.String");
            using (var metadata = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, path], metadataBuild: true))
            {
                var provider = metadata.ResolveSelectedType(open).GetMethod("Bounded");
                var body = ImportedDefaultBodyReference(metadata, null, provider, [sourceAlias], metadataBuild: true);
                var frame = ((TypeNode.Fqn)body.DeclaringType).Args;
                var closedBound = SubstituteParameters(provider.GetGenericArguments()
                    .Select(metadata.SelectedNativeTypeParameter).ToArray(), frame).Single().Constraints.Value.Single();
                if (body.Assembly != scope || frame is not [var argument] || argument != sourceAlias || closedBound != sourceAlias)
                    throw new InvalidOperationException("Reference default body projected a generic bound through a runtime alias");
            }
            var picks = references.ResolveSelectedType(open).GetMethods().Where(m => m.Name == "Pick").ToArray();
            var text = selected.Args.Single();
            var consumer = new BirClassDefinition {
                Name = "DefaultApplication.Picker", Kind = "class", Interfaces = new TypeNode[] { selected },
                Methods = new[] { new BirFunctionDeclaration { Name = "Pick", Vis = "public",
                    Params = new[] { new BirParameter { Type = text } }, Ret = integer } },
                InheritedDefaultMethods = picks.Select(pick => {
                    var id = references.NativeMethodKeyOf(pick);
                    return new BirInheritedDefaultMethod {
                        Member = "Pick", Params = new[] { text }, Ret = integer,
                        Implementation = new BirInheritedImplementation { Owner = open, Member = "Pick", Kind = "method",
                            Arity = 0, TypeParams = Array.Empty<BirTypeParameter>(), NativeMethodKey = id },
                        Overrides = new[] { new BirOverride { Owner = selected, Member = "Pick", Kind = "method", Arity = 0, NativeMethodKey = id } },
                    };
                }).ToArray(),
            };
            ApplyAll([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { consumer } }], _ => false,
                references, new HashSet<string> { consumer.Name.Value },
                false, new GenericRepresentationPolicy(new Dictionary<string, string>()), null, null, _ => true);
            foreach (var pick in picks)
            {
                var bridge = consumer.Methods.Value.Single(body => body.ClrInterfaceImpls.OrEmpty()
                    .Any(slot => slot.SelectedReferenceMethod == pick));
                var call = (BirCallInstance)((BirReturn)bridge.Body.Value.Single()).Value.Value;
                if (bridge.ClrInterfaceImpls.Value.Length != 1 || references.ResolveSelectedMethod(call.MemberRef.Value) != pick)
                    throw new InvalidOperationException("Closed default signatures shared a different open MethodDef");
            }
            var key = references.NativeMethodKeyOf(selectedRead);
            var viewOwner = new TypeNode.Fqn(viewName) { Assembly = scope };
            var direct = new BirOverride { Owner = selected, Member = "Read", Kind = "method", Arity = 0, NativeMethodKey = key };
            var inherited = direct with { Owner = viewOwner, NativeMethodKey = default,
                InheritedTargets = new[] { new BirInheritedOverrideTarget { Owner = selected, NativeMethodKey = key } } };
            var both = inherited with { InheritedTargets = inherited.InheritedTargets.Value.Append(
                new BirInheritedOverrideTarget { Owner = sibling, NativeMethodKey = key }).ToArray() };
            foreach (var interfaces in new[] { new TypeNode[] { viewOwner, sibling }, new TypeNode[] { sibling, viewOwner } })
            foreach (var (overrides, expected) in new[] {
                (new[] { direct }, new[] { selected }), (new[] { inherited }, new[] { selected }),
                (new[] { direct, inherited }, new[] { selected }), (new[] { both }, new[] { selected, sibling }),
            })
            {
                var type = new BirClassDefinition {
                    Name = "DefaultApplication.Consumer", Kind = "class", Interfaces = interfaces,
                    Methods = new[] { new BirFunctionDeclaration { Name = "Read", Vis = "public",
                        Params = Array.Empty<BirParameter>(), Ret = integer } },
                    InheritedDefaultMethods = new[] { new BirInheritedDefaultMethod {
                        Member = "Read", Params = Array.Empty<TypeNode>(), Ret = integer,
                        Implementation = new BirInheritedImplementation { Owner = open, Member = "Read", Kind = "method",
                            Arity = 0, TypeParams = Array.Empty<BirTypeParameter>(), NativeMethodKey = key },
                        Overrides = overrides,
                    } },
                };
                ApplyAll([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { type } }], _ => false,
                    references, new HashSet<string> { type.Name.Value },
                    false, new GenericRepresentationPolicy(new Dictionary<string, string>()), null, null, _ => true);
                var slots = type.Methods.Value.SelectMany(body => body.ClrInterfaceImpls.OrEmpty()).ToArray();
                if (slots.Length != expected.Length
                    || !slots.Select(slot => slot.Owner.Value).ToHashSet().SetEquals(expected))
                    throw new InvalidOperationException("Selected default MethodDef was attached to a sibling interface application");
                foreach (var bridge in type.Methods.Value.Where(body => body.ClrInterfaceImpls.OrEmpty().Length != 0))
                {
                    var declaration = bridge.ClrInterfaceImpls.Value.Single();
                    var calls = new List<BirCallInstance>();
                    bridge.Visit(node => { if (node is BirCallInstance call) calls.Add(call); });
                    var reference = calls.Single().MemberRef.Value;
                    if (declaration.SelectedReferenceMethod != selectedRead ||
                        references.ResolveSelectedMethod(reference) != selectedRead ||
                        !TypeNodeDataEquality.Equal(ClrMemberResolution.ExactDeclaringOwner(reference), declaration.Owner.Value))
                        throw new InvalidOperationException("Selected default forwarding call and MethodImpl disagree");
                }
            }
        }
        finally { scratch.Delete(recursive: true); }
    }
}
