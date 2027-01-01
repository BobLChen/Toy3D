using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Assets;

public enum TrackType : byte { Position, Rotation, Scale, Property }
public readonly record struct ModelKey(double Time, Vector4 Value, byte Flags);
public sealed record ModelTrack(int Element, TrackType Type, string Property, ModelKey[] Keys);
public sealed partial record ModelAnimation(double Start, double End, ModelTrack[] Tracks)
{
    // Field 2 is the compact FBX stream (XYZ except for rotations). Authored
    // clips use field 3 to retain all four components and field 4 for ordered cues.
    public void Save(Stream output)
    {
        Validate();
        AssetFile.Write(output, AssetKind.Animation, fields =>
        {
            fields.Field(1, w => { w.Write(Start); w.Write(End); });
            fields.Field(3, w =>
            {
                w.Write7BitEncodedInt(Tracks.Length);
                foreach (var track in Tracks)
                {
                    w.Write7BitEncodedInt(track.Element);
                    w.Write((byte)track.Type);
                    WriteText(w, track.Property ?? "");
                    AssetFile.Check(track.Keys.Length <= 8_000_000);
                    w.Write7BitEncodedInt(track.Keys.Length);
                    foreach (ref readonly var key in track.Keys.AsSpan())
                    {
                        w.Write(key.Time);
                        w.Vector(key.Value);
                        w.Write(key.Flags);
                    }
                }
            });
            if (Events.Length > 0) fields.Field(4, w =>
            {
                w.Write7BitEncodedInt(Events.Length);
                foreach (var cue in Events)
                {
                    w.Write(cue.Time);
                    WriteText(w, cue.Name);
                }
            });
        }, minorVersion: 1);

        static void WriteText(BinaryWriter writer, string value)
        {
            AssetFile.Check(AssetFile.Utf8.GetByteCount(value) <= 1024 * 1024);
            writer.Write(value);
        }
    }

    public static ModelAnimation Load(AssetReader file)
    {
        file.Expect(1, 2, 3, 4);
        bool full = file.Has(3);
        AssetFile.Check(file.Has(2) != full);
        var (start, end) = file.Read(1, r => (r.ReadDouble(), r.ReadDouble()));
        AssetFile.Check(double.IsFinite(start) && double.IsFinite(end) && double.IsFinite(end - start) && end >= start);
        var tracks = file.Read(full ? (ushort)3 : (ushort)2, r =>
        {
            var tracks = new ModelTrack[r.Count(1_000_000, 4)];
            Span<byte> block = stackalloc byte[64 * 25];
            for (int i = 0; i < tracks.Length; i++)
            {
                int element = r.Read7BitEncodedInt();
                var type = (TrackType)r.ReadByte();
                AssetFile.Check(element >= 0 && Enum.IsDefined(type));
                string property = r.Text();
                bool four = full || type == TrackType.Rotation;
                int stride = four ? 25 : 21;
                var keys = new ModelKey[r.Count(8_000_000, stride)];
                double previous = double.NegativeInfinity;
                for (int j = 0; j < keys.Length;)
                {
                    // One bounded block read replaces up to six stream calls per key.
                    var rows = block[..(Math.Min(keys.Length - j, 64) * stride)];
                    r.BaseStream.ReadExactly(rows);
                    while (!rows.IsEmpty)
                    {
                        double time = BinaryPrimitives.ReadDoubleLittleEndian(rows);
                        var value = new Vector4(BinaryPrimitives.ReadSingleLittleEndian(rows[8..]),
                            BinaryPrimitives.ReadSingleLittleEndian(rows[12..]),
                            BinaryPrimitives.ReadSingleLittleEndian(rows[16..]),
                            four ? BinaryPrimitives.ReadSingleLittleEndian(rows[20..]) : 0);
                        AssetFile.Check(double.IsFinite(time) && time >= previous && float.IsFinite(value.LengthSquared()));
                        previous = time;
                        keys[j++] = new(time, value, rows[stride - 1]);
                        rows = rows[stride..];
                    }
                }
                tracks[i] = new(element, type, property, keys);
            }
            return tracks;
        });
        var events = file.Has(4) ? file.Read(4, r =>
        {
            var cues = new AnimationCue[r.Count(4096, 9)];
            for (int i = 0; i < cues.Length; i++)
            {
                double time = r.ReadDouble();
                string name = r.Text();
                AssetFile.Check(time >= start && time <= end && !string.IsNullOrWhiteSpace(name));
                cues[i] = new(time, name);
            }
            return cues;
        }) : [];
        return new(start, end, tracks) { Events = events };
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
