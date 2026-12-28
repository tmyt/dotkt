using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The CLR generic frame of a nested TypeDef is the captured enclosing prefix followed by the declaration's own
// parameters. TypeOwnershipLowering separates those two representation facts so dll2klib can recover Kotlin's own
// arity, but every later pass that resolves !N slots or constructs the physical owner must use the complete frame.
static class TypeParameterFrame
{

    internal static IEnumerable<BirTypeParameter> Declarations(IBirTypeDeclaration type) =>
        type.CapturedTypeParams.OrEmpty().Concat(type.TypeParams.OrEmpty());

    public static int Count(JsonObject type) => Count((type?["capturedTypeParams"] as JsonArray)?.Count ?? 0,
        (type?["typeParams"] as JsonArray)?.Count ?? 0);

    internal static int Count(IBirTypeDeclaration type) => Count(type.CapturedTypeParams.OrEmpty().Length, type.TypeParams.OrEmpty().Length);

    static int Count(int captured, int declared) => captured + declared;

    internal static BirTypeParameter[] CloneDeclarations(IBirTypeDeclaration type) =>
        Declarations(type).Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
}
