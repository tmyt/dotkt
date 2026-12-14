namespace System
{
    public sealed class Array { public int Marker => 17; }
}

namespace ScopeCase
{
    public static class ArrayNamesake
    {
        public static System.Array Create() => new();
        public static int Read(System.Array value) => value.Marker;
    }
}
