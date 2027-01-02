using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Silk.NET.Vulkan;

namespace Toy3D.Shaders;

public enum PropertyKind { Float, Range, Int, Vector, Color }

public sealed record ShaderProperty(string Name, string Label, PropertyKind Kind, double[] Default,
    double? Minimum = null, double? Maximum = null)
{
    internal void Validate()
    {
        var count = Kind is PropertyKind.Color or PropertyKind.Vector ? 4 : 1;
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Label) || !Enum.IsDefined(Kind) ||
            Default == null || Default.Length != count || !Default.All(n => float.IsFinite((float)n)) ||
            Kind == PropertyKind.Int && (Default[0] != Math.Truncate(Default[0]) || Default[0] is < int.MinValue or > int.MaxValue) ||
            Kind == PropertyKind.Range && !(Minimum is { } min && Maximum is { } max &&
                float.IsFinite((float)min) && float.IsFinite((float)max) && min < max && Default[0] >= min && Default[0] <= max))
            throw new InvalidDataException($"Invalid {Kind} property '{Name}', default or range.");
    }
}

public enum ShaderKeywordKind { MultiCompile, ShaderFeature }

public sealed record ShaderKeywordSet(ShaderKeywordKind Kind, string[] Keywords)
{
    public const string Off = "_";
}

