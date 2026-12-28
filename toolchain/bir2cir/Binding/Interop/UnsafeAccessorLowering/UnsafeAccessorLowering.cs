using DotKt.Bir;

// CLR lexical-access projection. Kotlin declarations keep their source visibility; when ownership lowering places a
// frontend-valid caller in another CLR TypeDef or assembly and direct CLR access is no longer legal, bind an access
// entry before emission. An available UnsafeAccessor encoding uses an extern; a local declaration whose generic
// frame cannot use that encoding forwards inside its declaring host. No original declaration is widened.
//
// kotc carries the accessed declaration's owner/method generic frames in BIR. Re-declare owner parameters on a
// synthesized generic holder and method parameters on the accessor itself, preserving the exact form/index/constraints
// required by .NET 9+'s strict UnsafeAccessor signature matcher. Invalid/old BIR is outside the toolchain contract.
static partial class UnsafeAccessorLowering
{
    static TypeNode SubstituteOwnerSlots(TypeNode type, TypeNode[] args) => SupertypeGraph.SubstOwnerTvs(type, args);

    // Both access passes run on the module's ordered declaration/operand walk,
    // after parallel input decoding has restored input order.
    internal sealed class ModuleNames
    {
        int next;
        string Ordinal() => (++next).ToString(System.Globalization.CultureInfo.InvariantCulture);
        static string Safe(string target) =>
            new((target ?? "member").Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
        internal string Accessor(string target) => $"dotkt$unsafe${Ordinal()}${Safe(target)}";
        internal string SuperForwarder(string target) => $"dotkt$super${Ordinal()}${Safe(target)}";
        internal string Holder() => "dotkt$unsafe$holder$" + Ordinal();
    }
}
