using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A CLR property access (clrPropGet/clrPropSet) carries the accessor MethodDef
// selected where the access is created: its native key and the TypeDef that
// declares it. A compiler-authored access (a TaskCompletionSource's Task, an
// awaiter's IsCompleted, a stdlib @ClrProperty binding's named CLR property)
// makes that one initial selection, through Authored, on the owner it names.
// Every later consumer decodes the carried accessor; none looks a property,
// accessor or field up by its name, and an access with no selection fails.
static partial class ClrMemberResolution
{
    // Record the producer's selection on a freshly authored property access.
    static void AuthoredPropertyAccessor(ReferenceMetadataIndex refs, BirPropertyGet read)
    {
        var accessor = SelectAuthoredPropertyAccessor(refs, read.Type.OrDefault(), read.Name.OrDefault(),
            write: false, read.Static.OrDefault());
        read.NativeMethodKey = refs.NativeMethodKeyOf(accessor);
        read.NativeDeclaringOwner = SelectedAccessorOwner(refs, accessor);
    }

    static void AuthoredPropertyAccessor(ReferenceMetadataIndex refs, BirPropertySet write)
    {
        var accessor = SelectAuthoredPropertyAccessor(refs, write.Type.OrDefault(), write.Name.OrDefault(),
            write: true, write.Static.OrDefault());
        write.NativeMethodKey = refs.NativeMethodKeyOf(accessor);
        write.NativeDeclaringOwner = SelectedAccessorOwner(refs, accessor);
    }

    // The open TypeDef that declares a selected accessor, scoped to its assembly.
    internal static TypeNode.Fqn SelectedAccessorOwner(ReferenceMetadataIndex refs, MethodInfo accessor)
    {
        var definition = ClrDeclarationMatching.SafeDef(accessor.DeclaringType);
        return ReferenceMetadataIndex.ClrDefinitionType(definition) with {
            Assembly = refs.LinkAssemblyName(definition.Assembly.GetName().Name) };
    }

