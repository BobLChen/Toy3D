using System.Numerics;
using System.Runtime.InteropServices;
using F = Toy3D.Assets.Build.FbxNative;

namespace Toy3D.Assets.Build;

internal sealed unsafe partial class FbxImporter
{
    private static void WriteAnimation(nint stack, AssetWriter fields)
    {
        byte* error = stackalloc byte[1024];
        var clip = F.Bake(stack, error, 1024);
        if (clip == null) throw new InvalidDataException($"FBX animation bake failed: {Marshal.PtrToStringUTF8((nint)error)}");
        try
        {
            var data = *clip;
            fields.Field(1, w => { w.Write(data.Start); w.Write(data.End); });
            fields.Field(2, w =>
            {
                int tracks = 0;
                foreach (var n in data.Nodes.As<F.TransformKeys>())
                {
                    if (n.Translations.Count > 0) tracks++;
                    if (n.Rotations.Count > 0) tracks++;
                    if (n.Scales.Count > 0) tracks++;
                }
                foreach (var e in data.Elements.As<F.PropertyKeys>()) tracks = checked(tracks + e.Properties.Count);
                w.Write7BitEncodedInt(tracks);
                foreach (var n in data.Nodes.As<F.TransformKeys>())
                {
                    if (n.Translations.Count > 0) WriteTrack(n.Element, TrackType.Position, "", n.Translations);
                    if (n.Rotations.Count > 0) WriteTrack(n.Element, TrackType.Rotation, "", n.Rotations);
                    if (n.Scales.Count > 0) WriteTrack(n.Element, TrackType.Scale, "", n.Scales);
                }
                foreach (var e in data.Elements.As<F.PropertyKeys>())
                    foreach (var prop in e.Properties.As<F.Property>())
                        WriteTrack(e.Element, TrackType.Property, prop.Name.ToString(), prop.Keys);

                void WriteTrack(int element, TrackType type, string name, F.View keys)
                {
                    w.Write7BitEncodedInt(element);
                    w.Write((byte)type);
                    w.Write(name);
                    w.Write7BitEncodedInt(keys.Count);
                    if (type == TrackType.Rotation)
                    {
                        foreach (var k in keys.As<F.Key4>())
                        {
                            w.Write(k.Time);
                            var q = k.Value.Value;
                            w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
                            w.Write(checked((byte)k.Flags));
                        }
                    }
                    else
                    {
                        foreach (var k in keys.As<F.Key3>())
                        {
                            w.Write(k.Time);
                            Vector(w, k.Value.Value);
                            w.Write(checked((byte)k.Flags));
                        }
                    }
                }
            });
        }
        finally { F.Unbake(clip); }
    }

    private static void Vector(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
    }

    private static void WriteCluster(nint ptr, AssetWriter fields)
    {
        F.ClusterInfo(ptr, out var c);
        if (c.Vertices.Count != c.Weights.Count) throw new InvalidDataException("Inconsistent skin weights.");
        fields.Field(1, w =>
        {
            w.Write(c.Bone);
            Matrix(c.InverseBind);
            Matrix(c.BindWorld);
            void Matrix(F.Matrix m)
            {
                Vector(w, m.X.Value); Vector(w, m.Y.Value); Vector(w, m.Z.Value); Vector(w, m.T.Value);
            }
        });
        fields.Bytes(2, MemoryMarshal.AsBytes(c.Vertices.As<uint>()));
        fields.Field(3, w => { foreach (double weight in c.Weights.As<double>()) w.Write((float)weight); });
    }

    private static void WriteShape(nint ptr, AssetWriter fields)
    {
        F.ShapeInfo(ptr, out var shape);
        if (shape.Vertices.Count != shape.Positions.Count ||
            shape.Normals.Count != 0 && shape.Normals.Count != shape.Vertices.Count ||
            shape.Weights.Count != 0 && shape.Weights.Count != shape.Vertices.Count)
            throw new InvalidDataException("Inconsistent morph data.");
        fields.Bytes(1, MemoryMarshal.AsBytes(shape.Vertices.As<uint>()));
        fields.Field(2, w => { foreach (var p in shape.Positions.As<F.V3>()) Vector(w, p.Value); });
        if (shape.Normals.Count != 0)
            fields.Field(3, w => { foreach (var n in shape.Normals.As<F.V3>()) Vector(w, n.Value); }, required: false);
        if (shape.Weights.Count != 0)
            fields.Field(4, w => { foreach (double weight in shape.Weights.As<double>()) w.Write((float)weight); }, required: false);
    }
}
