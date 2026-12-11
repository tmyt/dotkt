using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    internal static void LiteralFieldValueSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Typed reference literal: " + message); }
        var refs = Build(new[] { typeof(object).Assembly.Location });
        // Every read starts from the FieldDef its producer selected, exactly as ConstFieldLowering does.
        FieldInfo Selected(Type owner, string name)
        {
            var native = owner.GetField(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            var reference = BirMemberReference.FromPhysical(ClrMemberReferences.MetadataDeclaration(refs, native,
                new TypeNode.Fqn(owner.FullName)));
            return refs.ResolveSelectedField(reference, isStatic: true)
                ?? throw new InvalidOperationException("Typed reference literal: selected FieldDef did not resolve");
        }
        // MetadataLoadContext types retain the existing TypeNodeOf FQN here;
        // this reader does not perform the later CLR shorthand lowering.
        Require(refs.ReadLiteralFieldValue(Selected(typeof(int), nameof(int.MaxValue))) is BirConstant integer
            && integer.Type.Value == new TypeNode.Fqn("System.Int32")
            && integer.Value.Value == new BirLiteral.IntegerLiteral(int.MaxValue),
            "real Constant-table reader lost the physical scalar type/value");
        Require(refs.ReadLiteralFieldValue(Selected(typeof(string), nameof(string.Empty))) == null,
            "initonly storage was read as a literal");
        BirLiteral Scalar(Type owner, string name) =>
            ((BirConstant)refs.ReadLiteralFieldValue(Selected(owner, name))).Value.Value;
        Require(Scalar(typeof(uint), nameof(uint.MaxValue)) == new BirLiteral.IntegerLiteral(-1)
            && Scalar(typeof(ulong), nameof(ulong.MaxValue)) == new BirLiteral.IntegerLiteral(-1)
            && Scalar(typeof(char), nameof(char.MaxValue)) == new BirLiteral.IntegerLiteral(char.MaxValue),
            "unsigned widths or char normalization changed");
        // A selection whose recorded signature names no FieldDef on its declaring type is not re-found by name.
        var mismatched = BirMemberReference.FromPhysical(ClrMemberReferences.MetadataDeclaration(refs,
            typeof(int).GetField(nameof(int.MaxValue)), new TypeNode.Fqn("System.Int32")));
        mismatched.ReturnType = new TypeNode.Fqn("System.Int64");
        Require(refs.ResolveSelectedField(mismatched, isStatic: true) == null, "a mismatched field signature selected a namesake");
        var nan32 = unchecked((int)0xffc00001);
        var nan64 = unchecked((long)0xfff8000000000001);
        Require(LiteralValue(-0.0f) == new Float32Literal(unchecked((int)0x80000000))
            && LiteralValue(-0.0d) == new Float64Literal(long.MinValue)
            && LiteralValue(BitConverter.Int32BitsToSingle(nan32)) == new Float32Literal(nan32)
            && LiteralValue(BitConverter.Int64BitsToDouble(nan64)) == new Float64Literal(nan64)
            && LiteralValue((sbyte)-7) == new BirLiteral.IntegerLiteral(-7)
            && LiteralValue((ushort)65535) == new BirLiteral.IntegerLiteral(65535)
            && LiteralValue(false) == new BirLiteral.BooleanLiteral(false), "raw scalar flags, signed zero or NaN bits changed");
        const string utf16 = "\ud800A\udfff";
        Require(LiteralValue(utf16) == new BirLiteral.TextLiteral(utf16)
            && LiteralText.Read(LiteralValueNode(utf16)) == utf16,
            "the shared actual leaf renderer lost UTF-16 code units");
    }
}
