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
            Default.Length != count || !Default.All(n => float.IsFinite((float)n)) ||
            Kind == PropertyKind.Int && (Default[0] != Math.Truncate(Default[0]) || Default[0] is < int.MinValue or > int.MaxValue) ||
            Kind == PropertyKind.Range && !(Minimum < Maximum && Default[0] >= Minimum && Default[0] <= Maximum))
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
            int count = 1;
            foreach (var set in KeywordSets)
            {
                if (set == null || set.Keywords.Length == 0 || set.Keywords.Length > MaxVariants / count)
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
            var names = new List<string>();
            int index = SelectedVariant;
            for (int i = KeywordSets.Length - 1; i >= 0; i--)
            {
                var options = KeywordSets[i].Keywords;
                var keyword = options[index % options.Length];
                if (keyword != ShaderKeywordSet.Off) names.Add(keyword);
                index /= options.Length;
            }
            names.Reverse();
            return names.ToArray();
        }
    }

    // Each pragma contributes one digit in declaration order. A missing set uses its
    // disabled state when available, otherwise the first keyword is mandatory.
    public int VariantIndex(IEnumerable<string> keywords)
    {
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

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in KeywordSets)
        {
            if (!Enum.IsDefined(set.Kind) || set.Keywords is [ShaderKeywordSet.Off] ||
                set.Keywords.Count(k => k == ShaderKeywordSet.Off) > 1)
                throw new InvalidDataException("Invalid shader keyword set.");
            foreach (var keyword in set.Keywords)
            {
                if (keyword == ShaderKeywordSet.Off) continue;
                if (string.IsNullOrEmpty(keyword) || char.IsAsciiDigit(keyword[0]) || keyword.All(c => c == '_') ||
                    keyword.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c)) || !names.Add(keyword))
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

    public ShaderInterface(ShaderDefinition definition, ShaderStageInfo vertex, ShaderStageInfo fragment)
    {
        definition.Validate();
        CheckStage(vertex, ShaderStageFlags.VertexBit);
        CheckStage(fragment, ShaderStageFlags.FragmentBit);
        foreach (var input in fragment.Inputs)
            if (!vertex.Outputs.Any(output => output.Location == input.Location && output.Format == input.Format))
                throw new InvalidDataException($"Stage interface mismatch at fragment input {input.Location}.");

        Definition = definition;
        Vertex = vertex;
        Fragment = fragment;
        var bindings = new Dictionary<(uint, uint), ShaderBinding>();
        foreach (var binding in vertex.Bindings.Concat(fragment.Bindings))
        {
            var key = (binding.Set, binding.Binding);
            if (!bindings.TryGetValue(key, out var previous))
                bindings.Add(key, binding);
            else if (previous.Type != binding.Type || previous.Count != binding.Count ||
                     previous.BlockSize != binding.BlockSize || !previous.Fields.SequenceEqual(binding.Fields) ||
                     (previous.Stages & binding.Stages) != 0)
                throw new InvalidDataException($"Incompatible descriptors at set {key.Set}, binding {key.Binding}.");
            else
                bindings[key] = previous with { Stages = previous.Stages | binding.Stages };
        }
        Bindings = bindings.Values.OrderBy(b => b.Set).ThenBy(b => b.Binding).ToArray();
        PushConstants = vertex.PushConstants.Concat(fragment.PushConstants)
            .GroupBy(p => (p.Offset, p.Size))
            .Select(g => g.First() with { Stages = g.Aggregate((ShaderStageFlags)0, (flags, p) => flags | p.Stages) })
            .ToArray();

        if (definition.Properties.Length == 0) return;
        var materials = Bindings.Where(b => b.Name == "material").ToArray();
        if (materials is not [{ Type: DescriptorType.UniformBuffer, Count: 1, BlockSize: > 0 and <= 65536 }])
            throw new InvalidDataException("Properties require one uniform block instance named 'material'.");
        Material = materials[0];
        foreach (var property in definition.Properties)
        {
            var type = property.Kind switch
            {
                PropertyKind.Color or PropertyKind.Vector => "vec4",
                PropertyKind.Int => "int",
                _ => "float",
            };
            if (!Material.Fields.Any(f => f.Name == property.Name && f.Type == type &&
                f.Size == property.Default.Length * sizeof(float) && (ulong)f.Offset + f.Size <= Material.BlockSize))
                throw new InvalidDataException($"Expected {type} material.{property.Name} in compiled layout.");
        }
    }

    // Copy by reflected offset. Padding and non-exposed fields stay zero.
    public byte[] CreateMaterialDefaults()
    {
        if (Material == null) return [];
        var data = new byte[Material.BlockSize];
        foreach (var property in Definition.Properties)
        {
            var field = Material.Fields.Single(f => f.Name == property.Name);
            var target = data.AsSpan((int)field.Offset, (int)field.Size);
            if (property.Kind == PropertyKind.Int)
                MemoryMarshal.Write(target, checked((int)property.Default[0]));
            else
            {
                var components = MemoryMarshal.Cast<byte, float>(target);
                for (int i = 0; i < components.Length; i++) components[i] = (float)property.Default[i];
            }
        }
        return data;
    }

    private static void CheckStage(ShaderStageInfo stage, ShaderStageFlags expected)
    {
        if (stage.Stage != expected || stage.PushConstants.Length > 1 ||
            stage.Bindings.Any(b => b == null || b.Stages != expected || b.Set >= 32 || b.Count == 0 ||
                !Enum.IsDefined(b.Type) || b.Fields.Any(f => f == null)) ||
            stage.PushConstants.Any(p => p == null || p.Stages != expected || p.Size == 0 ||
                (p.Size | p.Offset) % 4 != 0 || (ulong)p.Offset + p.Size > uint.MaxValue || p.Fields.Any(f => f == null)))
            throw new InvalidDataException($"Invalid {expected} layout.");
        foreach (var variables in new[] { stage.Inputs, stage.Outputs })
        {
            var locations = new HashSet<uint>();
            if (variables.Any(v => v == null || !locations.Add(v.Location) ||
                v.Format == Format.Undefined || !Enum.IsDefined(v.Format)))
                throw new InvalidDataException($"Invalid {expected} input or output.");
        }
    }
}
