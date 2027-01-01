// The link file binds an SDK's private declaration image to exactly one
// runtime image. AssemblyVersion is intentionally shared across releases.
internal readonly record struct StdlibImagePair(Guid Reference, Guid Runtime)
{
    internal void Write(BinaryWriter output)
    {
        output.Write(Reference.ToByteArray());
        output.Write(Runtime.ToByteArray());
    }

    internal static StdlibImagePair Read(BinaryReader input) =>
        new(new Guid(input.ReadBytes(16)), new Guid(input.ReadBytes(16)));
}
