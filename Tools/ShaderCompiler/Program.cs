using System.Globalization;
using Toy3D.Shaders.Compiler;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Toy3D.ShaderCompiler file.shader output-directory [--glslc path] [-DNAME=value ...]");
    return 2;
}

try
{
    var glslc = "glslc";
    var overrides = new Dictionary<string, int>();
    for (int i = 2; i < args.Length; i++)
    {
        if (args[i] == "--glslc" && i + 1 < args.Length)
            glslc = args[++i];
        else if (!args[i].StartsWith("-D", StringComparison.Ordinal) || args[i][2..].Split('=') is not [var key, var text] ||
            !int.TryParse(text, CultureInfo.InvariantCulture, out var value) || !overrides.TryAdd(key, value))
            throw new ArgumentException($"Invalid or duplicate option '{args[i]}'.");
    }

    var shader = new ShaderCompiler(glslc).Compile(args[0], overrides);
    Directory.CreateDirectory(args[1]);
    var stem = Path.Combine(args[1], Path.GetFileNameWithoutExtension(args[0]));
    File.WriteAllBytes(stem + ".vert.spv", shader.Vertex.Spirv);
    File.WriteAllBytes(stem + ".frag.spv", shader.Fragment.Spirv);
    var info = shader.Interface;
    Console.WriteLine($"{info.Definition.Name}/{info.Definition.Pass}: {info.Definition.Properties.Length} properties, " +
        $"{info.Bindings.Length} descriptors, {info.PushConstants.Length} push ranges.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{args[0]}: error: {ex.Message}");
    return 1;
}
