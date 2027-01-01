using System.Collections;
using System.Numerics;
using System.Text.Json;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Core.Serialization;

internal static class PropertyJson
{
    public static void Write(Utf8JsonWriter writer, object? value, ref int remaining)
    {
        if (value is EngineObject || value is not IList list)
        {
            WriteScalar(writer, value);
            return;
        }
        if (list.Count > remaining) throw new InvalidDataException("Collection element limit exceeded.");
        remaining -= list.Count;
        writer.WriteStartArray();
        foreach (var element in list) WriteScalar(writer, element);
        writer.WriteEndArray();
    }

    private static void WriteScalar(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNullValue(); break;
            case EngineObject reference: writer.WriteStringValue(reference.Id); break;
            case Enum item: writer.WriteStringValue(item.ToString()); break;
            case bool flag: writer.WriteBooleanValue(flag); break;
            case string text: writer.WriteStringValue(text); break;
            case Guid id: writer.WriteStringValue(id); break;
            case sbyte n: writer.WriteNumberValue((int)n); break;
            case byte n: writer.WriteNumberValue((int)n); break;
            case short n: writer.WriteNumberValue((int)n); break;
            case ushort n: writer.WriteNumberValue((int)n); break;
            case int n: writer.WriteNumberValue(n); break;
            case uint n: writer.WriteNumberValue(n); break;
            case long n: writer.WriteNumberValue(n); break;
            case ulong n: writer.WriteNumberValue(n); break;
            case float n: writer.WriteNumberValue(n); break;
            case double n: writer.WriteNumberValue(n); break;
            case decimal n: writer.WriteNumberValue(n); break;
            case Vector2 v: Vector(writer, [v.X, v.Y]); break;
            case Vector3 v: Vector(writer, [v.X, v.Y, v.Z]); break;
            case Vector4 v: Vector(writer, [v.X, v.Y, v.Z, v.W]); break;
            case Quaternion q: Vector(writer, [q.X, q.Y, q.Z, q.W]); break;
            default: throw new InvalidDataException("Unsupported property type.");
        }
    }

    private static void Vector(Utf8JsonWriter writer, ReadOnlySpan<float> channels)
    {
        writer.WriteStartArray();
        foreach (float value in channels) writer.WriteNumberValue(value);
        writer.WriteEndArray();
    }

    public static object? Read(JsonElement json, EnginePropertyInfo property, ObjectStore store, ref int remaining)
    {
        if (json.ValueKind == JsonValueKind.Null) return null;
        if (property.ElementType is not { } type) return ReadScalar(json, property.ValueType, store);
        int count = json.GetArrayLength();
        if (count > remaining) throw new InvalidDataException("Collection element limit exceeded.");
        remaining -= count;
        bool array = property.ValueType.IsArray;
        // The registry accepts only a one-dimensional array or an exact List<T>.
        IList values = array ? Array.CreateInstance(type, count) : (IList)Activator.CreateInstance(property.ValueType)!;
        int index = 0;
        foreach (var item in json.EnumerateArray())
        {
            var value = ReadScalar(item, type, store);
            if (value == null && !property.AllowsNullElements) throw new InvalidDataException($"Null element in {property.Name}.");
            if (array) values[index++] = value;
            else values.Add(value);
        }
        return values;
    }

    private static object? ReadScalar(JsonElement json, Type type, ObjectStore store)
    {
        if (json.ValueKind == JsonValueKind.Null) return null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (typeof(EngineObject).IsAssignableFrom(type))
        {
            var target = store.Find<EngineObject>(json.GetGuid());
            if (!type.IsInstanceOfType(target)) throw new InvalidDataException($"Missing or incompatible {type.Name} reference.");
            return target;
        }
        if (type.IsEnum)
        {
            string name = json.GetString()!;
            if (!Enum.IsDefined(type, name)) throw new InvalidDataException($"Unknown {type.Name} value.");
            return Enum.Parse(type, name);
        }
        int count = type == typeof(Vector2) ? 2 : type == typeof(Vector3) ? 3 :
            type == typeof(Vector4) || type == typeof(Quaternion) ? 4 : 0;
        if (count == 0)
        {
            if (type == typeof(Guid)) return json.GetGuid();
            return Type.GetTypeCode(type) switch
            {
                TypeCode.Boolean => json.GetBoolean(),
                TypeCode.String => json.GetString(),
                TypeCode.SByte => json.GetSByte(),
                TypeCode.Byte => json.GetByte(),
                TypeCode.Int16 => json.GetInt16(),
                TypeCode.UInt16 => json.GetUInt16(),
                TypeCode.Int32 => json.GetInt32(),
                TypeCode.UInt32 => json.GetUInt32(),
                TypeCode.Int64 => json.GetInt64(),
                TypeCode.UInt64 => json.GetUInt64(),
                TypeCode.Single => json.GetSingle(),
                TypeCode.Double => json.GetDouble(),
                TypeCode.Decimal => json.GetDecimal(),
                _ => throw new InvalidDataException("Unsupported property type.")
            };
        }
        if (json.GetArrayLength() != count) throw new InvalidDataException($"Expected {count} components.");
        float x = json[0].GetSingle(), y = json[1].GetSingle();
        if (count == 2) return new Vector2(x, y);
        float z = json[2].GetSingle();
        if (count == 3) return new Vector3(x, y, z);
        float w = json[3].GetSingle();
        return type == typeof(Vector4) ? new Vector4(x, y, z, w) : new Quaternion(x, y, z, w);
    }
}