public sealed record ShaderDefinition(string Name, ShaderProperty[] Properties, ShaderKeywordSet[] KeywordSets,
    string Pass, string Vertex, string Fragment)
{
    public const int MaxVariants = 1024;
    public int SelectedVariant { get; init; }

    [JsonIgnore]
    public int VariantCount
    {
        get
        {
            if (KeywordSets == null) throw new InvalidDataException("Missing shader keyword sets.");
            int count = 1;
            foreach (var set in KeywordSets)
            {
                if (set?.Keywords is not { Length: > 0 } || set.Keywords.Length > MaxVariants / count)
                    throw new InvalidDataException($"Expected nonempty keyword sets and at most {MaxVariants} variants.");
                count *= set.Keywords.Length;
            }
            return count;
        }
    }

    [JsonIgnore]
    public string[] EnabledKeywords
    {
        get
        {
            // Compute the exact result size without retaining a list per combination.
            int count = 0, index = SelectedVariant;
            for (int i = KeywordSets.Length - 1; i >= 0; i--)
            {
                var options = KeywordSets[i].Keywords;
                if (options[index % options.Length] != ShaderKeywordSet.Off) count++;
                index /= options.Length;
            }
            if (count == 0) return [];
            var names = new string[count];
            index = SelectedVariant;
            for (int i = KeywordSets.Length - 1; count != 0; i--)
            {
                var options = KeywordSets[i].Keywords;
                var keyword = options[index % options.Length];
                if (keyword != ShaderKeywordSet.Off) names[--count] = keyword;
                index /= options.Length;
            }
            return names;
        }
    }

    // Each pragma contributes one digit in declaration order. A missing set uses its
    // disabled state when available, otherwise the first keyword is mandatory.
    public int VariantIndex(IEnumerable<string> keywords)
    {
        // At most ten sets with multiple options can fit the variant limit.
        // Common array/list selections need only a mask of unconsumed inputs.
        if (keywords is string[] { Length: <= 16 } array) return Select(array.AsSpan());
        if (keywords is List<string> { Count: <= 16 } list) return Select(CollectionsMarshal.AsSpan(list));
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var keyword in keywords)
            if (keyword == ShaderKeywordSet.Off || !remaining.Add(keyword))
                throw new InvalidDataException($"Invalid or duplicate shader keyword '{keyword}'.");

        int index = 0;
        foreach (var set in KeywordSets)
        {
            var options = set.Keywords;
            int digit = -1;
            for (int i = 0; i < options.Length; i++)
            {
                if (!remaining.Remove(options[i])) continue;
                if (digit >= 0)
                    throw new InvalidDataException($"Shader keywords '{options[digit]}' and '{options[i]}' are mutually exclusive.");
                digit = i;
            }
            if (digit < 0) digit = Math.Max(0, Array.IndexOf(options, ShaderKeywordSet.Off));
            index = index * options.Length + digit;
        }
        if (remaining.Count > 0) throw new InvalidDataException($"Unknown shader keyword '{remaining.First()}'.");
        return index;
    }

    private int Select(ReadOnlySpan<string> keywords)
    {
        int index = 0;
        uint remaining = (1u << keywords.Length) - 1;
        foreach (var set in KeywordSets)
        {
            var options = set.Keywords;
            int digit = -1, omitted = 0;
            for (int i = 0; i < options.Length; i++)
            {
                if (options[i] == ShaderKeywordSet.Off) { omitted = i; continue; }
                if (remaining == 0) continue;
                int at = keywords.IndexOf(options[i]);
                if (at < 0 || (remaining & (1u << at)) == 0) continue;
                if (digit >= 0)
                    throw new InvalidDataException($"Shader keywords '{options[digit]}' and '{options[i]}' are mutually exclusive.");
                remaining &= ~(1u << at);
                digit = i;
            }
            index = index * options.Length + (digit < 0 ? omitted : digit);
        }
        if (remaining != 0)
        {
            int i = System.Numerics.BitOperations.TrailingZeroCount(remaining);
            string name = keywords[i];
            if (name == ShaderKeywordSet.Off || keywords[..i].Contains(name))
                throw new InvalidDataException($"Invalid or duplicate shader keyword '{name}'.");
            throw new InvalidDataException($"Unknown shader keyword '{name}'.");
        }
        return index;
    }

    public ShaderDefinition Variant(int index)
    {
        if ((uint)index >= VariantCount) throw new ArgumentOutOfRangeException(nameof(index));
        return this with { SelectedVariant = index };
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Pass) ||
            string.IsNullOrWhiteSpace(Vertex) || string.IsNullOrWhiteSpace(Fragment))
            throw new InvalidDataException("A named shader, pass and both entry points are required.");
        if ((uint)SelectedVariant >= VariantCount)
            throw new InvalidDataException("Invalid shader variant index.");

        if (Properties == null) throw new InvalidDataException("Missing shader properties.");
        if (KeywordSets.Length == 0 && Properties.Length == 0) return;
        var names = new NameSet();
        foreach (var set in KeywordSets)
        {
            if (!Enum.IsDefined(set.Kind) || set.Keywords is [ShaderKeywordSet.Off])
                throw new InvalidDataException("Invalid shader keyword set.");
            bool hasOff = false;
            foreach (var keyword in set.Keywords)
            {
                if (keyword == ShaderKeywordSet.Off)
                {
                    if (hasOff) throw new InvalidDataException("Duplicate disabled shader keyword.");
                    hasOff = true;
                    continue;
                }
                if (!ValidKeyword(keyword) || !names.Add(keyword))
                    throw new InvalidDataException($"Invalid or duplicate shader keyword '{keyword}'.");
            }
        }
        foreach (var property in Properties)
        {
            if (property is null || !names.Add(property.Name))
                throw new InvalidDataException($"Duplicate or invalid property '{property?.Name}'.");
            property.Validate();
        }
    }

    private static bool ValidKeyword(string? keyword)
    {
        if (string.IsNullOrEmpty(keyword) || char.IsAsciiDigit(keyword[0])) return false;
        bool named = false;
        foreach (char c in keyword)
        {
            if (c == '_') continue;
            if (!char.IsAsciiLetterOrDigit(c)) return false;
            named = true;
        }
        return named;
    }

    // Every row validates both namespaces together. Keep small tables local to the call.
    private struct NameSet
    {
        private const int Capacity = 16;
        [InlineArray(Capacity)]
        private struct Buffer { private string _first; }

        private Buffer _names;
        private int _count;
        private HashSet<string>? _overflow;

        public bool Add(string name)
        {
            if (_overflow != null) return _overflow.Add(name);
            if (_count < Capacity)
            {
                if (_names[.._count].Contains(name)) return false;
                _names[_count++] = name;
                return true;
            }
            _overflow = new(StringComparer.Ordinal);
            for (int i = 0; i < Capacity; i++) _overflow.Add(_names[i]);
            return _overflow.Add(name);
        }
    }
}

public sealed record ShaderVariable(string Name, uint Location, Format Format);
public sealed record ShaderField(string Name, string Type, uint Offset, uint Size);
public sealed record ShaderBinding(string Name, uint Set, uint Binding, DescriptorType Type, uint Count,
    ShaderStageFlags Stages, uint BlockSize, ShaderField[] Fields);
