using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Candidate PE rows, previous PE rows and live runtime tokens are three
// different spaces. A retired slot is never allocated a second time.
internal sealed class DefinitionLedger
{
    internal static readonly TableIndex[] Tables =
        [TableIndex.TypeDef, TableIndex.Field, TableIndex.MethodDef, TableIndex.Param, TableIndex.Property,
            TableIndex.GenericParam, TableIndex.GenericParamConstraint, TableIndex.InterfaceImpl, TableIndex.CustomAttribute];

    readonly Dictionary<EntityHandle, EntityHandle> live = [];
    readonly Dictionary<EntityHandle, EntityHandle> prior = [];
    readonly Dictionary<EntityHandle, EntityHandle> added = [];
    readonly HashSet<EntityHandle> retired = [];
    readonly HashSet<EntityHandle> selected = [];
    readonly Dictionary<TableIndex, int> counts;
    readonly Dictionary<MethodDefinitionHandle, string> methodNames = [];
    readonly Dictionary<TypeDefinitionHandle, EntityHandle> propertyMaps = [];
    readonly Dictionary<PropertyDefinitionHandle, GeneratedCache> addedCaches = [];

    internal IReadOnlyDictionary<EntityHandle, EntityHandle> Added => added;
    internal EntityHandle Translate(EntityHandle definition) => live.GetValueOrDefault(definition, definition);
    internal EntityHandle Previous(EntityHandle definition) => prior[definition];
    internal int Count(TableIndex table) => counts[table];
    internal int LiveRowCount(TableIndex table, int other) => counts.GetValueOrDefault(table, other);
    internal bool IsSelected(EntityHandle handle) => selected.Contains(handle);
    internal void RememberName(MethodDefinitionHandle method, string name) => methodNames[method] = name;
    internal string MethodName(MetadataReader reader, MethodDefinitionHandle method) =>
        methodNames.TryGetValue(method, out string? name) ? name : reader.GetString(reader.GetMethodDefinition(method).Name);
    internal IReadOnlyDictionary<PropertyDefinitionHandle, GeneratedCache> AddedCaches => addedCaches;
    internal int RetiredProperties { get; }
    internal EntityHandle PropertyMap(TypeDefinitionHandle owner) => propertyMaps[owner];

    internal DefinitionLedger(MetadataReader reader)
    {
        counts = Tables.Concat([TableIndex.NestedClass, TableIndex.MethodSemantics]).ToDictionary(table => table, reader.GetTableRowCount);
        int row = 0;
        foreach (var owner in reader.GetTypesWithProperties())
            propertyMaps.Add(owner, MetadataTokens.EntityHandle(TableIndex.PropertyMap, ++row));
    }

