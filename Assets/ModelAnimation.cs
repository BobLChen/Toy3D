using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Assets;

public enum TrackType : byte { Position, Rotation, Scale, Property }
public readonly record struct ModelKey(double Time, Vector4 Value, byte Flags);
public sealed record ModelTrack(int Element, TrackType Type, string Property, ModelKey[] Keys);
public sealed partial record ModelAnimation(double Start, double End, ModelTrack[] Tracks)
{
    public static ModelAnimation Load(AssetReader file)
    {
        file.Expect(1, 2);
        var (start, end) = file.Read(1, r => (r.ReadDouble(), r.ReadDouble()));
        AssetFile.Check(double.IsFinite(start) && double.IsFinite(end));
        return new(start, end, file.Read(2, r =>
        {
            var tracks = new ModelTrack[r.Count(1_000_000, 4)];
            for (int i = 0; i < tracks.Length; i++)
            {
                int element = r.Read7BitEncodedInt();
                var type = (TrackType)r.ReadByte();
                AssetFile.Check(element >= 0 && Enum.IsDefined(type));
                string property = r.Text();
                var keys = new ModelKey[r.Count(8_000_000, type == TrackType.Rotation ? 25 : 21)];
                double previous = double.NegativeInfinity;
                for (int j = 0; j < keys.Length; j++)
                {
                    double time = r.ReadDouble();
                    AssetFile.Check(double.IsFinite(time) && time >= previous);
                    previous = time;
                    var v = type == TrackType.Rotation ? r.Vector4() : new Vector4(r.Vector3(), 0);
                    keys[j] = new(time, v, r.ReadByte());
                }
                tracks[i] = new(element, type, property, keys);
            }
            return tracks;
        }));
    }
}

public sealed record SkinCluster(int BoneElement, Matrix4x4 InverseBind, Matrix4x4 BindWorld,
    uint[] ControlPoints, float[] Weights)
{
    public static SkinCluster Load(AssetReader file)
    {
        file.Expect(1, 2, 3);
        var (bone, inverse, world) = file.Read(1, r => (r.ReadInt32(), Matrix(r), Matrix(r)));
        AssetFile.Check(bone >= -1 && file.Size(2) == file.Size(3));
        var weights = file.Array<float>(3);
        foreach (var w in weights) AssetFile.Check(float.IsFinite(w));
        return new(bone, inverse, world, file.Array<uint>(2), weights);

        static Matrix4x4 Matrix(BinaryReader r) => new(r.Real(), r.Real(), r.Real(), 0, r.Real(), r.Real(), r.Real(), 0,
            r.Real(), r.Real(), r.Real(), 0, r.Real(), r.Real(), r.Real(), 1);
    }
}

public sealed record MorphTarget(uint[] ControlPoints, Vector3[] Positions, Vector3[] Normals, float[] Weights)
{
    public static MorphTarget Load(AssetReader file)
    {
        file.Expect(1, 2, 3, 4);
        int size = file.Size(1);
        AssetFile.Check(file.Size(2) == size * 3L && (!file.Has(3) || file.Size(3) == size * 3L) &&
            (!file.Has(4) || file.Size(4) == size));
        return new(file.Array<uint>(1), file.Array<Vector3>(2), file.Has(3) ? file.Array<Vector3>(3) : [],
            file.Has(4) ? file.Array<float>(4) : []);
    }
}

public sealed partial class MeshData
{
    // These optional streams never enter the static mesh cache or GPU upload.
    public static void WriteModel(AssetWriter fields, ReadOnlySpan<Vertex> vertices, uint[] indices, MeshPart[] parts,
        ReadOnlySpan<uint> controlPoints, ReadOnlySpan<int> materialSlots)
    {
        AssetFile.Check(vertices.Length > 0 && parts.Length is > 0 and <= 65536 &&
            controlPoints.Length == vertices.Length && materialSlots.Length == parts.Length);
        Validate(vertices, indices, parts, 0, null);
        WriteMesh(fields, vertices, indices, parts);
        fields.Bytes(5, MemoryMarshal.AsBytes(controlPoints), required: false);
        fields.Bytes(6, MemoryMarshal.AsBytes(materialSlots), required: false);
    }

    public static uint[] LoadControlPoints(AssetReader file)
    {
        AssetFile.Check(file.Size(5) * 8L == file.Size(1));
        return file.Array<uint>(5);
    }

    public static int[] LoadMaterialSlots(AssetReader file)
    {
        AssetFile.Check(file.Size(6) <= 65536 * 4);
        return file.Array<int>(6);
    }
}