public sealed record ShaderPushRange(string Name, uint Offset, uint Size, ShaderStageFlags Stages, ShaderField[] Fields);
public sealed record ShaderStageInfo(ShaderStageFlags Stage, ShaderVariable[] Inputs, ShaderVariable[] Outputs,
    ShaderBinding[] Bindings, ShaderPushRange[] PushConstants, string CodeHash);

public sealed class ShaderInterface
{
    public ShaderDefinition Definition { get; }
    public ShaderStageInfo Vertex { get; }
    public ShaderStageInfo Fragment { get; }
    public ShaderBinding[] Bindings { get; }
    public ShaderPushRange[] PushConstants { get; }
    public uint SetCount => Bindings.Length == 0 ? 0 : Bindings[^1].Set + 1;
    public ShaderBinding? Material { get; }
    private readonly record struct DefaultValue(ShaderProperty Property, int Offset);
    private readonly DefaultValue[] _defaults = [];

    public ShaderInterface(ShaderDefinition definition, ShaderStageInfo vertex, ShaderStageInfo fragment)
    {
        definition.Validate();
        CheckStage(vertex, ShaderStageFlags.VertexBit);
        CheckStage(fragment, ShaderStageFlags.FragmentBit);
        foreach (var input in fragment.Inputs)
            if (!HasOutput(vertex.Outputs, input))
                throw new InvalidDataException($"Stage interface mismatch at fragment input {input.Location}.");

        Definition = definition;
        Vertex = vertex;
        Fragment = fragment;
        Bindings = MergeBindings(vertex.Bindings, fragment.Bindings);
        PushConstants = MergePushConstants(vertex.PushConstants, fragment.PushConstants);

        if (definition.Properties.Length == 0) return;
        foreach (var binding in Bindings)
        {
            if (binding.Name != "material") continue;
            if (Material != null) throw new InvalidDataException("Duplicate material binding.");
            Material = binding;
        }
        if (Material is not { Type: DescriptorType.UniformBuffer, Count: 1, BlockSize: > 0 and <= 65536 })
            throw new InvalidDataException("Properties require one uniform block instance named 'material'.");

        _defaults = new DefaultValue[definition.Properties.Length];
        for (int i = 0; i < _defaults.Length; i++)
        {
            var property = definition.Properties[i];
            var type = property.Kind switch
            {
                PropertyKind.Color or PropertyKind.Vector => "vec4",
                PropertyKind.Int => "int",
                _ => "float",
            };
            ShaderField? field = null;
            foreach (var candidate in Material.Fields)
            {
                if (candidate.Name != property.Name) continue;
                if (field != null) throw new InvalidDataException($"Duplicate field material.{property.Name}.");
                field = candidate;
            }
            if (field == null || field.Type != type || field.Size != property.Default.Length * sizeof(float) ||
                field.Offset % sizeof(float) != 0 || (ulong)field.Offset + field.Size > Material.BlockSize)
                throw new InvalidDataException($"Expected {type} material.{property.Name} in compiled layout.");
            foreach (var other in Material.Fields)
                if (!ReferenceEquals(other, field) && other.Offset < field.Offset + field.Size && (ulong)other.Offset + other.Size > field.Offset)
                    throw new InvalidDataException($"Overlapping field material.{property.Name}.");
            _defaults[i] = new(property, (int)field.Offset);
        }
    }

    public byte[] CreateMaterialDefaults()
    {
        if (Material == null) return [];
        var data = new byte[Material.BlockSize];
        WriteMaterialDefaults(data);
        return data;
    }

    /// <summary>Initialize exactly one reflected uniform block, including zero padding and unexposed fields.</summary>
    public void WriteMaterialDefaults(Span<byte> data)
    {
        if (data.Length != (Material?.BlockSize ?? 0))
            throw new ArgumentException("Expected one exact-sized material buffer.", nameof(data));
        data.Clear();
        foreach (var (property, offset) in _defaults)
        {
            var target = data.Slice(offset, property.Default.Length * sizeof(float));
            if (property.Kind == PropertyKind.Int)
                MemoryMarshal.Write(target, checked((int)property.Default[0]));
            else
            {
                var components = MemoryMarshal.Cast<byte, float>(target);
                for (int i = 0; i < components.Length; i++) components[i] = (float)property.Default[i];
            }
        }
    }