    internal DefinitionLedger(ModuleSnapshot previous, MetadataReader reader, EditCorrespondence match)
    {
        var old = previous.Definitions;
        counts = new(old.counts);
        var used = new HashSet<EntityHandle>();
        foreach (var (token, oldToken) in match.CandidateToPrevious)
        {
            var handle = MetadataTokens.EntityHandle(token);
            var before = MetadataTokens.EntityHandle(oldToken);
            if (handle.Kind != before.Kind || !used.Add(before))
                throw new UnsupportedEdit("Two generated definitions claim the same live slot.");
            selected.Add(handle);
            Bind(handle, before);
        }

        foreach (var token in match.RemovedDefinitions)
        {
            var before = MetadataTokens.EntityHandle(token);
            if (used.Contains(before)) throw new UnsupportedEdit("A retained definition cannot be retired.");
            retired.Add(before);
            IncludeChildren(previous.Reader, before, retired);
        }
        var incoming = match.AddedDefinitions.Select(MetadataTokens.EntityHandle).ToHashSet();
        var fields = new HashSet<FieldDefinitionHandle>();
        foreach (var (getterToken, fieldToken) in match.GeneratedStorage)
        {
            var getter = MetadataTokens.EntityHandle(getterToken);
            var field = MetadataTokens.EntityHandle(fieldToken);
            if (getter.IsNil || getter.Kind != HandleKind.MethodDefinition || field.IsNil || field.Kind != HandleKind.FieldDefinition ||
                !incoming.Contains(getter) || !incoming.Contains(field) || !fields.Add((FieldDefinitionHandle)field))
                throw GeneratedCache.Reject();
            var cache = GeneratedCache.Require(reader, (MethodDefinitionHandle)getter, (FieldDefinitionHandle)field);
            if (incoming.Contains(cache.Owner) || !incoming.Add(cache.Property) || !addedCaches.TryAdd(cache.Property, cache))
                throw GeneratedCache.Reject();
        }
        foreach (var property in previous.Reader.PropertyDefinitions)
        {
            var accessors = previous.Reader.GetPropertyDefinition(property).GetAccessors();
            if (!retired.Contains(accessors.Getter)) continue;
            if (!GeneratedCache.OnlyGetter(accessors)) throw Unknown(TableIndex.MethodSemantics);
            retired.Add(property);
            RetiredProperties++;
        }
        counts[TableIndex.MethodSemantics] = checked(counts[TableIndex.MethodSemantics] + addedCaches.Count);
        foreach (var handle in incoming.ToArray())
        {
            if (prior.ContainsKey(handle)) throw new UnsupportedEdit("A retained definition cannot be added.");
            IncludeChildren(reader, handle, incoming);
        }
        foreach (var handle in incoming.OrderBy(h => MetadataTokens.GetToken(h)))
        {
            MetadataTokens.TryGetTableIndex(handle.Kind, out var table);
            var target = MetadataTokens.EntityHandle(table, checked(++counts[table]));
            added.Add(handle, target);
            live.Add(handle, target);
            selected.Add(handle);
            if (handle.Kind == HandleKind.TypeDefinition &&
                !reader.GetTypeDefinition((TypeDefinitionHandle)handle).GetDeclaringType().IsNil)
                counts[TableIndex.NestedClass]++;
        }

        // Untouched rows are compared by FixedLayout in order after removing
        // independently identified additions and retirements. These pairs are
        // NOT edit identities: they cannot authorize a replacement operand.
        foreach (var table in new[] { TableIndex.TypeDef, TableIndex.Field, TableIndex.MethodDef }) BindRemaining(table);

        // Generic rows follow their already paired owners, not the order in
        // which owner definitions happened to be emitted. Only fresh/retired
        // types can bring or take their own parameters and constraints.
        int boundParameters = 0, boundConstraints = 0, boundInterfaces = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            if (added.ContainsKey(handle)) continue;
            var type = reader.GetTypeDefinition(handle);
            BindGenericParameters(handle, type.GetGenericParameters());
            // Adding a type can shift every subsequent InterfaceImpl row. The
            // retained owner and its ordered interface list must stay identical.
            var interfaces = type.GetInterfaceImplementations();
            var earlier = previous.Reader.GetTypeDefinition((TypeDefinitionHandle)prior[handle]).GetInterfaceImplementations();
            if (interfaces.Count != earlier.Count) throw Unknown(TableIndex.InterfaceImpl);
            foreach (var (x, y) in interfaces.Zip(earlier)) Bind(x, y);
            boundInterfaces += interfaces.Count;
        }
        CheckCoverage(TableIndex.InterfaceImpl, HandleKind.InterfaceImplementation, boundInterfaces);

