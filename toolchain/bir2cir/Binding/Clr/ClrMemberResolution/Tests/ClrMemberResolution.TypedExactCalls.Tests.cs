using System.Reflection;
using System.Reflection.Emit;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    internal static void TypedExactCallSelfTest()
    {
        static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Typed exact CLR calls: " + reason); }
        static int Occurrences(BirGraphValue root, BirGraphValue target)
        {
            var count = 0;
            root.Visit(node => { if (ReferenceEquals(node, target)) count++; });
            return count;
        }
        {
            var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
            var text = new TypeNode.Fqn("System.String");
            var obj = new TypeNode.Fqn("System.Object");
            var integer = new TypeNode.Fqn("System.Int32");
            var definingAssembly = typeof(object).Assembly.GetName().Name;

            var concat = typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(object), typeof(object) })!;
            var left = new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("left") };
            var right = new BirConstant { Type = obj, Value = new BirLiteral.NullLiteral() };
            IBirExpression[] arguments = { left, right };
            var staticPlan = PlanExactDispatch(null, refs, concat, text, isStatic: true);
            Require(staticPlan.Name == "Concat" && staticPlan.Result == text
                && staticPlan.Arguments.SequenceEqual(new TypeNode[] { obj, obj })
                && staticPlan.Reference.ReturnType == text && staticPlan.Visibility == null
                && staticPlan.OwnerParameters == null, "static plan changed its selected physical signature");
            var call = ExactStaticCall(null, refs, concat, text, arguments);
            var reference = call.MemberRef.Value;
            Require(call.Owner.Value == (((TypeNode.Fqn)text) with { Assembly = definingAssembly })
                && !call.OwnerType.IsPresent && call.Method.Value == "Concat"
                && call.Virtual.HasValue && !call.Virtual.Value
                && call.Ret.Value == text && call.Sty.Value == text
                && call.Sig.Value.SequenceEqual(new TypeNode[] { obj, obj })
                && reference.Kind.Value == MemberRefNode.Kinds.Method && reference.Name.Value == "Concat"
                && reference.Assembly.Value == definingAssembly && reference.GenericArity.Value == 0
                && reference.CallingConvention.Value == MemberRefNode.Static && reference.DeclaringType.Value == text
                && reference.ReturnType.Value == text && reference.ParameterTypes.Value.SequenceEqual(new TypeNode[] { obj, obj })
                && !call.MemberVisibility.IsPresent && !call.MemberOwnerTypeParams.IsPresent
                && !call.MemberReturnType.IsPresent && !call.ArgTypes.IsPresent && !call.DeclarationId.IsPresent,
                "public static call lost its exact MemberRef, bound flag or optional presence");
            Require(call.Args.Value is [BirCast first, BirCast second] && first.Type.Value == obj && second.Type.Value == obj
                && !ReferenceEquals(first.E.Value, left) && !ReferenceEquals(second.E.Value, right)
                && ((BirGraphValue)first.E.Value).StructurallyEquals(left) && ((BirGraphValue)second.E.Value).StructurallyEquals(right)
                && ReferenceEquals(arguments[0], left) && ReferenceEquals(arguments[1], right)
                && !ReferenceEquals(call.Args.Value, arguments) && !ReferenceEquals(call.Sig.Value, reference.ParameterTypes.Value),
                "exact arguments were moved, reordered or shared instead of independently cloned/cast");

            var item = typeof(List<>).GetProperty("Item")!.GetMethod!;
            var owner = new TypeNode.Fqn("System.Collections.Generic.List`1", new TypeNode[] { text });
            IBirExpression receiver = new BirNew { Type = owner, Args = Array.Empty<IBirExpression>() };
            IBirExpression index = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) };
            var instancePlan = PlanExactDispatch(null, refs, item, owner, isStatic: false);
            Require(instancePlan.Result == text && instancePlan.Reference.ReturnType == new TypeNode.Tv("type", 0)
                && instancePlan.Arguments.SequenceEqual(new TypeNode[] { integer })
                && instancePlan.Reference.DeclaringType == owner && instancePlan.Visibility == null,
                "generic owner's closed result was confused with its open MemberRef return");
            var instance = ExactInstanceCall(null, refs, item, owner, receiver, new[] { index });
            var itemReference = instance.MemberRef.Value;
            var scopedOwner = owner with { Assembly = definingAssembly };
            Require(instance.OwnerType.Value == scopedOwner && instance.Method.Value == "get_Item" && instance.Virtual.Value
                && instance.Ret.Value == text && instance.Sty.Value == text
                && instance.ResultTypeStamp == text && itemReference.ReturnType.Value == new TypeNode.Tv("type", 0)
                && itemReference.DeclaringType.Value == owner && itemReference.Kind.Value == MemberRefNode.Kinds.Method
                && itemReference.Name.Value == "get_Item" && itemReference.Assembly.Value == definingAssembly
                && itemReference.CallingConvention.Value == MemberRefNode.Instance && itemReference.GenericArity.Value == 0
                && itemReference.ParameterTypes.Value.SequenceEqual(new TypeNode[] { integer })
                && instance.Sig.Value.SequenceEqual(new TypeNode[] { integer })
                && instance.Recv.Value is BirCast receiverCast && receiverCast.Type.Value == scopedOwner
                && ReferenceEquals(receiverCast.E.Value, receiver) && Occurrences(instance, (BirGraphValue)receiver) == 1
                && instance.Args.Value is [BirCast indexCast] && indexCast.Type.Value == integer
                && !ReferenceEquals(indexCast.E.Value, index) && ((BirGraphValue)indexCast.E.Value).StructurallyEquals((BirGraphValue)index)
                && !instance.MemberVisibility.IsPresent && !instance.MemberOwnerTypeParams.IsPresent && !instance.MemberReturnType.IsPresent
                && !instance.ArgTypes.IsPresent && !instance.DeclarationId.IsPresent,
                "instance renderer lost receiver-once, open signature or the already-closed result/stamp");
            var closedItem = typeof(List<string>).GetProperty("Item")!.GetMethod!;
            var closedPlan = PlanExactDispatch(null, refs, closedItem, owner, isStatic: false);
            Require(closedPlan.Result == text && closedPlan.Reference.ReturnType == new TypeNode.Tv("type", 0),
                "a reflected closed MethodDef was substituted twice or leaked its closed signature into the MemberRef");

            var clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var protectedPlan = PlanExactDispatch(null, refs, clone, obj, isStatic: false);
            Require(protectedPlan.Visibility == "protected" && protectedPlan.OwnerParameters == null
                && protectedPlan.Result == obj && protectedPlan.Reference.ReturnType == obj,
                "protected nongeneric access plan acquired inferred owner parameters or return facts");
            IBirExpression self = new BirThis();
            IBirExpression other = new BirNew { Type = obj, Args = Array.Empty<IBirExpression>() };
            var thisCall = ExactInstanceCall(null, refs, clone, obj, self, Array.Empty<IBirExpression>());
            var otherCall = ExactInstanceCall(null, refs, clone, obj, other, Array.Empty<IBirExpression>());
            var scopedObject = ((TypeNode.Fqn)obj) with { Assembly = definingAssembly };
            foreach (var protectedCall in new[] { thisCall, otherCall })
                Require(protectedCall.MemberVisibility.Value == "protected"
                    && protectedCall.MemberOwnerTypeParams.IsPresent && protectedCall.MemberOwnerTypeParams.IsNull
                    && protectedCall.MemberReturnType.Value == obj && protectedCall.Ret.Value == obj && protectedCall.Sty.Value == obj
                    && protectedCall.Sig.HasValue && protectedCall.Sig.Value.Length == 0
                    && protectedCall.Args.HasValue && protectedCall.Args.Value.Length == 0
                    && protectedCall.Virtual.Value
                    && protectedCall.OwnerType.Value == scopedObject && protectedCall.Method.Value == "MemberwiseClone"
                    && protectedCall.MemberRef.Value.Kind.Value == MemberRefNode.Kinds.Method
                    && protectedCall.MemberRef.Value.Assembly.Value == definingAssembly
                    && protectedCall.MemberRef.Value.DeclaringType.Value == obj
                    && protectedCall.MemberRef.Value.CallingConvention.Value == MemberRefNode.Instance
                    && protectedCall.MemberRef.Value.GenericArity.Value == 0
                    && protectedCall.MemberRef.Value.Name.Value == "MemberwiseClone"
                    && protectedCall.MemberRef.Value.ParameterTypes.Value.Length == 0
                    && protectedCall.MemberRef.Value.ReturnType.Value == obj && !protectedCall.ArgTypes.IsPresent
                    && !protectedCall.DeclarationId.IsPresent,
                    "protected access metadata lost explicit null/empty presence, signature or result");
            Require(thisCall.Recv.Value is BirThis && !ReferenceEquals(thisCall.Recv.Value, self)
                && Occurrences(thisCall, (BirGraphValue)self) == 0
                && otherCall.Recv.Value is BirCast otherCast && otherCast.Type.Value == scopedObject
                && ReferenceEquals(otherCast.E.Value, other) && Occurrences(otherCall, (BirGraphValue)other) == 1,
                "protected this must remain lexical while a non-this receiver is cast exactly once");
        }
        var scratch = Directory.CreateTempSubdirectory("dotkt-delegate-owner-");
        try
        {
            var core = typeof(object).Assembly;
            var decoy = new PersistedAssemblyBuilder(new AssemblyName("DelegateNamesake"), core);
            var module = decoy.DefineDynamicModule("DelegateNamesake");
            module.DefineType("System.Delegate", TypeAttributes.Public).CreateType();
            module.DefineType("System.MulticastDelegate", TypeAttributes.Public).CreateType();
            const string collection = "System.Collections.Generic.IReadOnlyCollection";
            var unsuffixed = module.DefineType(collection, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Interface);
            unsuffixed.DefineGenericParameters("T");
            unsuffixed.CreateType();
            var namesake = Path.Combine(scratch.FullName, "DelegateNamesake.dll");
            decoy.Save(namesake);
            var left = new BirLocal { Binding = new BirLocalBinding() };
            var right = new BirLocal { Binding = new BirLocalBinding() };
            using var baseline = ReferenceMetadataIndex.Build([core.Location]);
            using var withNamesake = ReferenceMetadataIndex.Build([namesake, core.Location]);
            foreach (var name in new[] { "System.Delegate", "System.MulticastDelegate" })
            {
                var selected = new TypeNode.Fqn(name) { Assembly = core.GetName().Name };
                Require(withNamesake.IsClrDelegate(selected, includeDelegateBase: true)
                    && !withNamesake.IsClrDelegate(selected with { Assembly = "DelegateNamesake" }, includeDelegateBase: true),
                    "a function view must distinguish the core delegate base from a foreign namesake");
            }
            var cast = new BirCast { Type = new TypeNode.Fqn(collection, [new TypeNode.Nullable(new TypeNode.Fqn("System.Int32"))])
                { Assembly = "DelegateNamesake" }, E = left };
            BottomCollectionNativeViews.CaptureNullableTargets(withNamesake, cast, _ => true);
            Require(!cast.ExactNativeCollectionTarget.IsPresent, "an unsuffixed TypeDef became a platform collection");
            withNamesake.SetLocalEmittedTypes(new HashSet<string> { collection });
            var localCast = new BirCast { Type = new TypeNode.Fqn(collection, [new TypeNode.Nullable(new TypeNode.Fqn("System.Int32"))]), E = left };
            BottomCollectionNativeViews.CaptureNullableTargets(withNamesake, localCast, _ => true);
            Require(!localCast.ExactNativeCollectionTarget.IsPresent, "a local namesake became a platform collection");
            var expected = DelegateTargetEquals(null, baseline, left, right);
            var actual = DelegateTargetEquals(null, withNamesake, left, right);
            Require(actual.MemberRef.Value.StructurallyEquals(expected.MemberRef.Value)
                && actual.MemberRef.Value.Assembly.Value == core.GetName().Name
                && actual.MemberRef.Value.DeclaringType.Value is TypeNode.Fqn { Name: "System.Delegate" }
                && ReferenceEquals(actual.Recv.Value, left)
                && ReferenceEquals(actual.Args.Value.Single(), right),
                "the compiler-authored delegate target comparison changed with a same-named CLR type");
            withNamesake.WithFixtureReference("ProjectedDelegateNamesake", new ReferenceDotKtMetadata()
                .Declare("N.Host+Action", kotlin: true, sourceName: "System.Action"));
            Require(withNamesake.IsClrDelegate(new TypeNode.Fqn("System.Action") { Assembly = core.GetName().Name }),
                "a selected delegate read a namesake's unscoped physical-name mapping");

            string WriteOwner(string assembly, string parameter, GenericParameterAttributes constraint)
            {
                var image = new PersistedAssemblyBuilder(new AssemblyName(assembly), core);
                var owner = image.DefineDynamicModule(assembly).DefineType("N.ProtectedBox`1", TypeAttributes.Public);
                owner.DefineGenericParameters(parameter)[0].SetGenericParameterAttributes(constraint);
                owner.DefineMethod("Probe", MethodAttributes.Family, typeof(void), Type.EmptyTypes)
                    .GetILGenerator().Emit(OpCodes.Ret);
                owner.CreateType();
                var path = Path.Combine(scratch.FullName, assembly + ".dll");
                image.Save(path);
                return path;
            }
            var first = WriteOwner("SelectedProtectedOwner", "Selected",
                GenericParameterAttributes.ReferenceTypeConstraint);
            var decoyOwner = WriteOwner("OtherProtectedOwner", "Other", GenericParameterAttributes.None);
            using var owners = ReferenceMetadataIndex.Build([decoyOwner, first, core.Location]);
            var exactOwner = new TypeNode.Fqn("N.ProtectedBox`1", [new TypeNode.Fqn("System.String")]) {
                Assembly = "SelectedProtectedOwner",
            };
            var selectedMethod = owners.ResolveSelectedType(exactOwner).GetMethod("Probe", BindingFlags.Instance | BindingFlags.NonPublic);
            var plan = PlanExactDispatch(null, owners, selectedMethod, exactOwner, isStatic: false);
            Require(plan.Reference.Assembly == "SelectedProtectedOwner"
                && plan.OwnerParameters is [{ Name.Value: "Selected" }],
                "a protected method's owner parameter rows came from a different declaration");
        }
        finally { scratch.Delete(recursive: true); }
        Console.WriteLine("[typed exact CLR calls] self-test OK (real MethodDefs, open/closed signatures, argument copies, receiver-once, protected metadata and exact optional presence)");
    }
}
