using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Core.Serialization;

internal static class PropertyJson
{
    public static void Write(Utf8JsonWriter writer, object? value, Type? elementType, ref int remaining)
    {
        if (value is EngineObject || value is not IList list)
        {
            WriteScalar(writer, value);
            return;
        }
        if (list.Count > remaining) throw new InvalidDataException("Collection element limit exceeded.");
        remaining -= list.Count;
        writer.WriteStartArray();
        if (list.Count != 0) WriteElements(writer, list, elementType);
        writer.WriteEndArray();
    }

    // Dispatch once per collection. Use the declared element type since the CLR also
    // permits enum and unsigned arrays to be cast to their signed integer counterparts.
    private static void WriteElements(Utf8JsonWriter writer, IList list, Type? type)
    {
        if (type == typeof(float)) Write<float>(writer, list, static (w, n) => w.WriteNumberValue(n));
        else if (type == typeof(double)) Write<double>(writer, list, static (w, n) => w.WriteNumberValue(n));
        else if (type == typeof(int)) Write<int>(writer, list, static (w, n) => w.WriteNumberValue(n));
        else if (type == typeof(Guid)) Write<Guid>(writer, list, static (w, id) => w.WriteStringValue(id));
        else if (type == typeof(Vector2)) Write<Vector2>(writer, list, static (w, v) => Vector(w, [v.X, v.Y]));
        else if (type == typeof(Vector3)) Write<Vector3>(writer, list, static (w, v) => Vector(w, [v.X, v.Y, v.Z]));
        else if (type == typeof(Vector4)) Write<Vector4>(writer, list, static (w, v) => Vector(w, [v.X, v.Y, v.Z, v.W]));
        else if (type == typeof(Quaternion)) Write<Quaternion>(writer, list, static (w, q) => Vector(w, [q.X, q.Y, q.Z, q.W]));
        else foreach (var element in list) WriteScalar(writer, element);

        static void Write<T>(Utf8JsonWriter writer, IList list, Action<Utf8JsonWriter, T> write)
        {
            ReadOnlySpan<T> values = list is List<T> typed ? CollectionsMarshal.AsSpan(typed) : (T[])list;
            foreach (var value in values) write(writer, value);
        }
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
        if (type == typeof(float)) return ReadValues(json, count, array, static j => j.GetSingle());
        if (type == typeof(double)) return ReadValues(json, count, array, static j => j.GetDouble());
        if (type == typeof(int)) return ReadValues(json, count, array, static j => j.GetInt32());
        if (type == typeof(Guid)) return ReadValues(json, count, array, static j => j.GetGuid());
        if (type == typeof(Vector2)) return ReadValues(json, count, array, ReadVector2);
        if (type == typeof(Vector3)) return ReadValues(json, count, array, ReadVector3);
        if (type == typeof(Vector4)) return ReadValues(json, count, array, ReadVector4);
        if (type == typeof(Quaternion)) return ReadValues(json, count, array, ReadRotation);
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

    private static object ReadValues<T>(JsonElement json, int count, bool array, Func<JsonElement, T> read)
    {
        if (array)
        {
            var values = new T[count];
            int i = 0;
            foreach (var item in json.EnumerateArray()) values[i++] = read(item);
            return values;
        }
        var list = new List<T>(count);
        foreach (var item in json.EnumerateArray()) list.Add(read(item));
        return list;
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
        if (type == typeof(Vector2)) return ReadVector2(json);
        if (type == typeof(Vector3)) return ReadVector3(json);
        if (type == typeof(Vector4)) return ReadVector4(json);
        if (type == typeof(Quaternion)) return ReadRotation(json);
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

    private static Vector2 ReadVector2(JsonElement json)
    {
        if (json.GetArrayLength() != 2) throw new InvalidDataException("Expected 2 components.");
        return new(json[0].GetSingle(), json[1].GetSingle());
    }

    private static Vector3 ReadVector3(JsonElement json)
    {
        if (json.GetArrayLength() != 3) throw new InvalidDataException("Expected 3 components.");
        return new(json[0].GetSingle(), json[1].GetSingle(), json[2].GetSingle());
    }

    private static Vector4 ReadVector4(JsonElement json)
    {
        if (json.GetArrayLength() != 4) throw new InvalidDataException("Expected 4 components.");
        return new(json[0].GetSingle(), json[1].GetSingle(), json[2].GetSingle(), json[3].GetSingle());
    }

    private static Quaternion ReadRotation(JsonElement json)
    {
        var v = ReadVector4(json);
        return new(v.X, v.Y, v.Z, v.W);
    }
}
