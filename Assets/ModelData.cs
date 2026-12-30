using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Assets;

// Element numbers are local to one document. Asset IDs survive reload and address independent files.
public enum ModelElementType : byte
{
    Unknown, Node, Mesh, Light, Camera, Bone, Empty, LineCurve, NurbsCurve, NurbsSurface, NurbsTrimSurface,
    NurbsTrimBoundary, ProceduralGeometry, StereoCamera, CameraSwitcher, Marker, LodGroup, SkinDeformer,
    SkinCluster, BlendDeformer, BlendChannel, BlendShape, CacheDeformer, CacheFile, Material, Texture, Video,
    Shader, ShaderBinding, AnimationStack, AnimationLayer, AnimationValue, AnimationCurve, DisplayLayer,
    SelectionSet, SelectionNode, Character, Constraint, AudioLayer, AudioClip, Pose, MetadataObject,
}

public readonly record struct ModelElement(ModelElementType Type, string Name, Guid Asset);
public readonly record struct ModelConnection(int From, int To, string FromProperty, string ToProperty);
public readonly record struct ModelNode(int Element, int Parent, Vector3 Position, Quaternion Rotation, Vector3 Scale,
    bool Visible, Guid Mesh, Guid[] Materials, Guid Camera, Guid Light, Guid Bone);

public readonly record struct ModelMorphKey(int Shape, float Weight);
public sealed record ModelMorphChannel(int Element, float Default, ModelMorphKey[] Keys);

public sealed record ModelSceneData(int SourceVersion, double FramesPerSecond, ModelNode[] Nodes,
    ModelElement[] Elements, ModelConnection[] Connections)
{
    public ModelMorphChannel[] Morphs { get; init; } = [];

    public void Save(Stream output) => AssetFile.Write(output, AssetKind.ModelScene, fields =>
    {
        fields.Field(1, w => { w.Write(SourceVersion); w.Write(FramesPerSecond); });
        fields.Field(2, w =>
        {
            w.Write7BitEncodedInt(Elements.Length);
            foreach (var e in Elements)
            {
                w.Write((byte)e.Type);
                w.Write(e.Name);
                w.WriteGuid(e.Asset);
            }
        });
        fields.Field(3, w =>
        {
            w.Write7BitEncodedInt(Nodes.Length);
            foreach (var n in Nodes)
            {
                w.Write7BitEncodedInt(n.Element);
                w.Write7BitEncodedInt(n.Parent + 1);
                w.Vector(n.Position);
                w.Vector(new Vector4(n.Rotation.X, n.Rotation.Y, n.Rotation.Z, n.Rotation.W));
                w.Vector(n.Scale);
                w.Write(n.Visible);
                w.WriteGuid(n.Mesh);
                w.Write7BitEncodedInt(n.Materials.Length);
                foreach (var m in n.Materials) w.WriteGuid(m);
                w.WriteGuid(n.Camera);
                w.WriteGuid(n.Light);
                w.WriteGuid(n.Bone);
            }
        });
        fields.Field(4, w =>
        {
            w.Write7BitEncodedInt(Connections.Length);
            foreach (var c in Connections)
            {
                w.Write7BitEncodedInt(c.From);
                w.Write7BitEncodedInt(c.To);
                w.Write(c.FromProperty);
                w.Write(c.ToProperty);
            }
        }, required: false);
        if (Morphs.Length > 0)
            fields.Field(5, w =>
            {
                w.Write7BitEncodedInt(Morphs.Length);
                foreach (var channel in Morphs)
                {
                    w.Write7BitEncodedInt(channel.Element);
                    w.Write(channel.Default);
                    w.Write7BitEncodedInt(channel.Keys.Length);
                    foreach (var key in channel.Keys)
                    {
                        w.Write7BitEncodedInt(key.Shape);
                        w.Write(key.Weight);
                    }
                }
            }, required: false);
    });

    public static ModelSceneData Load(AssetReader file, bool includeConnections = true)
    {
        file.Expect(1, 2, 3, 4, 5);
        var (version, fps) = file.Read(1, r => (r.ReadInt32(), r.ReadDouble()));
        AssetFile.Check(double.IsFinite(fps) && fps >= 0);
        var elements = file.Read(2, r =>
        {
            var array = new ModelElement[r.Count(1_000_000, 18)];
            for (int i = 0; i < array.Length; ++i)
                array[i] = new((ModelElementType)r.ReadByte(), r.Text(), r.ReadGuid());
            return array;
        });
        var nodes = file.Read(3, r =>
        {
            var array = new ModelNode[r.Count(elements.Length, 108)];
            var depths = new byte[array.Length];
            for (int i = 0; i < array.Length; ++i)
            {
                int element = r.Read7BitEncodedInt(), parent = checked(r.Read7BitEncodedInt() - 1);
                AssetFile.Check((uint)element < elements.Length && elements[element].Type == ModelElementType.Node &&
                    (i == 0 ? parent == -1 : parent >= 0 && parent < i && depths[parent] < 128));
                if (i > 0) depths[i] = (byte)(depths[parent] + 1);
                var position = r.Vector3();
                var q = r.Vector4();
                AssetFile.Check(q.LengthSquared() > 0);
                var scale = r.Vector3();
                bool visible = r.ReadBoolean();
                var mesh = r.ReadGuid();
                var materials = new Guid[r.Count(65536, 16)];
                for (int j = 0; j < materials.Length; j++) materials[j] = r.ReadGuid();
                array[i] = new(element, parent, position, new(q.X, q.Y, q.Z, q.W), scale, visible, mesh, materials,
                    r.ReadGuid(), r.ReadGuid(), r.ReadGuid());
            }
            AssetFile.Check(array.Length > 0);
            return array;
        });
        ModelConnection[] links = !includeConnections || !file.Has(4) ? [] : file.Read(4, r =>
        {
            var array = new ModelConnection[r.Count(2_000_000, 4)];
            for (int i = 0; i < array.Length; ++i)
            {
                int from = r.Read7BitEncodedInt(), to = r.Read7BitEncodedInt();
                AssetFile.Check((uint)from < elements.Length && (uint)to < elements.Length);
                array[i] = new(from, to, r.Text(), r.Text());
            }
            return array;
        });
        ModelMorphChannel[] morphs = !includeConnections || !file.Has(5) ? [] : file.Read(5, r =>
        {
            var array = new ModelMorphChannel[r.Count(elements.Length, 6)];
            for (int i = 0; i < array.Length; i++)
            {
                int index = r.Read7BitEncodedInt();
                AssetFile.Check((uint)index < elements.Length && elements[index].Type == ModelElementType.BlendChannel);
                float value = r.Real();
                var keys = new ModelMorphKey[r.Count(65536, 5)];
                for (int j = 0; j < keys.Length; j++)
                {
                    int shape = r.Read7BitEncodedInt();
                    AssetFile.Check((uint)shape < elements.Length && elements[shape].Type == ModelElementType.BlendShape);
                    keys[j] = new(shape, r.Real());
                }
                array[i] = new(index, value, keys);
            }
            return array;
        });
        return new(version, fps, nodes, elements, links) { Morphs = morphs };
    }
}