    // The initial selection: the named non-indexed Property row on the owner it
    // names, nearest class level first. A nearer field of that name hides the
    // property (it is not an accessor); interface rows are used only after the
    // class levels, and more than one surviving accessor is ambiguous.
    static MethodInfo SelectAuthoredPropertyAccessor(ReferenceMetadataIndex refs, TypeNode owner, string name,
        bool write, bool isStatic)
    {
        if (string.IsNullOrEmpty(name))
            throw new InvalidOperationException("bir2cir: authored CLR property access names no property");
        var provider = AuthoredProvider(refs, PhysicalBindingOwner(refs, owner), $"property '{name}'");
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
            | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        MethodInfo Declared(Type type)
        {
            var rows = ClrDeclarationMatching.SafeDef(type).GetProperties(flags)
                .Where(property => property.Name == name && property.GetIndexParameters().Length == 0)
                .Select(property => write ? property.GetSetMethod(nonPublic: true) : property.GetGetMethod(nonPublic: true))
                .Where(method => method != null && IsPublicOrProtected(method)).ToList();
            return rows.Count <= 1 ? rows.SingleOrDefault() : throw new InvalidOperationException(
                $"bir2cir: authored CLR property '{type.FullName}.{name}' has {rows.Count} accessors");
        }
        for (var level = provider; level != null; level = level.BaseType)
        {
            if (Declared(level) is { } own) return own;
            if (ClrDeclarationMatching.SafeDef(level).GetField(name, flags) is { } hiding && (hiding.IsPublic || hiding.IsFamily || hiding.IsFamilyOrAssembly))
                throw new InvalidOperationException($"bir2cir: authored CLR property '{provider.FullName}.{name}' is hidden by the field on '{level.FullName}'");
        }
        if (!isStatic)
        {
            var hits = ClrDeclarationMatching.MostDerived(ClrDeclarationMatching.SafeInterfaces(provider).Select(Declared)
                .Where(method => method != null).GroupBy(method => (method.Module, method.MetadataToken))
                .Select(group => group.First()).ToList());
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1)
                throw new InvalidOperationException($"bir2cir: authored CLR property '{provider.FullName}.{name}' is ambiguous across {hits.Count} interfaces");
        }
        throw new InvalidOperationException($"bir2cir: authored CLR property '{provider.FullName}.{name}' declares no "
            + (write ? "setter" : "getter"));
    }

    // Decode the accessor a property access carries. Its declaring TypeDef is
    // part of the selection: a `new` property on a derived type has the same
    // signature as the one it hides.
    internal static MethodInfo SelectedPropertyAccessor(ReferenceMetadataIndex refs, TypeNode declaringOwner, string key,
        bool isStatic, string site)
    {
        if (key == null || declaringOwner is not TypeNode.Fqn declaring)
            throw new InvalidOperationException($"bir2cir: CLR property access '{site}' carries no selected accessor; "
                + "its producer must record the accessor it selected");
        var definition = ResolveOwnerType(declaring, refs) ?? throw new InvalidOperationException(
            $"bir2cir: the selected accessor owner '{declaring.Name}' of '{site}' does not resolve");
        return ClrDeclarationMatching.MethodForNativeKey(refs, definition, 0, !isStatic, key, declaredOnly: true);
    }

    // The accessor a still-unbound property access names, or the one it is
    // already linked to.
    internal static MethodInfo SelectedPropertyAccessor(ReferenceMetadataIndex refs, BirPropertyGet read) =>
        read.MemberRef.OrDefault() is { } linked ? LinkedAccessor(refs, linked)
            : SelectedPropertyAccessor(refs, read.NativeDeclaringOwner.OrDefault(), read.NativeMethodKey.OrDefault(),
                read.Static.OrDefault(), PropertySite(read.Type.OrDefault(), read.Name.OrDefault()));

    internal static MethodInfo SelectedPropertyAccessor(ReferenceMetadataIndex refs, BirPropertySet write) =>
        write.MemberRef.OrDefault() is { } linked ? LinkedAccessor(refs, linked)
            : SelectedPropertyAccessor(refs, write.NativeDeclaringOwner.OrDefault(), write.NativeMethodKey.OrDefault(),
                write.Static.OrDefault(), PropertySite(write.Type.OrDefault(), write.Name.OrDefault()));

    static MethodInfo LinkedAccessor(ReferenceMetadataIndex refs, BirMemberReference linked) =>
        refs.ResolveSelectedMethod(linked) ?? throw new InvalidOperationException(
            $"bir2cir: the linked CLR accessor '{linked.Name.OrDefault()}' is not declared by its selected owner");

    static string PropertySite(TypeNode owner, string name) => ((owner as TypeNode.Fqn)?.Name ?? "?") + "." + (name ?? "?");

    // The linked rendering of a carried accessor on the access's receiver owner.
    static NativeStorageSelection SelectedNativePropertyStorage(IReadOnlySet<string> bindingLocalTypes,
        ReferenceMetadataIndex bindingReferences, TypeNode owner, TypeNode declaringOwner, string key, string name,
        bool write, bool isStatic, bool superCall)
    {
        if (owner is not TypeNode.Fqn ownerFqn)
            throw new InvalidOperationException($"bir2cir: clrProp{(write ? "Set" : "Get")} owner is not a .NET FQN slot ({TypeNode.ToJson(owner)})");
        var accessor = SelectedPropertyAccessor(bindingReferences, declaringOwner, key, isStatic, PropertySite(owner, name));
        var open = ResolveOwnerType(ownerFqn, refs: bindingReferences) ?? throw new InvalidOperationException(
            $"bir2cir: clrProp{(write ? "Set" : "Get")} owner '{ownerFqn.Name}' does not resolve to a .NET type");
        var reference = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, accessor,
            MemberRefNode.Kinds.PropertyAccessor, open, ownerFqn.Args);
        return new(NativeAccessorReceiver(open, accessor, ownerFqn, reference), "accessor", reference.Name, reference,
            isStatic ? null : Dispatch(accessor, open, superCall), write);
    }
}
