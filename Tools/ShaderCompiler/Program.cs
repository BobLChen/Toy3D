using Toy3D.Shaders.Compiler;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Toy3D.ShaderCompiler file.shader output-directory [--glslc path] [-DKEYWORD ...]");
    return 2;
}

try
{
    if (args is ["--build" or "--kernels", var manifest, var directory, var tool])
    {
        ShaderBuild.Run(manifest, directory, tool, kernels: args[0] == "--kernels");
        return 0;
    }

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
    ShaderBuild.Report(args[0], stats);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{args[0]}: error: {ex.Message}");
    return 1;
}
