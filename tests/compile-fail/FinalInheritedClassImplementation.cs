#nullable enable
namespace FinalInheritedClassImplementation;

public interface ILookup { string Lookup(string key); }

public class LookupBase
{
    public string Lookup(string? input) => input ?? "base";
}

public class Joined : LookupBase, ILookup { }
