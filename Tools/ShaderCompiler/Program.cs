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

    var stats = new ShaderCompiler(glslc).CompileVariants(args[0], args[1], overrides);
    Console.WriteLine($"{Path.GetFileName(args[0])}: {stats.Variants} variants, " +
        $"{stats.UniqueStages}/{stats.Variants * 2} unique stages, " +
        $"{stats.PropertySets} property sets, {stats.StageLayouts} stage layouts, SPIR-V {stats.TotalBytes} -> {stats.UniqueBytes} bytes.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{args[0]}: error: {ex.Message}");
    return 1;
}
