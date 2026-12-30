using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]

namespace Toy3D.Assets.Build;

// The C shim exposes plain, borrowed lists. The importer never retains a pointer in a managed asset.
internal static unsafe partial class FbxNative
{
    internal readonly record struct View(nint Data, nuint Length)
    {
        public int Count => checked((int)Length);
        public ReadOnlySpan<T> As<T>() where T : unmanaged => new((void*)Data, Count);
        public override string ToString() => Encoding.UTF8.GetString(As<byte>());
    }

    internal readonly record struct V3(double X, double Y, double Z)
    {
        public Vector3 Value => new((float)X, (float)Y, (float)Z);
    }
    internal readonly record struct V4(double X, double Y, double Z, double W)
    {
        public Quaternion Rotation => new((float)X, (float)Y, (float)Z, (float)W);
        public Vector4 Value => new((float)X, (float)Y, (float)Z, (float)W);
    }
    internal readonly record struct Matrix(V3 X, V3 Y, V3 Z, V3 T)
    {
        public Matrix4x4 Value => new((float)X.X, (float)X.Y, (float)X.Z, 0,
            (float)Y.X, (float)Y.Y, (float)Y.Z, 0, (float)Z.X, (float)Z.Y, (float)Z.Z, 0,
            (float)T.X, (float)T.Y, (float)T.Z, 1);
    }

    internal readonly record struct Scene(View Elements, View Links, View Files, nint Root, double Fps, int Version, int Nodes);
    internal readonly record struct Element(View Name, nint Dom, int Type, int Id, int Index);
    internal readonly record struct Link(nint Source, nint Destination, View SourceName, View DestinationName);
    internal readonly record struct Dom(View Name, View Children, View Values);
    internal readonly record struct Value(int Type, View Text, View Bytes, long Integer, double Number);
    internal readonly record struct Node(V3 Position, V4 Rotation, V3 Scale, View Materials,
        int Parent, int Mesh, int Camera, int Light, int Bone, int Visible);
    internal readonly record struct Mesh(nuint Corners, nuint Indices, nuint Parts);
    internal readonly record struct Part(int Count, int Slot);
    internal readonly record struct Media(View Relative, View Absolute, View Content);
    internal readonly record struct Material(V3 Color, V3 Emission, double Opacity, double Roughness, double Metalness, View Textures);
    internal readonly record struct Binding(View Property, View ShaderProperty, nint Texture);
    internal readonly record struct Texture(View UV, View Files, int File, int Video, int U, int V);
    internal readonly record struct Baked(View Nodes, View Elements, double Start, double End);
    internal readonly record struct TransformKeys(int Index, int Element, byte ConstantPosition, byte ConstantRotation,
        byte ConstantScale, View Translations, View Rotations, View Scales);
    internal readonly record struct PropertyKeys(int Element, View Properties);
    internal readonly record struct Property(View Name, byte Constant, View Keys);
    internal readonly record struct Key3(double Time, V3 Value, int Flags);
    internal readonly record struct Key4(double Time, V4 Value, int Flags);
    internal readonly record struct BlendKey(nint Shape, double Weight, double Effective);
    internal readonly record struct Cluster(Matrix InverseBind, Matrix BindWorld, View Vertices, View Weights, int Bone);
    internal readonly record struct Shape(View Vertices, View Positions, View Normals, View Weights);
    internal readonly record struct Camera(double Fov, double Near, double Far, double Aspect, double Ortho, double Focal, int Projection);
    internal readonly record struct Light(V3 Color, V3 Direction, double Intensity, double Inner, double Outer, int Type, int Shadows);

    private const string Library = "Toy3D.Fbx";

    [LibraryImport(Library, EntryPoint = "fbx_open")]
    internal static partial nint Open(byte* data, nuint size, out Scene scene, byte* error, nuint capacity);
    [LibraryImport(Library, EntryPoint = "fbx_close")]
    internal static partial void Close(nint scene);
    [LibraryImport(Library, EntryPoint = "fbx_element")]
    internal static partial void ElementInfo(nint element, out Element info);
    [LibraryImport(Library, EntryPoint = "fbx_id")]
    internal static partial int Id(nint element);
    [LibraryImport(Library, EntryPoint = "fbx_node")]
    internal static partial void NodeInfo(nint node, out Node info);
    [LibraryImport(Library, EntryPoint = "fbx_mesh")]
    internal static partial void MeshInfo(nint mesh, out Mesh info);
    [LibraryImport(Library, EntryPoint = "fbx_geometry")]
    internal static partial nuint Geometry(nint mesh, Vertex* vertices, uint* points, uint* remap,
        uint* indices, Part* parts);
    [LibraryImport(Library, EntryPoint = "fbx_file")]
    internal static partial void FileInfo(nint scene, nuint index, out Media info);
    [LibraryImport(Library, EntryPoint = "fbx_media")]
    internal static partial void MediaInfo(nint element, out Media info);
    [LibraryImport(Library, EntryPoint = "fbx_material")]
    internal static partial void MaterialInfo(nint material, out Material info);
    [LibraryImport(Library, EntryPoint = "fbx_texture")]
    internal static partial void TextureInfo(nint texture, out Texture info);
    [LibraryImport(Library, EntryPoint = "fbx_bake")]
    internal static partial Baked* Bake(nint stack, byte* error, nuint capacity);
    [LibraryImport(Library, EntryPoint = "fbx_unbake")]
    internal static partial void Unbake(Baked* animation);
    [LibraryImport(Library, EntryPoint = "fbx_cluster")]
    internal static partial void ClusterInfo(nint cluster, out Cluster info);
    [LibraryImport(Library, EntryPoint = "fbx_blend")]
    internal static partial double BlendInfo(nint channel, out View keys);
    [LibraryImport(Library, EntryPoint = "fbx_shape")]
    internal static partial void ShapeInfo(nint shape, out Shape info);
    [LibraryImport(Library, EntryPoint = "fbx_camera")]
    internal static partial void CameraInfo(nint camera, out Camera info);
    [LibraryImport(Library, EntryPoint = "fbx_light")]
    internal static partial void LightInfo(nint light, out Light info);
}