public readonly record struct ModelTexture(string Property, string ShaderProperty, string UV, Guid Texture,
    TextureUsage Usage, WrapMode U, WrapMode V);

public sealed record ModelMaterialData(Vector4 BaseColor, Vector3 Emission, float Roughness, float Metallic,
    ModelTexture[] Textures)
{
    public void Write(AssetWriter fields)
    {
        fields.Field(1, w =>
        {
            w.Vector(BaseColor);
            w.Vector(Emission);
            w.Write(Roughness);
            w.Write(Metallic);
        });
        fields.Field(2, w =>
        {
            w.Write7BitEncodedInt(Textures.Length);
            foreach (var t in Textures)
            {
                w.Write(t.Property);
                w.Write(t.ShaderProperty);
                w.Write(t.UV);
                w.WriteGuid(t.Texture);
                w.Write((byte)t.Usage);
                w.Write((byte)t.U);
                w.Write((byte)t.V);
            }
        });
    }

    public static ModelMaterialData Load(AssetReader file)
    {
        file.Expect(1, 2);
        var (color, emission, roughness, metallic) = file.Read(1, r => (r.Vector4(), r.Vector3(), r.Real(), r.Real()));
        var textures = file.Read(2, r =>
        {
            var array = new ModelTexture[r.Count(65536, 22)];
            for (int i = 0; i < array.Length; i++)
            {
                var t = new ModelTexture(r.Text(), r.Text(), r.Text(), r.ReadGuid(), (TextureUsage)r.ReadByte(),
                    (WrapMode)r.ReadByte(), (WrapMode)r.ReadByte());
                AssetFile.Check(Enum.IsDefined(t.Usage) && Enum.IsDefined(t.U) && Enum.IsDefined(t.V));
                array[i] = t;
            }
            return array;
        });
        return new(color, emission, roughness, metallic, textures);
    }
}

public sealed record CameraData(float VerticalFov, float Near, float Far, float Aspect, float OrthoExtent,
    float FocalLength, bool Orthographic)
{
    public void Write(AssetWriter fields) => fields.Field(1, w =>
    {
        w.Write(VerticalFov); w.Write(Near); w.Write(Far); w.Write(Aspect);
        w.Write(OrthoExtent); w.Write(FocalLength); w.Write(Orthographic);
    });

    public static CameraData Load(AssetReader file)
    {
        file.Expect(1);
        return file.Read(1, r => new CameraData(r.Real(), r.Real(), r.Real(), r.Real(), r.Real(), r.Real(), r.ReadBoolean()));
    }
}

public enum ModelLightType : byte { Point, Directional, Spot, Area, Volume }
public sealed record LightData(Vector3 Color, Vector3 Direction, float Intensity, float Inner, float Outer,
    ModelLightType Type, bool Shadows)
{
    public void Write(AssetWriter fields) => fields.Field(1, w =>
    {
        w.Vector(Color); w.Vector(Direction); w.Write(Intensity); w.Write(Inner);
        w.Write(Outer); w.Write((byte)Type); w.Write(Shadows);
    });

    public static LightData Load(AssetReader file)
    {
        file.Expect(1);
        return file.Read(1, r => new LightData(r.Vector3(), r.Vector3(), r.Real(), r.Real(), r.Real(),
            (ModelLightType)r.ReadByte(), r.ReadBoolean()));
    }
}

internal static class ModelBinary
{
    internal static void Vector(this BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    internal static void Vector(this BinaryWriter w, Vector4 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.W); }
    internal static Vector3 Vector3(this BinaryReader r) => new(r.Real(), r.Real(), r.Real());
    internal static Vector4 Vector4(this BinaryReader r) => new(r.Real(), r.Real(), r.Real(), r.Real());
    internal static float Real(this BinaryReader r)
    {
        float value = r.ReadSingle();
        AssetFile.Check(float.IsFinite(value));
        return value;
    }

    internal static T[] Array<T>(this AssetReader file, ushort tag) where T : unmanaged =>
        file.Read(tag, r =>
        {
            int stride = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            AssetFile.Check(file.Size(tag) % stride == 0);
            var array = GC.AllocateUninitializedArray<T>(file.Size(tag) / stride);
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(array.AsSpan()));
            return array;
        });
}
