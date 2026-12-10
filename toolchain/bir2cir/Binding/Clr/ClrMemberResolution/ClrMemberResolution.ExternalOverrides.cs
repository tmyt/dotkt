using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// DECLARATION-SIDE external class override binding. A method that implements a CLR base-class slot through an
// explicit base MethodImpl (`clrBaseImpls`) reuses that slot when the selected MethodDef is the same-named, non-final
// virtual with this declaration's parameter structure; CIR then carries the final `override:true` decision and ilemit
// remains a 1:1 emitter. The selected MethodDef is the descriptor's own; nothing is searched for by name. A Kotlin
// `override` that reaches this pass with neither an override edge nor a base MethodImpl lost its selected declaration
// upstream, and fails loudly rather than being re-selected from the base type by name.
static partial class ClrMemberResolution
{
    static void ResolveExternalClassOverrides(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        foreach (var type in root.Types.OrEmpty().OfType<BirClassDefinition>())
        {
            if (type.Kind.OrDefault() != "class"
                || type.Base.OrDefault() is not TypeNode.Fqn baseNode
                || !type.Methods.HasValue)
                continue;

            // ResolveNetType intentionally excludes DotKt-authored dependencies and local types: their Kotlin override
            // edges already select the slot. Only a CLR base class reached through a reference KLIB is decided here.
            var baseType = refs.ResolveNetType(baseNode);
            if (baseType == null || !baseType.IsClass) continue;

            foreach (var method in type.Methods.Value)
            {
                // Pending accessor overrides are already marked Override by
                // DeclarationRename before their exact DOM base-slot binding.
                // This owner changes only otherwise-unbound class declarations.
                if (method.Static.OrDefault() || method.Override.OrDefault()
                    || method.Name.OrDefault() is not string name || !method.Params.HasValue)
                    continue;
                if (method.ClrBaseImpls.OrEmpty().Length == 0)
                {
                    if (method.Mods.OrDefault()?.Override.OrDefault() == true && method.Overrides.OrEmpty().Length == 0)
                        throw new InvalidOperationException(
                            $"bir2cir: override '{type.Name}.{name}' over CLR base '{baseNode.Name}' carries no selected declaration");
                    continue;
                }

                var declared = method.Params.Value.Select((parameter, i) =>
                    parameter?.Type.OrDefault()
                    ?? throw new InvalidOperationException(
                        $"bir2cir: external override '{baseNode.Name}.{name}' param #{i} has an unreadable type node"))
                    .ToList();
                var reused = method.ClrBaseImpls.Value.Where(descriptor =>
                        (descriptor.SelectedReferenceMethod
                            ?? throw new InvalidOperationException(
                                $"bir2cir: base MethodImpl of '{type.Name}.{name}' carries no selected MethodDef"))
                        is { IsVirtual: true, IsFinal: false } selected
                        && selected.Name == name
                        && OverrideMatch(refs, selected.GetParameters(), declared))
                    .Select(descriptor => descriptor.SelectedReferenceMethod).Distinct().ToList();
                if (reused.Count == 0) continue;
                if (reused.Count > 1)
                    throw ClrDeclarationMatching.Malformed(
                        $"external override base={baseNode.Name}.{name}({DescArgs(declared)})", reused);

                method.Override = true;
            }
        }
    }

}
