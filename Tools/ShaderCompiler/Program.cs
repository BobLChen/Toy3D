using Toy3D.Shaders.Compiler;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Toy3D.ShaderCompiler file.shader output-directory [--glslc path] [-DKEYWORD ...]");
    return 2;
}

try
{
    var glslc = "glslc";
    var keywords = new List<string>();
    for (int i = 2; i < args.Length; i++)
    {
        if (args[i] == "--glslc" && i + 1 < args.Length)
            glslc = args[++i];
        else if (args[i].StartsWith("-D", StringComparison.Ordinal) && args[i].Length > 2)
            keywords.Add(args[i][2..]);
        else
            throw new ArgumentException($"Invalid option '{args[i]}'.");
    }

    var stats = new ShaderCompiler(glslc).CompileVariants(args[0], args[1], keywords);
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
