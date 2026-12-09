#pragma warning disable CS0436 // These public test TypeDefs intentionally share framework names.
namespace System.Reflection
{
    public sealed class MethodBase;
    public sealed class FieldInfo;
    public sealed class MethodInfo;
    public sealed class ConstructorInfo;
}

namespace expressionquote
{
    public static class HandleNamesake
    {
        public static System.Reflection.MethodBase Create() => new();
        public static bool IsOwn(System.Reflection.MethodBase value) => value is not null;
    }
}
