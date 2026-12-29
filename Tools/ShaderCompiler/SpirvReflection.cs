using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.SPIRV.Reflect;
using Vk = Silk.NET.Vulkan;

namespace Toy3D.Shaders.Compiler;

internal static unsafe class SpirvReflection
{
    internal static ShaderStageInfo Read(byte[] code)
    {
        using var api = Reflect.GetApi();
        ReflectShaderModule module;
        fixed (byte* bytes = code)
        {
            var result = api.CreateShaderModule((nuint)code.Length, bytes, &module);
            if (result != Result.Success) throw new InvalidDataException($"SPIRV-Reflect failed: {result}.");
        }
        try
        {
            var stage = (Vk.ShaderStageFlags)module.ShaderStage;
            var bindings = new ShaderBinding[module.DescriptorBindingCount];
            for (int i = 0; i < bindings.Length; i++)
            {
                var b = module.DescriptorBindings[i];
                if (b.Count == 0)
                    throw new InvalidDataException($"Runtime descriptor array at {b.Set}/{b.Binding} needs a capacity policy.");
                bindings[i] = new(Name(b.Name), b.Set, b.Binding, (Vk.DescriptorType)b.DescriptorType, b.Count,
                    stage, b.Block.Size, Fields(b.Block));
            }

            var ranges = new ShaderPushRange[module.PushConstantBlockCount];
            for (int i = 0; i < ranges.Length; i++)
            {
                var block = module.PushConstantBlocks[i];
                var fields = Fields(block);
                // SPIRV-Reflect pads block sizes. A push range ends at the last member, not the tail padding.
                var start = fields.Min(f => f.Offset) & ~3u;
                var end = checked((fields.Max(f => checked(f.Offset + f.Size)) + 3) & ~3u);
                ranges[i] = new(Name(block.Name), start, end - start, stage, fields);
            }

            return new(stage, Variables(module.InputVariables, module.InputVariableCount),
                Variables(module.OutputVariables, module.OutputVariableCount), bindings, ranges,
                Convert.ToHexString(SHA256.HashData(code)));
        }
        finally { api.DestroyShaderModule(&module); }
    }

    private static ShaderVariable[] Variables(InterfaceVariable** items, uint count)
    {
        var variables = new List<ShaderVariable>();
        for (int i = 0; i < count; i++)
        {
            var item = *items[i];
            if ((item.DecorationFlags & (uint)DecorationFlagBits.BuiltIn) != 0) continue;
            if (item.Location == uint.MaxValue || item.Array.DimsCount > 0 || item.Numeric.Matrix.ColumnCount > 0)
                throw new InvalidDataException($"Expected a scalar or vector at one location: {Name(item.Name)}.");
            variables.Add(new(Name(item.Name), item.Location, (Vk.Format)item.Format));
        }
        return variables.OrderBy(v => v.Location).ToArray();
    }

    private static ShaderField[] Fields(BlockVariable block)
    {
        var fields = new ShaderField[block.MemberCount];
        for (int i = 0; i < fields.Length; i++)
        {
            var field = block.Members[i];
            fields[i] = new(Name(field.Name), TypeName(field), field.Offset, field.Size);
        }
        return fields;
    }

    private static string TypeName(BlockVariable field)
    {
        var type = field.TypeDescription;
        if (type == null) return "unknown";
        var flags = (TypeFlagBits)type->TypeFlags;
        var numeric = field.Numeric;
        if ((flags & TypeFlagBits.Array) != 0) return "array";
        if ((flags & TypeFlagBits.Struct) != 0) return Name(type->TypeName);
        if ((flags & TypeFlagBits.Matrix) != 0)
            return $"mat{numeric.Matrix.ColumnCount}x{numeric.Matrix.RowCount}";
        var vector = numeric.Vector.ComponentCount;
        if (numeric.Scalar.Width != 32) return type->Op.ToString();
        if ((flags & TypeFlagBits.Float) != 0) return vector > 1 ? $"vec{vector}" : "float";
        if ((flags & TypeFlagBits.Int) != 0)
            return vector > 1
                ? (numeric.Scalar.Signedness == 0 ? "uvec" : "ivec") + vector
                : numeric.Scalar.Signedness == 0 ? "uint" : "int";
        return type->Op.ToString();
    }

    private static string Name(byte* name) => Marshal.PtrToStringUTF8((nint)name) ?? "";
}
