using Toy3D.Assets;
using Toy3D.Assets.Build;

if (args is ["--new", var directory])
{
    var project = StarterProject.Create(directory);
    Console.WriteLine($"Created {project.Root}");
    return;
}
if (args is not [var root]) throw new ArgumentException("Usage: Toy3D.AssetBuilder [--new] <project directory>");
var result = new ProjectBuilder(new ProjectPaths(root)).Build();
Console.WriteLine($"Assets · {result.Built} built · {result.Reused} reused");
