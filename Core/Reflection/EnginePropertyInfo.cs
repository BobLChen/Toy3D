using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Toy3D.Core.Objects;

namespace Toy3D.Core.Reflection;

public sealed class EnginePropertyInfo
{
    private readonly MemberInfo _member;
    private readonly EnginePropertyAttribute _settings;
    private readonly ConstructorInvoker? _listCopy;
    private readonly bool _unrestrictedElements;
    public string Name { get; }
    public string MemberName => _member.Name;
    internal MethodInfo? Getter => (_member as PropertyInfo)?.GetMethod;
    internal MethodInfo? Setter => (_member as PropertyInfo)?.SetMethod;
    public string Label => _settings.Label ?? MemberName;
    public string Group => _settings.Group;
    public int Order => _settings.Order;
    public bool Hidden => _settings.Hidden;
    public bool ReadOnly => _settings.ReadOnly;
    public bool Transient => _settings.Transient;
    public bool Required => _settings.Required;
    public double Minimum => _settings.Minimum;
    public double Maximum => _settings.Maximum;
    public double Step => _settings.Step;
    public (decimal Minimum, decimal Maximum, decimal Step)? DecimalRange { get; }
    public Type ValueType { get; }
    public Type? ElementType { get; }
    public bool AllowsNull { get; }
    internal bool AllowsNullElements { get; }

