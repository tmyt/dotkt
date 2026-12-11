using System;
using System.Collections.Generic;
using DotKt.Toolchain;

sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex DefaultDemandTestIndex(ReferenceDotKtMetadata metadata, IReadOnlyList<string> references = null,
        bool metadataBuild = false) => new(
        new List<ReferenceAssembly> { new("default-demand.dll", "default-demand", "1", metadata) },
        ManagedReferenceCatalog.Create(references ?? Array.Empty<string>(), "bir2cir"), metadataBuild: metadataBuild);
}
