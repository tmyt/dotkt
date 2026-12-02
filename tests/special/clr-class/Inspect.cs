using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

using var context = args.Length == 2
    ? new MetadataLoadContext(new PathAssemblyResolver(Directory.GetFiles(args[1], "*.dll")), "System.Runtime")
    : null;
var inputPath = Path.GetFullPath(args[0]);
var assembly = context is null
    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(inputPath)
    : context.LoadFromAssemblyPath(inputPath);
var box = CheckDto("Box", mutable: false);
CheckDto("MutableBox", mutable: true);

if (context is not null)
{
    var openItems = assembly.GetType("clrclassfixture.NativeItems`1", throwOnError: true)!;
    var list = openItems.GetProperty("items")!.PropertyType;
    Require(list.GetGenericTypeDefinition().FullName == "System.Collections.Generic.IList`1"
        && list.GetGenericArguments().Single() == openItems.GetGenericArguments().Single(),
        "reference assembly retains native IList<!0>");
    Require(HasArgument(box.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableContextAttribute", (byte)1)
        && HasArgument(box.GetGenericArguments().Single().GetCustomAttributesData(),
            "System.Runtime.CompilerServices.NullableAttribute", (byte)2)
        && HasArgument(openItems.GetProperty("note")!.GetCustomAttributesData(),
            "System.Runtime.CompilerServices.NullableAttribute", (byte)2)
        && HasArgument(box.GetProperty("value")!.GetCustomAttributesData(),
            "System.Text.Json.Serialization.JsonPropertyNameAttribute", "wire_value"),
        "reference assembly retains native nullability and property attributes");
    Console.WriteLine("CLR_CLASS_REFERENCE_METADATA_OK");
    return;
}

var nrt = new NullabilityInfoContext();
var items = assembly.GetType("clrclassfixture.NativeItems`1", throwOnError: true)!.MakeGenericType(typeof(string));
Require(items.GetProperty("items")!.PropertyType == typeof(IList<string>), "ordinary CLR IList<T>");
Require(nrt.Create(items.GetProperty("items")!).ReadState == NullabilityState.NotNull, "non-null list");
Require(nrt.Create(items.GetProperty("note")!).ReadState == NullabilityState.Nullable, "nullable string");

var closed = box.MakeGenericType(typeof(int));
var instance = Activator.CreateInstance(closed, 42)!;
var json = JsonSerializer.Serialize(instance, closed);
Require(json == "{\"wire_value\":42}", "property attribute target");
Require(Equals(closed.GetProperty("value")!.GetValue(JsonSerializer.Deserialize(json, closed)), 42), "constructor binding");
Require(nrt.Create(box.MakeGenericType(typeof(string)).GetProperty("value")!).ReadState == NullabilityState.Nullable,
    "native unconstrained T nullability");
Console.WriteLine("CLR_CLASS_METADATA_AND_JSON_OK");

Type CheckDto(string name, bool mutable)
{
    var definition = assembly.GetType($"clrclassfixture.{name}`1", throwOnError: true)!;
    var parameter = definition.GetGenericArguments().Single();
    Require(definition.IsSealed && parameter.GenericParameterAttributes == GenericParameterAttributes.None,
        "sealed invariant, unconstrained generic declaration");
    var constructor = definition.GetConstructors().Single();
    var input = constructor.GetParameters().Single();
    Require(input.Name == "value" && input.ParameterType == parameter, "ordinary constructor signature");
    var property = definition.GetProperty("value")!;
    Require(property.PropertyType == parameter && property.GetMethod is { IsSpecialName: true } getter
        && getter.ReturnType == parameter, "ordinary getter");
    Require(mutable == (property.SetMethod?.GetParameters().Single().ParameterType == parameter), "ordinary setter");
    Require(!mutable || property.SetMethod!.IsSpecialName, "ordinary setter metadata");
    var field = definition.GetFields(BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Instance).Single();
    Require(field.IsPrivate && field.FieldType == parameter, "ordinary private storage");
    Require(assembly.GetType($"clrclassfixture.{name}$star") == null, "no existential companion");
    foreach (var attributes in new[] { definition.GetCustomAttributesData(), constructor.GetCustomAttributesData(),
             input.GetCustomAttributesData(), property.GetCustomAttributesData(), property.GetMethod!.GetCustomAttributesData(),
             field.GetCustomAttributesData(), parameter.GetCustomAttributesData() })
        Require(!attributes.Any(attribute => attribute.AttributeType.FullName is string attr &&
            (attr.StartsWith("DotKt.Runtime.CompilerServices.Kotlin", StringComparison.Ordinal) || attr == "kotlin.clr.ClrClass")),
            "DTO has no Kotlin round-trip carriers");
    return definition;
}

static void Require(bool result, string reason)
{
    if (!result) throw new InvalidOperationException(reason);
}

static bool HasArgument(IEnumerable<CustomAttributeData> attributes, string name, object value) =>
    attributes.Any(attribute => attribute.AttributeType.FullName == name
        && attribute.ConstructorArguments.Count == 1
        && Equals(attribute.ConstructorArguments[0].Value, value));
