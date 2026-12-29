using Toy3D.Assets;
using Toy3D.Assets.Build;

if (args is not [var root]) throw new ArgumentException("Usage: Toy3D.AssetBuilder <project directory>");
var result = new ProjectBuilder(new ProjectPaths(root)).Build();
Console.WriteLine($"Assets · {result.Built} built · {result.Reused} reused");