    internal EnginePropertyInfo(MemberInfo member, EnginePropertyAttribute settings, NullabilityInfoContext context)
    {
        _member = member;
        _settings = settings;
        Name = settings.Name ?? member.Name;
        bool writable;
        NullabilityInfo nullability;
        switch (member)
        {
            case FieldInfo { IsStatic: false } field:
                ValueType = field.FieldType;
                writable = !field.IsInitOnly;
                nullability = context.Create(field);
                break;
            case PropertyInfo { GetMethod.IsStatic: false } property when property.GetIndexParameters().Length == 0:
                ValueType = property.PropertyType;
                writable = property.SetMethod is { } setter &&
                    !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
                nullability = context.Create(property);
                break;
            default: throw Invalid("Expected a readable instance property or field");
        }

        if (!writable && !(Transient && ReadOnly)) throw Invalid("Member needs a setter");
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Label) || (Transient && Required))
            throw Invalid("Invalid name, label or persistence");
        if (ValueType.IsSZArray) ElementType = ValueType.GetElementType();
        else if (ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>))
        {
            ElementType = ValueType.GenericTypeArguments[0];
            _listCopy = ConstructorInvoker.Create(ValueType.GetConstructor([typeof(IEnumerable<>).MakeGenericType(ElementType)])!);
        }

        AllowsNull = CanBeNull(ValueType, nullability);
        if (ElementType != null)
            AllowsNullElements = CanBeNull(ElementType, nullability.ElementType ?? nullability.GenericTypeArguments[0]);
        var type = ElementType ?? ValueType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        bool numeric = IsNumber(type);
        // Numeric ranges are only supported for scalars. Integral, decimal, bool and Guid
        // collection elements need no per-value checks, even when nullable.
        _unrestrictedElements = numeric && type != typeof(float) && type != typeof(double) ||
            type == typeof(bool) || type == typeof(Guid) || type == typeof(string) && AllowsNullElements;
        if (!numeric && !type.IsEnum && !typeof(EngineObject).IsAssignableFrom(type) &&
            type != typeof(bool) && type != typeof(string) && type != typeof(Guid) &&
            type != typeof(Vector2) && type != typeof(Vector3) && type != typeof(Vector4) && type != typeof(Quaternion))
            throw Invalid($"Unsupported value type '{type}'");
        if (!(Minimum <= Maximum) || double.IsPositiveInfinity(Minimum) || double.IsNegativeInfinity(Maximum) ||
            !double.IsFinite(Step) || Step <= 0 ||
            ((!numeric || ElementType != null) && (double.IsFinite(Minimum) || double.IsFinite(Maximum) || Step != 1)))
            throw Invalid("Invalid numeric limits");

        // Attributes cannot use decimal. Convert their shortest round-trip text once, preserving
        // decimal endpoints and increments (e.g. 0.01), including exact comparisons for large integers.
        if (numeric && type != typeof(float) && type != typeof(double))
        {
            DecimalRange = (double.IsFinite(Minimum) ? Exact(Minimum) : decimal.MinValue,
                double.IsFinite(Maximum) ? Exact(Maximum) : decimal.MaxValue, Exact(Step));
        }

        decimal Exact(double source)
        {
            if (!decimal.TryParse(source.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var result) || (result == 0 && source != 0))
                throw Invalid("Limit is outside the decimal range");
            return result;
        }
    }

    private static bool CanBeNull(Type type, NullabilityInfo info) => Nullable.GetUnderlyingType(type) != null ||
        (!type.IsValueType && info.WriteState != NullabilityState.NotNull);

    private static bool IsNumber(Type type) => !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;
    private InvalidOperationException Invalid(string reason) => new($"{reason} on {_member.DeclaringType!.Name}.{MemberName}.");

    public object? GetValue(EngineObject instance)
    {
        CheckTarget(instance);
        return _member is FieldInfo field ? field.GetValue(instance) : ((PropertyInfo)_member).GetValue(instance);
    }

    public void SetValue(EngineObject instance, object? value)
    {
        if (ReadOnly) throw Invalid("Inspector member is read-only");
        Restore(instance, value);
    }

    internal void Restore(EngineObject instance, object? value)
    {
        CheckTarget(instance);
        Validate(instance, value);
        if (_member is FieldInfo field) field.SetValue(instance, value);
        else ((PropertyInfo)_member).SetValue(instance, value);
    }

    internal void CheckTarget(EngineObject instance)
    {
        if (!_member.DeclaringType!.IsInstanceOfType(instance) || !instance.IsAlive)
            throw new ArgumentException($"Expected a live {_member.DeclaringType.Name}.", nameof(instance));
    }

    internal IList CloneCollection(IList value)
    {
        CheckCollection(value);
        return value is Array array ? (IList)array.Clone() : (IList)_listCopy!.Invoke(value);
    }

    private void CheckCollection(object value)
    {
        if (value.GetType() != ValueType) throw new ArgumentException($"Expected exact collection type for {Name}.");
    }

    internal void Validate(EngineObject instance, object? value)
    {
        if (value == null)
        {
            if (!AllowsNull) throw new ArgumentNullException(Name);
            return;
        }
        if (!ValueType.IsInstanceOfType(value)) throw new ArgumentException($"Expected {ValueType} for {Name}.");
        if (ElementType != null)
        {
            CheckCollection(value);
            if (_unrestrictedElements || ((IList)value).Count == 0) return;
            switch (value)
            {
                case float[] a: CheckFinite(a); return;
                case Vector2[] a: CheckFinite(MemoryMarshal.Cast<Vector2, float>(a)); return;
                case Vector3[] a: CheckFinite(MemoryMarshal.Cast<Vector3, float>(a)); return;
                case Vector4[] a: CheckFinite(MemoryMarshal.Cast<Vector4, float>(a)); return;
                case Quaternion[] a: CheckFinite(MemoryMarshal.Cast<Quaternion, float>(a)); return;
                case List<float> a: CheckFinite(CollectionsMarshal.AsSpan(a)); return;
                case List<Vector2> a: CheckFinite(MemoryMarshal.Cast<Vector2, float>(CollectionsMarshal.AsSpan(a))); return;
                case List<Vector3> a: CheckFinite(MemoryMarshal.Cast<Vector3, float>(CollectionsMarshal.AsSpan(a))); return;
                case List<Vector4> a: CheckFinite(MemoryMarshal.Cast<Vector4, float>(CollectionsMarshal.AsSpan(a))); return;
                case List<Quaternion> a: CheckFinite(MemoryMarshal.Cast<Quaternion, float>(CollectionsMarshal.AsSpan(a))); return;
                case double[] a: CheckFinite(a); return;
                case List<double> a: CheckFinite(CollectionsMarshal.AsSpan(a)); return;
            }
            foreach (var item in (IList)value)
            {
                if (item == null && !AllowsNullElements) throw new ArgumentException($"Null element in {Name}.");
                if (item != null) ValidateScalar(instance, item);
            }
        }
        else ValidateScalar(instance, value);
    }

    private void CheckFinite(ReadOnlySpan<double> values)
    {
        foreach (double value in values)
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(Name);
    }

    private void CheckFinite(ReadOnlySpan<float> values)
    {
        foreach (float value in values)
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(Name);
    }

    private void ValidateScalar(EngineObject instance, object value)
    {
        if (value is EngineObject target && target.Owner != instance.Owner)
            throw new ArgumentException($"Foreign or destroyed reference in {Name}.");
        if (value is Enum item && !Enum.IsDefined(item.GetType(), item))
            throw new ArgumentException($"Undefined enum value in {Name}.");
        ValidateNumber(value);
    }

    // The serializer can validate a typed getter result here before it is boxed.
    internal void ValidateNumber<T>(T value)
    {
        if (DecimalRange is { } range && (range.Minimum != decimal.MinValue || range.Maximum != decimal.MaxValue))
        {
            decimal number = value is int integer ? integer : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (number < range.Minimum || number > range.Maximum) throw new ArgumentOutOfRangeException(Name);
        }
        if (value switch
        {
            double d => !double.IsFinite(d) || d < Minimum || d > Maximum,
            float f => !float.IsFinite(f) || f < (float)Minimum || f > (float)Maximum,
            Vector2 v => !float.IsFinite(v.X) || !float.IsFinite(v.Y),
            Vector3 v => !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z),
            Vector4 v => !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z) || !float.IsFinite(v.W),
            Quaternion q => !float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W),
            _ => false,
        }) throw new ArgumentOutOfRangeException(Name);
    }
}
