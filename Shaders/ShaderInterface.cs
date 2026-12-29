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

public sealed record ShaderDefinition(string Name, ShaderProperty[] Properties, Dictionary<string, int> Defines,
    string Pass, string Vertex, string Fragment)
{
    public const int MaxVariants = 1024;
    public Dictionary<string, int[]> DefineOptions { get; init; } = new(StringComparer.Ordinal);

    [JsonIgnore]
    public int VariantCount
    {
        get
        {
            int count = 1;
            foreach (var options in DefineOptions.Values)
            {
                if (options == null || options.Length < 2 || options.Length > MaxVariants / count)
                    throw new InvalidDataException($"Expected at least two choices per macro and at most {MaxVariants} variants.");
                count *= options.Length;
            }
            return count;
        }
    }

    // A mixed-radix index keeps the on-disk lookup independent of dictionary iteration order.
    public int VariantIndex(IReadOnlyDictionary<string, int> overrides)
    {
        foreach (var (name, value) in overrides)
        {
            if (!Defines.TryGetValue(name, out var current))
                throw new InvalidDataException($"Unknown macro '{name}'.");
            if (!DefineOptions.ContainsKey(name) && value != current)
                throw new InvalidDataException($"Macro '{name}' is fixed at {current}.");
        }

        int index = 0;
        foreach (var name in DefineOptions.Keys.Order(StringComparer.Ordinal))
        {
            var options = DefineOptions[name];
            var value = overrides.TryGetValue(name, out var selected) ? selected : options[0];
            var digit = Array.IndexOf(options, value);
            if (digit < 0) throw new InvalidDataException($"Invalid value for '{name}': {value}.");
            index = index * options.Length + digit;
        }
        return index;
    }

    public ShaderDefinition Variant(int index)
    {
        if ((uint)index >= VariantCount) throw new ArgumentOutOfRangeException(nameof(index));
        var selected = new Dictionary<string, int>(Defines, StringComparer.Ordinal);
        foreach (var name in DefineOptions.Keys.OrderDescending(StringComparer.Ordinal))
        {
            var options = DefineOptions[name];
            selected[name] = options[index % options.Length];
            index /= options.Length;
        }
        return this with { Defines = selected };
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Pass) ||
            string.IsNullOrWhiteSpace(Vertex) || string.IsNullOrWhiteSpace(Fragment))
            throw new InvalidDataException("A named shader, pass and both entry points are required.");
        _ = VariantCount;
        foreach (var (name, options) in DefineOptions)
            if (!Defines.TryGetValue(name, out var value) || !options.Contains(value) ||
                options.Distinct().Count() != options.Length)
                throw new InvalidDataException($"Invalid or duplicate choices for macro '{name}'.");
        var names = new HashSet<string>(Defines.Keys, StringComparer.Ordinal);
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
