using Toy3D.Assets;
using Toy3D.Assets.Build;

if (args is ["--new", var directory])
{
    var project = StarterProject.Create(directory);
    Console.WriteLine($"Created {project.Root}");
    return;
}
if (args is ["--import", var target, _, ..])
{
    var builder = new ProjectBuilder(new ProjectPaths(target));
    foreach (var file in args.Skip(2))
    {
        var asset = builder.Import(file);
        Console.WriteLine($"Imported {asset.Path} · {asset.Id} · {asset.Dependencies.Length} dependencies");
    }
    return;
}
if (args is not [var root]) throw new ArgumentException("Usage: Toy3D.AssetBuilder [--new] <project> | --import <project> <file> ...");
var result = new ProjectBuilder(new ProjectPaths(root)).Build();
Console.WriteLine($"Assets · {result.Built} built · {result.Reused} reused");
