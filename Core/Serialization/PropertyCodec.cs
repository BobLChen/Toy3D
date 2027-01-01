using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Core.Serialization;

/// <summary>Bind accessors once per registered type. Weak keys let retired script types unload.</summary>
internal readonly struct PropertyCodec
{
    private static readonly ConditionalWeakTable<EngineTypeInfo, PropertyCodec[]> Plans = new();
    private static readonly MethodInfo BindMethod = typeof(PropertyCodec).GetMethod(nameof(Bind),
        BindingFlags.NonPublic | BindingFlags.Static)!;

    internal readonly EnginePropertyInfo Property;
    internal readonly JsonEncodedText Name;
    internal readonly byte[] Utf8Name;
    internal readonly Accessors? Value;

    internal sealed record Accessors(Action<Utf8JsonWriter, EngineObject> Write,
        Action<JsonElement, EngineObject> Read, Action<EngineObject> Validate);

    internal static ReadOnlySpan<PropertyCodec> For(EngineTypeInfo type) => Plans.GetValue(type, static type =>
    {
        var properties = type.StoredProperties;
        var codecs = new PropertyCodec[properties.Length];
        for (int i = 0; i < codecs.Length; i++) codecs[i] = new(properties[i]);
        return codecs;
    });

    private PropertyCodec(EnginePropertyInfo property)
    {
        Property = property;
        Utf8Name = System.Text.Encoding.UTF8.GetBytes(property.Name);
        Name = JsonEncodedText.Encode(Utf8Name);
        // References, collections, enums and nullable values keep the object path.
        // That path also supports fields and filtering omitted scene objects.
        var type = property.ValueType;
        if (!type.IsValueType || type.IsEnum || Nullable.GetUnderlyingType(type) != null ||
            property.Getter is not { } getter || property.Setter is not { } setter) return;
        Value = (Accessors)BindMethod.MakeGenericMethod(getter.DeclaringType!, type)
            .Invoke(null, [property, getter, setter])!;
    }

    private static Accessors Bind<TObject, TValue>(EnginePropertyInfo property, MethodInfo getter, MethodInfo setter)
        where TObject : EngineObject where TValue : struct
    {
        var get = getter.CreateDelegate<Func<TObject, TValue>>();
        var set = setter.CreateDelegate<Action<TObject, TValue>>();
        return new((writer, item) => PropertyJson.WriteScalar(writer, Get(item)), Read, item => Get(item));

        TValue Get(EngineObject instance)
        {
            property.CheckTarget(instance);
            TValue value;
            try { value = get((TObject)instance); }
            catch (Exception error) { throw new TargetInvocationException(error); }
            property.ValidateNumber(value);
            return value;
        }

        void Read(JsonElement json, EngineObject instance)
        {
            property.CheckTarget(instance);
            var value = PropertyJson.ReadValue<TValue>(json);
            property.ValidateNumber(value);
            try { set((TObject)instance, value); }
            catch (Exception error) { throw new TargetInvocationException(error); }
        }
    }
}
