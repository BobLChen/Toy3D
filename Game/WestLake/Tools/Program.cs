using WestLake;

if (args is not [var input, var output]) throw new ArgumentException("Expected the fresh Arnis directory and a new output directory.");
if (Path.Exists(output)) throw new IOException("Output already exists.");
var map = new Anvil();
map.Process(input);
if (map.Lake.Get(220, Lake.Sea, 300) != Tile.Water || map.Lake.Get(416, Lake.Sea, 280) != Tile.Water)
    throw new InvalidDataException("Incompatible lake elevation. Check the Arnis inputs before applying these landmarks.");
new Landmarks(map).Build();
string java = Path.Combine(output, "WestLake-Duanqiao");
map.Process(input, java);
File.Copy(Path.Combine(AppContext.BaseDirectory, "CREDITS.txt"), Path.Combine(java, "CREDITS.txt"));
var check = new Anvil();
check.Process(java);
var a = map.Lake.Blocks;
var b = check.Lake.Blocks;
if (!a.AsSpan().SequenceEqual(b))
{
    int i = a.AsSpan().CommonPrefixLength(b);
    throw new InvalidDataException($"Mismatch at {i % Lake.Width}, {i / Lake.Plane}, {i / Lake.Width % Lake.Depth}: {a[i]} → {b[i]}.");
}
string pack = Path.Combine(output, "WestLake.vxl");
check.Lake.Write(pack);
if (!Lake.Read(pack).Blocks.AsSpan().SequenceEqual(a)) throw new InvalidDataException("Bad voxel pack.");
Console.WriteLine($"PASS · {a.Length} cells round-tripped through Java Anvil and Toy3D · {new FileInfo(pack).Length} bytes");