    private static bool HasOutput(ShaderVariable[] outputs, ShaderVariable input)
    {
        foreach (var output in outputs)
            if (output.Location == input.Location && output.Format == input.Format) return true;
        return false;
    }

    private static ShaderBinding[] MergeBindings(ShaderBinding[] vertex, ShaderBinding[] fragment)
    {
        if (vertex.Length + fragment.Length == 0) return [];
        ShaderBinding[] bindings = [.. vertex, .. fragment];
        Array.Sort(bindings, static (a, b) =>
        {
            int set = a.Set.CompareTo(b.Set);
            if (set != 0) return set;
            int slot = a.Binding.CompareTo(b.Binding);
            // Keep the vertex name for a shared binding, regardless of input order.
            return slot != 0 ? slot : ((uint)a.Stages).CompareTo((uint)b.Stages);
        });
        int count = 0;
        foreach (var item in bindings)
        {
            if (count == 0 || bindings[count - 1].Set != item.Set || bindings[count - 1].Binding != item.Binding)
            {
                bindings[count++] = item;
                continue;
            }
            var prior = bindings[count - 1];
            if (prior.Type != item.Type || prior.Count != item.Count || prior.BlockSize != item.BlockSize ||
                (prior.Stages & item.Stages) != 0 || !prior.Fields.AsSpan().SequenceEqual(item.Fields))
                throw new InvalidDataException($"Incompatible descriptors at set {item.Set}, binding {item.Binding}.");
            bindings[count - 1] = prior with { Stages = prior.Stages | item.Stages };
        }
        if (count != bindings.Length) Array.Resize(ref bindings, count);
        return bindings;
    }

    private static ShaderPushRange[] MergePushConstants(ShaderPushRange[] vertex, ShaderPushRange[] fragment)
    {
        // Each validated stage contributes at most one range. Preserve stage order for distinct ranges.
        if (vertex.Length == 0) return fragment.Length == 0 ? [] : [fragment[0]];
        if (fragment.Length == 0) return [vertex[0]];
        var a = vertex[0];
        var b = fragment[0];
        return a.Offset == b.Offset && a.Size == b.Size ? [a with { Stages = a.Stages | b.Stages }] : [a, b];
    }

    private static void CheckStage(ShaderStageInfo stage, ShaderStageFlags expected)
    {
        if (stage == null || stage.Stage != expected || stage.Bindings == null ||
            stage.Inputs == null || stage.Outputs == null || stage.PushConstants is not { Length: <= 1 })
            throw new InvalidDataException($"Invalid {expected} layout.");
        foreach (var b in stage.Bindings)
            if (b == null || b.Stages != expected || b.Set >= 32 || b.Count == 0 ||
                !Enum.IsDefined(b.Type) || b.Fields == null || Array.IndexOf(b.Fields, null) >= 0)
                throw new InvalidDataException($"Invalid {expected} descriptor.");
        foreach (var p in stage.PushConstants)
            if (p == null || p.Stages != expected || p.Size == 0 ||
                (p.Size | p.Offset) % 4 != 0 || (ulong)p.Offset + p.Size > uint.MaxValue ||
                p.Fields == null || Array.IndexOf(p.Fields, null) >= 0)
                throw new InvalidDataException($"Invalid {expected} push constant range.");
        CheckLocations(stage.Inputs, expected);
        CheckLocations(stage.Outputs, expected);
    }

    private static void CheckLocations(ShaderVariable[] variables, ShaderStageFlags expected)
    {
        ulong used = 0;
        HashSet<uint>? high = null;
        foreach (var v in variables)
        {
            if (v == null || v.Format == Format.Undefined || !Enum.IsDefined(v.Format))
                throw new InvalidDataException($"Invalid {expected} input or output.");
            if (v.Location < 64)
            {
                ulong bit = 1ul << (int)v.Location;
                if ((used & bit) == 0)
                {
                    used |= bit;
                    continue;
                }
            }
            else if ((high ??= []).Add(v.Location)) continue;
            throw new InvalidDataException($"Duplicate {expected} location {v.Location}.");
        }
    }
}
