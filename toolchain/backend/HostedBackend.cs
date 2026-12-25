using DotKt.Cir;
using DotKt.Toolchain;

namespace DotKt.Build;

public static class HostedBackend
{
    public static string[] Run(BackendRequest request, Action<BackendDiagnostic> report, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        IReadOnlyList<(string OutputName, CirFileDeclaration Model)> cir;
        try
        {
            // With no sources there is no BIR module to lower. Emission must still replace the old image.
            cir = request.BirInputs.Length == 0 ? [] : Bir2Cir.Lower(request.BirInputs.Select(ReadInput),
                new BirLoweringOptions
                {
                    CompileReferences = request.CompileReferences,
                    Release = request.Release,
                    ReflectionRestricted = request.ReflectionRestricted,
                    Diagnostic = d => report(new(d.Kind == BirLoweringDiagnosticKind.Warning
                        ? BackendDiagnosticKind.Warning : BackendDiagnosticKind.Information, d.Message, d.Code)),
                });
        }
        catch (BirLoweringException ex)
        {
            report(new(BackendDiagnosticKind.Error, ex.Message, ex.Code, ex.File, ex.Line, ex.Column));
            return [];
        }

        cancellation.ThrowIfCancellationRequested();
        // The previous SDK passed a glob of CIR paths, ordered case-insensitively by basename.
        // Keep this driver ordering for deterministic emission; the names never select declarations.
        var files = cir.OrderBy(file => file.OutputName, StringComparer.OrdinalIgnoreCase).ToArray();
        IlEmit.Emit(files, new IlEmitOptions
        {
            OutputDirectory = request.OutputDirectory,
            AssemblyName = request.AssemblyName,
            CompileReferences = request.CompileReferences,
            RuntimeReferences = request.RuntimeReferences,
            TargetFrameworkMoniker = request.TargetFrameworkMoniker,
            TargetPlatform = request.TargetPlatform,
            SupportedOsPlatform = request.SupportedOsPlatform,
            TargetRid = request.TargetRid,
            RidGraphPath = request.RidGraphPath,
            AssemblyOptionsPath = request.AssemblyOptionsPath,
            ReferenceAssemblyPath = request.ReferenceAssemblyPath,
            PortablePdbPath = request.PortablePdbPath,
            JitDebugging = request.JitDebugging,
            Diagnostic = d => report(new(d.Kind == IlEmitDiagnosticKind.Warning
                ? BackendDiagnosticKind.Warning : BackendDiagnosticKind.Information, d.Message)),
        });
        cancellation.ThrowIfCancellationRequested();
        return request.CirFormat == null ? [] : Export(files, request, cancellation);

        BirBuffer ReadInput(string path)
        {
            cancellation.ThrowIfCancellationRequested();
            return BirBuffer.Read(path);
        }
    }

    static string[] Export((string OutputName, CirFileDeclaration Model)[] files, BackendRequest request,
        CancellationToken cancellation)
    {
        var format = request.CirFormat switch
        {
            "json" => CirFileFormat.Json,
            "msgpack" => CirFileFormat.MessagePack,
            _ => throw new ArgumentException($"Unknown CIR export format '{request.CirFormat}'."),
        };
        var directory = Path.GetFullPath(request.CirExportDirectory
            ?? throw new ArgumentException("A CIR export directory is required when exporting CIR."));
        var manifest = request.CirOutputsManifest
            ?? throw new ArgumentException("A CIR outputs manifest is required when exporting CIR.");
        var paths = files.Select(file =>
        {
            var name = file.OutputName;
            if (name != Path.GetFileName(name) || name.Contains('\r') || name.Contains('\n') ||
                !name.EndsWith(".cir.json", StringComparison.Ordinal))
                throw new InvalidDataException($"Invalid CIR export name '{name}'.");
            return Path.Combine(directory, format == CirFileFormat.Json ? name : name[..^".json".Length] + ".msgpack");
        }).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new InvalidDataException("Multiple outputs have the same CIR export name.");
        foreach (var path in paths)
            if (File.Exists(path)) throw new IOException($"CIR export would overwrite untracked file '{path}'.");

        cancellation.ThrowIfCancellationRequested();
        // Own exact paths before writing. A cancellation after returning, but before any subsequent
        // MSBuild target runs, can then still clean every file on retry.
        AtomicFile.WriteAllText(manifest, string.Concat(paths.Select(path => path + "\n")));
        if (paths.Length > 0) Directory.CreateDirectory(directory);
        for (var i = 0; i < files.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            CirFileCodec.Write(paths[i], files[i].Model, format);
        }
        cancellation.ThrowIfCancellationRequested();
        return paths;
    }
}
