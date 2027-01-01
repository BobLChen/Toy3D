using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Core.Serialization;

/// <summary>Bind a value property once per registered type. Weak keys let retired script types unload.</summary>
internal readonly struct PropertyWriter
{
    private static readonly ConditionalWeakTable<EngineTypeInfo, PropertyWriter[]> Plans = new();
    private static readonly MethodInfo BindMethod = typeof(PropertyWriter).GetMethod(nameof(Bind),
        BindingFlags.NonPublic | BindingFlags.Static)!;

    internal readonly EnginePropertyInfo Property;
    internal readonly JsonEncodedText Name;
    internal readonly Action<Utf8JsonWriter, EngineObject>? WriteValue;

    internal static ReadOnlySpan<PropertyWriter> For(EngineTypeInfo type) => Plans.GetValue(type, static type =>
    {
        var properties = type.StoredProperties;
        var writers = new PropertyWriter[properties.Length];
        for (int i = 0; i < writers.Length; i++) writers[i] = new(properties[i]);
        return writers;
    });

    private PropertyWriter(EnginePropertyInfo property)
    {
        Property = property;
        Name = JsonEncodedText.Encode(property.Name);
        // References, collections, enums and nullable values keep the object path.
        // That path also supports fields and filtering omitted scene objects.
        var type = property.ValueType;
        if (!type.IsValueType || type.IsEnum || Nullable.GetUnderlyingType(type) != null ||
            property.Getter is not { } getter) return;
        WriteValue = (Action<Utf8JsonWriter, EngineObject>)BindMethod
            .MakeGenericMethod(getter.DeclaringType!, type).Invoke(null, [property, getter])!;
    }

    private static Action<Utf8JsonWriter, EngineObject> Bind<TObject, TValue>(EnginePropertyInfo property, MethodInfo method)
        where TObject : EngineObject where TValue : struct
    {
        var get = method.CreateDelegate<Func<TObject, TValue>>();
        return (writer, instance) =>
        {
            property.CheckTarget(instance);
            TValue value;
            try { value = get((TObject)instance); }
            catch (Exception error) { throw new TargetInvocationException(error); }
            property.ValidateNumber(value);
            PropertyJson.WriteScalar(writer, value);
        };
    }
}
