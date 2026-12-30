using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DotKt.Build;

public sealed partial class CompilerSession
{
    // Only the SDK can choose the build output. A plan may also be prepared
    // without a preceding build (or for a two-project instrumentation graph).
    // In that case the caller still needs an initial compilation.
    /// <summary>Open the matching Debug generation as a private lease, without
    /// starting the compiler. Returns null if the SDK has no up-to-date build
    /// or the captured source revision differs from its Portable PDB.</summary>
    public CompilationArtifacts? OpenInitialGeneration(SourceRevision revision, CancellationToken cancellation = default)
    {
        if (revision.Owner != this) throw new ArgumentException("Revision belongs to another plan.", nameof(revision));
        ObjectDisposedException.ThrowIf(closing, this);
        if (plan.InitialAssembly is not { } assembly || plan.Module.PortablePdbPath is not { } symbols) return null;
        cancellation.ThrowIfCancellationRequested();
        var owned = Directory.CreateTempSubdirectory("dotkt-initial-").FullName;
        try
        {
            var module = ModuleAt(owned, []) with { ReferenceAssemblyPath = null, CirExportDirectory = null, CirOutputsManifest = null };
            Directory.CreateDirectory(module.OutputDirectory);
            var dll = Path.Combine(module.OutputDirectory, plan.Backend.AssemblyName + ".dll");
            Directory.CreateDirectory(Path.GetDirectoryName(module.PortablePdbPath!)!);
            File.Copy(assembly, dll);
            File.Copy(symbols, module.PortablePdbPath!);
            var image = ReadInitialImage(dll, module.PortablePdbPath!, revision);
            if (image == null || !revision.IsCurrent()) return null;
            if (!IsPlanCurrent(cancellation)) throw new InvalidOperationException(CompilationStatus.PlanChanged.ToString());
            var result = new CompilationArtifacts(owned, plan.Backend.AssemblyName, module, WithPolicy(image), revision);
            owned = null;
            return result;
        }
        finally { if (owned != null) Directory.Delete(owned, recursive: true); }
    }

    EditImage? ReadInitialImage(string dll, string symbols, SourceRevision revision)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var metadata = pe.GetMetadataReader();
        var mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        if (mvid != plan.InitialModuleId)
            throw new InvalidOperationException("The Debug output changed after launch preparation. Prepare a new plan.");
        using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(symbols));
        var pdb = provider.GetMetadataReader();
        var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
        var entry = pe.ReadDebugDirectory().Single(d => d.IsPortableCodeView);
        var codeView = pe.ReadCodeViewDebugDirectoryData(entry);
        if (codeView.Guid != id.Guid || entry.Stamp != id.Stamp || codeView.Age != 1 ||
            pdb.MethodDebugInformation.Count != metadata.MethodDefinitions.Count)
            throw new InvalidDataException("The Debug assembly and Portable PDB do not match.");

        var checksums = revision.CaptureChecksums().ToBuilder();
        if (checksums.Count == 0) return null;
        foreach (var handle in pdb.Documents)
        {
            var doc = pdb.GetDocument(handle);
            if (doc.Hash.IsNil) continue;
            var path = Path.GetFullPath(pdb.GetString(doc.Name));
            if (checksums.TryGetValue(path, out var expected) &&
                expected == Convert.ToHexString(pdb.GetBlobBytes(doc.Hash)))
                checksums.Remove(path);
        }
        if (checksums.Count != 0) return null;
        var image = EditImageFile.Read(pdb, mvid);
        return revision.Matches(image.Documents) ? image : null;
    }

    EditImage WithPolicy(EditImage image) => image with
    {
        StructuralEdits = !plan.HasSdkCompilerArguments ? StructuralEditPolicy.Unsupported :
            plan.Adapter?.Boundary != null ? StructuralEditPolicy.Grouped :
            plan.CompilerPlugins.Count == 0 ? StructuralEditPolicy.NoPlugins : StructuralEditPolicy.Unsupported
    };
}
