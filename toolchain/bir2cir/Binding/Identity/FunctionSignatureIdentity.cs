using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Function value storage is uniform; declaration identity still distinguishes
// the pre-carrier signature. This fact describes a CLR signature, never a value.
static class FunctionSignatureIdentity
{
    internal const string Key = "functionSignatureType";
    internal const string CallKey = "functionCallSignature";

    // A nominal modifier identifies a CLR signature, not its Kotlin parameter.
    // Selection and owner-dependence must still see the pre-erasure type.
    internal static TypeNode SelectionType(TypeNode kotlinType, TypeNode discriminator) =>
        discriminator == null ? null : kotlinType ?? discriminator;

    internal static void Capture(BirGraphValue root)
    {
        void Parameters(OptionalField<BirParameter[]> parameters, bool generic)
        {
            foreach (var parameter in parameters.OrEmpty())
            {
                var signature = parameter.FunctionSignatureType.OrDefault() ?? parameter.Type.OrDefault();
                if (!FunctionValueRepresentation.ContainsOrdinaryFunction(signature)) continue;
                // A generic dispatch stub can fail to load even a closed Func
                // TypeSpec in modopt. Keep an open declaration discriminator,
                // including for overloads introduced by a different owner.
                parameter.FunctionSignatureType = (generic || FunctionValueRepresentation.ContainsWideFunction(signature))
                    && parameter.NominalParameterSignatureIdentity.HasValue
                    ? parameter.NominalParameterSignatureIdentity.Value : BirGraphValue.CopyType(signature);
            }
        }
        void Declarations(OptionalField<BirFunctionDeclaration[]> methods, OptionalField<BirConstructor[]> constructors,
            bool genericOwner = false)
        {
            foreach (var method in methods.OrEmpty())
                Parameters(method.Params, genericOwner || method.TypeParams.OrEmpty().Length != 0);
            foreach (var constructor in constructors.OrEmpty()) Parameters(constructor.Params, false);
        }
        void Owner(IBirTypeDeclaration owner) => Declarations(owner.Methods, owner.Ctors, owner.TypeParams.OrEmpty().Length != 0);
        if (root is BirFileDeclaration file)
        {
            Declarations(file.Methods, default);
            foreach (var owner in file.Types.OrEmpty()) Owner(owner);
        }
        else if (root is IBirTypeDeclaration owner) Owner(owner);
    }

    internal static TypeNode SignatureType(BirParameter parameter) => SignatureType(
        parameter.Type.OrDefault(), parameter.FunctionSignatureType.OrDefault());

    internal static TypeNode SignatureType(TypeNode type, TypeNode discriminator) => type == null
        ? throw new InvalidOperationException("A physical declaration parameter has no type")
        : discriminator != null ? new TypeNode.Mod(false, DeclarationType(discriminator), type) : BirGraphValue.CopyType(type);

    // A signature is allocated in its declaration's open frame, before owner/method substitution.
    // Closing a value-returning T at Unit must retain Func<T,T>, not choose Action<Unit> again.
    // This describes only the signature discriminator; ordinary function values keep their shared carrier.
    internal static TypeNode DeclarationType(TypeNode type) => type switch
    {
        TypeNode.Fqn { Name: FunctionPointerVocabulary.Pointer } => type,
        TypeNode.Fn fn when BirTypeLowering.IsWideFunction(fn) => fn,
        TypeNode.Fn { Suspend: false } fn => BirTypeLowering.PhysicalDelegate(
            DeclarationType(BirTypeLowering.DelegateReturnSlot(fn)),
            fn.Params.Select(DeclarationType).ToArray(),
            fn.Recv == null ? null : DeclarationType(fn.Recv), fn.Clr)
            with { Ctx = fn.Ctx?.Select(DeclarationType).ToArray() },
        TypeNode.Fn fn => fn with {
            Ret = DeclarationType(fn.Ret), Params = fn.Params.Select(DeclarationType).ToArray(),
            Recv = fn.Recv == null ? null : DeclarationType(fn.Recv),
            Ctx = fn.Ctx?.Select(DeclarationType).ToArray(),
        },
        TypeNode.Fqn { Args: { } args } named => named with { Args = args.Select(DeclarationType).ToArray() },
        TypeNode.Array array => array with { Elem = DeclarationType(array.Elem) },
        TypeNode.Nullable nullable => nullable with { Of = DeclarationType(nullable.Of) },
        TypeNode.Oblivious oblivious => oblivious with { Of = DeclarationType(oblivious.Of) },
        TypeNode.ByRef byRef => byRef with { Of = DeclarationType(byRef.Of) },
        TypeNode.Ptr pointer => pointer with { Of = DeclarationType(pointer.Of) },
        TypeNode.Mod modifier => modifier with { M = DeclarationType(modifier.M), Of = DeclarationType(modifier.Of) },
        _ => type,
    };

