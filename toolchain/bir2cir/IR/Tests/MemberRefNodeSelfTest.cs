#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotKt.Bir;

/// <summary>
/// Round-trip self-test of the shared MemberRefNode contract: Read(Write(node)) == node for every kind, the
/// canonical byte form, and each completeness invariant refusing its own malformed shape. Called by the same
/// throwaway harness as <see cref="TypeNodeSelfTest"/>.
/// </summary>
public static class MemberRefNodeSelfTest
{
    public static void Run()
    {
        var cases = new (MemberRefNode node, string json)[]
        {
            // A static method on a non-generic external type.
            (new MemberRefNode(MemberRefNode.Kinds.Method, "System.Runtime",
                    new TypeNode.Fqn("System.Math"), "Abs", 0,
                    new TypeNode.Fqn("System.Int32"), MemberRefNode.Static,
                    new TypeNode[] { new TypeNode.Fqn("System.Int32") }),
                "{\"kind\":\"method\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.Math\"},\"name\":\"Abs\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"callingConvention\":\"static\",\"parameterTypes\":[{\"t\":\"fqn\",\"name\":\"System.Int32\"}]}"),
            // An instance method DECLARED on a constructed generic owner: the parameter is the owner's own
            // positional type variable, and the instantiation lives on declaringType.args.
            (new MemberRefNode(MemberRefNode.Kinds.Method, "System.Collections",
                    new TypeNode.Fqn("System.Collections.Generic.List`1",
                        new TypeNode[] { new TypeNode.Fqn("System.String") }),
                    "Add", 0, MemberRefNode.Void, MemberRefNode.Instance,
                    new TypeNode[] { new TypeNode.Tv("type", 0) }),
                "{\"kind\":\"method\",\"assembly\":\"System.Collections\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.Collections.Generic.List\\u00601\",\"args\":[{\"t\":\"fqn\",\"name\":\"System.String\"}]},\"name\":\"Add\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"void\"},\"callingConvention\":\"instance\",\"parameterTypes\":[{\"t\":\"tv\",\"scope\":\"type\",\"i\":0}]}"),
            // A generic METHOD: its own parameter space is `method`-scoped and its arity is stated.
            (new MemberRefNode(MemberRefNode.Kinds.Method, "System.Runtime",
                    new TypeNode.Fqn("System.Array"), "Empty", 1,
                    new TypeNode.Array(new TypeNode.Tv("method", 0)), MemberRefNode.Static,
                    System.Array.Empty<TypeNode>()),
                "{\"kind\":\"method\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.Array\"},\"name\":\"Empty\",\"genericArity\":1,\"returnType\":{\"t\":\"array\",\"elem\":{\"t\":\"tv\",\"scope\":\"method\",\"i\":0}},\"callingConvention\":\"static\",\"parameterTypes\":[]}"),
            // A constructor.
            (new MemberRefNode(MemberRefNode.Kinds.Ctor, "System.Runtime",
                    new TypeNode.Fqn("System.Object"), MemberRefNode.CtorName, 0,
                    MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()),
                "{\"kind\":\"ctor\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.Object\"},\"name\":\".ctor\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"void\"},\"callingConvention\":\"instance\",\"parameterTypes\":[]}"),
            // A field: no calling convention, no parameters, and the declared FIELD type as the return.
            (new MemberRefNode(MemberRefNode.Kinds.Field, "System.Runtime",
                    new TypeNode.Fqn("System.Int32"), "MaxValue", 0,
                    new TypeNode.Fqn("System.Int32")),
                "{\"kind\":\"field\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.Int32\"},\"name\":\"MaxValue\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"System.Int32\"}}"),
            // A property accessor carrying a modreq'd by-ref return — the shape that has no other spelling.
            (new MemberRefNode(MemberRefNode.Kinds.PropertyAccessor, "System.Runtime",
                    new TypeNode.Fqn("System.ReadOnlySpan`1", new TypeNode[] { new TypeNode.Fqn("System.Byte") }),
                    "get_Item", 0,
                    new TypeNode.Mod(true, new TypeNode.Fqn("System.Runtime.InteropServices.InAttribute"),
                        new TypeNode.ByRef(new TypeNode.Tv("type", 0))),
                    MemberRefNode.Instance,
                    new TypeNode[] { new TypeNode.Fqn("System.Int32") }),
                "{\"kind\":\"propertyAccessor\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.ReadOnlySpan\\u00601\",\"args\":[{\"t\":\"fqn\",\"name\":\"System.Byte\"}]},\"name\":\"get_Item\",\"genericArity\":0,\"returnType\":{\"t\":\"mod\",\"req\":true,\"m\":{\"t\":\"fqn\",\"name\":\"System.Runtime.InteropServices.InAttribute\"},\"of\":{\"t\":\"byRef\",\"of\":{\"t\":\"tv\",\"scope\":\"type\",\"i\":0}}},\"callingConvention\":\"instance\",\"parameterTypes\":[{\"t\":\"fqn\",\"name\":\"System.Int32\"}]}"),
            // An event accessor.
            (new MemberRefNode(MemberRefNode.Kinds.EventAccessor, "System.Runtime",
                    new TypeNode.Fqn("System.AppDomain"), "add_UnhandledException", 0,
                    MemberRefNode.Void, MemberRefNode.Instance,
                    new TypeNode[] { new TypeNode.Fqn("System.UnhandledExceptionEventHandler") }),
                "{\"kind\":\"eventAccessor\",\"assembly\":\"System.Runtime\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"System.AppDomain\"},\"name\":\"add_UnhandledException\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"void\"},\"callingConvention\":\"instance\",\"parameterTypes\":[{\"t\":\"fqn\",\"name\":\"System.UnhandledExceptionEventHandler\"}]}"),
        };

        foreach (var (node, json) in cases)
        {
            string got = node.ToJson();
            if (got != json)
                throw new Exception($"[C# MemberRefNode] Write mismatch:\n  expected {json}\n  got      {got}");
            if (MemberRefNode.Parse(json) != node)
                throw new Exception($"[C# MemberRefNode] Read mismatch for {json}");
            if (MemberRefNode.Parse(node.ToJson()) != node)
                throw new Exception($"[C# MemberRefNode] round-trip mismatch for {json}");
            if (node.Describe().Length == 0)
                throw new Exception("[C# MemberRefNode] Describe produced nothing");
        }

        // Two members that differ ONLY in a way a flat descriptor would lose must stay distinguishable.
        var listAdd = cases[1].node;
        if (listAdd == listAdd with { DeclaringType = new TypeNode.Fqn("System.Collections.Generic.List`1",
                new TypeNode[] { new TypeNode.Fqn("System.Int32") }) })
            throw new Exception("[C# MemberRefNode] owner instantiation must participate in identity");
        if (listAdd == listAdd with { ReturnType = new TypeNode.Fqn("System.Int32") })
            throw new Exception("[C# MemberRefNode] return type must participate in identity");
        if (listAdd == listAdd with { Assembly = "System.Runtime" })
            throw new Exception("[C# MemberRefNode] defining assembly must participate in identity");

        // Every completeness invariant refuses its own malformed shape (an incomplete reference must never
        // reach a reader, because a reader that tolerates one is a reader that guesses).
        Refuse("unknown kind", () => new MemberRefNode("accessor", "A", new TypeNode.Fqn("T"), "m", 0,
            MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        Refuse("empty assembly", () => new MemberRefNode(MemberRefNode.Kinds.Method, "", new TypeNode.Fqn("T"), "m", 0,
            MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        Refuse("non-fqn declaringType", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Tv("type", 0), "m", 0, MemberRefNode.Void, MemberRefNode.Instance,
            System.Array.Empty<TypeNode>()).Validate());
        Refuse("method without parameterTypes", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("T"), "m", 0, MemberRefNode.Void, MemberRefNode.Instance).Validate());
        Refuse("method without callingConvention", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("T"), "m", 0, MemberRefNode.Void, null, System.Array.Empty<TypeNode>()).Validate());
        Refuse("field with a parameter vector", () => new MemberRefNode(MemberRefNode.Kinds.Field, "A",
            new TypeNode.Fqn("T"), "f", 0, MemberRefNode.Void, null, System.Array.Empty<TypeNode>()).Validate());
        Refuse("generic arity on a field", () => new MemberRefNode(MemberRefNode.Kinds.Field, "A",
            new TypeNode.Fqn("T"), "f", 1, MemberRefNode.Void).Validate());
        Refuse("misnamed ctor", () => new MemberRefNode(MemberRefNode.Kinds.Ctor, "A", new TypeNode.Fqn("T"),
            "New", 0, MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        Refuse("static ctor reference", () => new MemberRefNode(MemberRefNode.Kinds.Ctor, "A", new TypeNode.Fqn("T"),
            MemberRefNode.CtorName, 0, MemberRefNode.Void, MemberRefNode.Static,
            System.Array.Empty<TypeNode>()).Validate());
        Refuse("ctor returning a value", () => new MemberRefNode(MemberRefNode.Kinds.Ctor, "A", new TypeNode.Fqn("T"),
            MemberRefNode.CtorName, 0, new TypeNode.Fqn("T"), MemberRefNode.Instance,
            System.Array.Empty<TypeNode>()).Validate());
        Refuse("`.ctor` under a non-ctor kind", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("T"), MemberRefNode.CtorName, 0, MemberRefNode.Void, MemberRefNode.Instance,
            System.Array.Empty<TypeNode>()).Validate());
        Refuse("an empty declaring-args list", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("T", System.Array.Empty<TypeNode>()), "m", 0, MemberRefNode.Void,
            MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        // A non-nested declarer's name states its own arity, so any other argument count names an instantiation
        // that type cannot have. Nested arity requires the resolved TypeDef and is checked by bir2cir's producer.
        Refuse("too few declaring args", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("Owner`2", new TypeNode[] { new TypeNode.Fqn("System.Int32") }), "m", 0,
            MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        Refuse("args on a non-generic declarer", () => new MemberRefNode(MemberRefNode.Kinds.Method, "A",
            new TypeNode.Fqn("T", new TypeNode[] { new TypeNode.Fqn("System.Int32") }), "m", 0,
            MemberRefNode.Void, MemberRefNode.Instance, System.Array.Empty<TypeNode>()).Validate());
        if (MemberRefNode.ArityOfName("Owner`2") != 2 || MemberRefNode.ArityOfName("Plain") != 0)
            throw new Exception("[C# MemberRefNode] non-nested metadata arity must be read from the name");
        // A vararg member is a different member, not an unrepresentable one.
        new MemberRefNode(MemberRefNode.Kinds.Method, "A", new TypeNode.Fqn("T"), "m", 0, MemberRefNode.Void,
            MemberRefNode.VarargStatic, System.Array.Empty<TypeNode>()).Validate();

        // Explicit null is a malformed current memberRef, not an omitted optional field.
        Refuse("an explicitly null required field", () => MemberRefNode.Parse(
            "{\"kind\":\"method\",\"assembly\":\"A\",\"declaringType\":null,\"name\":\"m\"," +
            "\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"void\"}," +
            "\"callingConvention\":\"static\",\"parameterTypes\":[]}"));
        Refuse("an explicitly null calling convention", () => MemberRefNode.Parse(
            "{\"kind\":\"method\",\"assembly\":\"A\",\"declaringType\":{\"t\":\"fqn\",\"name\":\"T\"}," +
            "\"name\":\"m\",\"genericArity\":0,\"returnType\":{\"t\":\"fqn\",\"name\":\"void\"}," +
            "\"callingConvention\":null,\"parameterTypes\":[]}"));

        Console.WriteLine($"[C# MemberRefNode] self-test OK ({cases.Length} fixture cases + identity + 17 refusals)");
    }

    static void Refuse(string what, Action act)
    {
        try { act(); }
        catch (FormatException) { return; }
        throw new Exception($"[C# MemberRefNode] expected a FormatException for {what}");
    }
}
