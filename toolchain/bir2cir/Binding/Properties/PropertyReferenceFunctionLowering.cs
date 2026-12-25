using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A Kotlin property reference is simultaneously a KProperty value and a FunctionN value. BIR keeps that meaning as
// an ordinary generated KProperty construction plus the transient `propertyFunction.iface` fact. A CLR delegate is
// not an interface and the generated KProperty class cannot physically implement it, so a construction or typed
// KProperty value that fills a function-typed SLOT needs a forwarding closure. That representation decision belongs
// here, never in kotc.
//
// Suspend lambdas return through an erased continuation; the typed use selects a reversible function view.
// A physical slot is a field/local initializer or write, a typed return, a
// call/constructor/delegate argument, an array initializer/write (including vararg packs), or either arm of a value
// join. Transparent valueBlock/cond/cast/array containers propagate the same target to their values. The forwarding
// class captures the KProperty through its declared interface and invokes that interface, so no generated-name,
// physical-layout, or method-body inference is involved.
static partial class PropertyReferenceFunctionLowering
{
    sealed class Context(OptionalField<string> owner)
    {
        public readonly OptionalField<string> Owner = owner;
        public TypeNode Ret;
        public readonly Dictionary<BirLocalBinding, TypeNode> Locals = new();
    }


    static TypeNode Substitute(TypeNode type, TypeNode[] ownerArgs, TypeNode[] methodArgs) =>
        TypedExecutableFrames.SubstituteType(type, methodArgs, methodArgs.Length, ownerArgs, typeScope: true);


    static TypeNode.Fn FunctionTarget(TypeNode type)
    {
        while (type is TypeNode.Nullable nullable) type = nullable.Of;
        while (type is TypeNode.Oblivious oblivious) type = oblivious.Of;
        return type as TypeNode.Fn;
    }

    static TypeNode ArrayTarget(TypeNode type)
    {
        while (type is TypeNode.Nullable nullable) type = nullable.Of;
        while (type is TypeNode.Oblivious oblivious) type = oblivious.Of;
        return (type as TypeNode.Array)?.Elem;
    }


    static bool MentionsTypeVariable(TypeNode type) => type switch
    {
        TypeNode.Tv => true,
        TypeNode.Fqn { Args: { } args } => args.Any(MentionsTypeVariable),
        TypeNode.Projection p => MentionsTypeVariable(p.Of),
        TypeNode.Nullable n => MentionsTypeVariable(n.Of),
        TypeNode.Oblivious o => MentionsTypeVariable(o.Of),
        TypeNode.Array a => MentionsTypeVariable(a.Elem),
        TypeNode.ByRef b => MentionsTypeVariable(b.Of),
        TypeNode.Ptr p => MentionsTypeVariable(p.Of),
        TypeNode.Mod m => MentionsTypeVariable(m.M) || MentionsTypeVariable(m.Of),
        TypeNode.Fn fn => MentionsTypeVariable(fn.Ret) || fn.DelegateParams.Any(MentionsTypeVariable),
        _ => false,
    };

}