    internal static void SelfTest()
    {
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var variable = new TypeNode.Tv("type", 0);
        var open = new TypeNode.Fn(false, variable, new TypeNode[] { variable });
        var closed = SupertypeGraph.SubstOwnerTvs(DeclarationType(open), new TypeNode[] { unit });
        if (closed is not TypeNode.Fn { Clr: "System.Func" } function || function.Ret != unit
            || function.Params.Single() != unit
            || DeclarationType(open with { Ret = unit }) is not TypeNode.Fn {
                Clr: "System.Action", Ret: TypeNode.Fqn { Name: "void" } }
            || DeclarationType(closed) != closed)
            throw new InvalidOperationException("Function signature allocation was repeated after owner substitution");
        var nested = new TypeNode.Mod(false, new TypeNode.Fqn("Probe.Marker"),
            new TypeNode.Array(new TypeNode.Fqn("Probe.Box", new TypeNode[] { open })));
        if (DeclarationType(nested) is not TypeNode.Mod {
                Of: TypeNode.Array { Elem: TypeNode.Fqn { Args: [TypeNode.Fn { Clr: "System.Func" }] } } })
            throw new InvalidOperationException("Nested function signature allocation lost its declaration frame");
        var carrier = new TypeNode.Fqn("System.Object");
        var parameter = new BirParameter { Name = "callback", Type = carrier,
            FunctionSignatureType = open };
        var call = new BirCallStatic { Method = "invoke", FunctionCallSignature = new TypeNode[] { open } };
        var typed = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "probe", Params = new[] { parameter }, Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } },
        } } };
        Complete(typed);
        var signature = parameter.Type.Value;
        Complete(typed);
        if (parameter.FunctionSignatureType.IsPresent || call.FunctionCallSignature.IsPresent
            || signature is not TypeNode.Mod { Req: false, M: TypeNode.Fn { Clr: "System.Func" } discriminator } modifier
            || modifier.Of != carrier || discriminator.Ret != variable || discriminator.Params.Single() != variable
            || !ReferenceEquals(parameter.Type.Value, signature))
            throw new InvalidOperationException("Owning function signature completion lost its declaration discriminator");
        Console.WriteLine("[function signature identity] self-test OK (open Func, concrete Action, nested and idempotent)");
    }

    internal static void Complete(BirGraphValue root)
    {
        root.Visit(value => {
            switch (value)
            {
                case BirCallStatic call: call.FunctionCallSignature = default; break;
                case BirCallInstance call: call.FunctionCallSignature = default; break;
                case BirConstrainedCall call: call.FunctionCallSignature = default; break;
                case BirParameter { FunctionSignatureType.HasValue: true } parameter:
                    parameter.Type = new TypeNode.Mod(false,
                        DeclarationType(parameter.FunctionSignatureType.Value), parameter.Type.Value);
                    parameter.FunctionSignatureType = default;
                    break;
            }
        });
    }

}