        var previousOwners = new HashSet<TypeDefinitionHandle>();
        foreach (var owner in reader.GetTypesWithProperties())
        {
            if (!prior.TryGetValue(owner, out var oldOwnerRow) ||
                !old.propertyMaps.TryGetValue((TypeDefinitionHandle)oldOwnerRow, out var liveMap) ||
                !previousOwners.Add((TypeDefinitionHandle)oldOwnerRow)) throw Unknown(TableIndex.PropertyMap);
            propertyMaps.Add(owner, liveMap);
            using var rest = previous.Reader.GetTypeDefinition((TypeDefinitionHandle)oldOwnerRow).GetProperties()
                .Where(p => !retired.Contains(p)).GetEnumerator();
            foreach (var property in reader.GetTypeDefinition(owner).GetProperties())
            {
                if (added.ContainsKey(property)) continue;
                if (!rest.MoveNext()) throw Unknown(TableIndex.Property);
                Bind(property, rest.Current);
            }
            if (rest.MoveNext()) throw Unknown(TableIndex.Property);
        }
        if (previousOwners.Count != old.propertyMaps.Count) throw Unknown(TableIndex.PropertyMap);

        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (added.ContainsKey(handle)) continue;
            BindGenericParameters(handle, method.GetGenericParameters());
            var before = (MethodDefinitionHandle)prior[handle];
            if (old.methodNames.TryGetValue(before, out string? name)) methodNames.Add(handle, name);
            var parameters = method.GetParameters();
            var earlier = previous.Reader.GetMethodDefinition(before).GetParameters();
            if (parameters.Count != earlier.Count) throw Unknown(TableIndex.Param);
            foreach (var (x, y) in parameters.Zip(earlier)) Bind(x, y);
        }
        CheckCoverage(TableIndex.GenericParam, HandleKind.GenericParameter, boundParameters);
        CheckCoverage(TableIndex.GenericParamConstraint, HandleKind.GenericParameterConstraint, boundConstraints);

        var byParent = previous.Reader.CustomAttributes
            .Where(h => !retired.Contains(previous.Reader.GetCustomAttribute(h).Parent))
            .GroupBy(h => previous.Reader.GetCustomAttribute(h).Parent)
            .ToDictionary(g => g.Key, g => new Queue<CustomAttributeHandle>(g));
        foreach (var h in reader.CustomAttributes.OrderBy(h => CodedIndex.HasCustomAttribute(Translate(reader.GetCustomAttribute(h).Parent))))
        {
            var parent = reader.GetCustomAttribute(h).Parent;
            if (added.ContainsKey(parent))
                live.Add(h, MetadataTokens.CustomAttributeHandle(checked(++counts[TableIndex.CustomAttribute])));
            else if (byParent.TryGetValue(prior.GetValueOrDefault(parent, parent), out var queue) && queue.TryDequeue(out var attr))
                Bind(h, attr);
            else throw Unknown(TableIndex.CustomAttribute);
        }
        if (byParent.Values.Any(q => q.Count > 0)) throw Unknown(TableIndex.CustomAttribute);

        void CheckCoverage(TableIndex table, HandleKind kind, int retained)
        {
            if (retained + incoming.Count(h => h.Kind == kind) != reader.GetTableRowCount(table) ||
                retained + retired.Count(h => h.Kind == kind) != previous.Reader.GetTableRowCount(table))
                throw Unknown(table);
        }

        void BindGenericParameters(EntityHandle owner, GenericParameterHandleCollection parameters)
        {
            var before = prior[owner];
            var oldParameters = before.Kind == HandleKind.TypeDefinition
                ? previous.Reader.GetTypeDefinition((TypeDefinitionHandle)before).GetGenericParameters()
                : previous.Reader.GetMethodDefinition((MethodDefinitionHandle)before).GetGenericParameters();
            if (oldParameters.Count != parameters.Count) throw Unknown(TableIndex.GenericParam);
            if (parameters.Count == 0) return;
            var byIndex = new Dictionary<int, GenericParameterHandle>(oldParameters.Count);
            foreach (var h in oldParameters)
                if (!byIndex.TryAdd(previous.Reader.GetGenericParameter(h).Index, h)) throw Unknown(TableIndex.GenericParam);
            foreach (var h in parameters)
            {
                var parameter = reader.GetGenericParameter(h);
                if (!byIndex.Remove(parameter.Index, out var oldHandle)) throw Unknown(TableIndex.GenericParam);
                Bind(h, oldHandle);
                boundParameters++;
                var constraints = parameter.GetConstraints();
                var oldConstraints = previous.Reader.GetGenericParameter(oldHandle).GetConstraints();
                if (constraints.Count != oldConstraints.Count) throw Unknown(TableIndex.GenericParamConstraint);
                foreach (var (x, y) in constraints.Zip(oldConstraints))
                {
                    Bind(x, y);
                    boundConstraints++;
                }
            }
        }

        void BindRemaining(TableIndex table)
        {
            using var rest = Rows(previous.Reader, table)
                .Where(h => !retired.Contains(h) && !used.Contains(h)).GetEnumerator();
            foreach (var h in Rows(reader, table))
            {
                if (live.ContainsKey(h)) continue;
                if (!rest.MoveNext()) throw Unknown(table);
                Bind(h, rest.Current);
            }
            if (rest.MoveNext()) throw Unknown(table);
        }
        void Bind(EntityHandle from, EntityHandle to)
        {
            prior.Add(from, to);
            live.Add(from, old.Translate(to));
        }
    }

    static void IncludeChildren(MetadataReader reader, EntityHandle owner, HashSet<EntityHandle> children)
    {
        if (owner.Kind == HandleKind.MethodDefinition)
            foreach (var p in reader.GetMethodDefinition((MethodDefinitionHandle)owner).GetParameters())
                children.Add(p);
        if (owner.Kind != HandleKind.TypeDefinition) return;
        var type = reader.GetTypeDefinition((TypeDefinitionHandle)owner);
        foreach (var impl in type.GetInterfaceImplementations()) children.Add(impl);
        foreach (var p in type.GetGenericParameters())
        {
            children.Add(p);
            foreach (var constraint in reader.GetGenericParameter(p).GetConstraints()) children.Add(constraint);
        }
    }

    internal bool IsNew(EntityHandle handle) => live.ContainsKey(handle) && !prior.ContainsKey(handle);
    static IEnumerable<EntityHandle> Rows(MetadataReader reader, TableIndex table) =>
        Enumerable.Range(1, reader.GetTableRowCount(table)).Select(i => MetadataTokens.EntityHandle(table, i));
    static UnsupportedEdit Unknown(TableIndex table) => new($"Unaccounted {table} declaration change.");
}
