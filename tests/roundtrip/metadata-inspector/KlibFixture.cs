using DotKt.Klib.Metadata;
using KType = DotKt.Klib.Metadata.Type;

// Test view only. Production passes FIR's type tables through unchanged.
internal static class KlibFixture
{
    internal static PackageFragment Read(Stream stream) => Expand(PackageFragment.Parser.ParseFrom(stream));

    internal static PackageFragment Expand(PackageFragment fragment)
    {
        var package = fragment.Package;
        ExpandTable(package.TypeTable, package.Function, package.Property, package.TypeAlias);
        foreach (var klass in fragment.Class)
            ExpandTable(klass.TypeTable, klass.Function, klass.Property, klass.TypeAlias, klass);
        return fragment;
    }

    static void ExpandTable(TypeTable? table, IEnumerable<Function> functions,
        IEnumerable<Property> properties, IEnumerable<TypeAlias> aliases, Class? klass = null)
    {
        if (table == null) return;
        // FIR encodes a declaration's own parameters by name and outer ones
        // by ID. A shared table row can refer to different parameters in two
        // declarations: expand it in the scope of each use.
        IEnumerable<TypeParameter> scope = [];
        KType At(int id)
        {
            var type = table.Type[id].Clone();
            if (type.HasTypeParameterName)
            {
                type.TypeParameter = scope.Single(p => p.Name == type.TypeParameterName).Id;
                type.ClearTypeParameterName();
            }
            if (table.FirstNullable >= 0 && id >= table.FirstNullable) type.Nullable = true;
            foreach (var arg in type.Argument)
                if (arg.HasTypeId) arg.Type = At(arg.TypeId);
            if (type.HasOuterTypeId) type.OuterType = At(type.OuterTypeId);
            if (type.HasAbbreviatedTypeId) type.AbbreviatedType = At(type.AbbreviatedTypeId);
            if (type.HasFlexibleUpperBoundId) type.FlexibleUpperBound = At(type.FlexibleUpperBoundId);
            return type;
        }
        void Bounds(IEnumerable<TypeParameter> parameters)
        {
            scope = parameters;
            foreach (var param in parameters) param.UpperBound.Add(param.UpperBoundId.Select(At));
        }
        void Value(ValueParameter param)
        {
            if (param.HasTypeId) param.Type = At(param.TypeId);
            if (param.HasVarargElementTypeId) param.VarargElementType = At(param.VarargElementTypeId);
        }
        if (klass != null)
        {
            Bounds(klass.TypeParameter);
            klass.Supertype.Add(klass.SupertypeId.Select(At));
            if (klass.HasInlineClassUnderlyingTypeId) klass.InlineClassUnderlyingType = At(klass.InlineClassUnderlyingTypeId);
            foreach (var param in klass.Constructor.SelectMany(ctor => ctor.ValueParameter)) Value(param);
        }
        foreach (var function in functions)
        {
            Bounds(function.TypeParameter);
            if (function.HasReturnTypeId) function.ReturnType = At(function.ReturnTypeId);
            if (function.HasReceiverTypeId) function.ReceiverType = At(function.ReceiverTypeId);
            if (function.HasCompanionExtensionReceiverTypeId) function.CompanionExtensionReceiverType = At(function.CompanionExtensionReceiverTypeId);
            foreach (var param in function.ValueParameter.Concat(function.ContextParameter)) Value(param);
        }
        foreach (var prop in properties)
        {
            Bounds(prop.TypeParameter);
            if (prop.HasReturnTypeId) prop.ReturnType = At(prop.ReturnTypeId);
            if (prop.HasReceiverTypeId) prop.ReceiverType = At(prop.ReceiverTypeId);
            if (prop.HasCompanionExtensionReceiverTypeId) prop.CompanionExtensionReceiverType = At(prop.CompanionExtensionReceiverTypeId);
            if (prop.SetterValueParameter != null) Value(prop.SetterValueParameter);
            foreach (var param in prop.ContextParameter) Value(param);
        }
        foreach (var alias in aliases)
        {
            Bounds(alias.TypeParameter);
            if (alias.HasUnderlyingTypeId) alias.UnderlyingType = At(alias.UnderlyingTypeId);
            if (alias.HasExpandedTypeId) alias.ExpandedType = At(alias.ExpandedTypeId);
        }
    }
}
