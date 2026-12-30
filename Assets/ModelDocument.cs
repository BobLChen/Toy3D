namespace Toy3D.Assets;

// Each document node has either typed values and children, or a link to another imported resource.
// Numeric arrays use little-endian packed values. Text retains the original bytes, including binary FBX name separators.
public enum ModelValueType : byte { Number, String, Blob, Int32Array, Int64Array, Float32Array, Float64Array, BlobArray }
public readonly record struct ModelValue(ModelValueType Type, long Integer, double Number, byte[] Bytes, byte[][] Blobs);
public sealed record ModelDocument(string Name, Guid Reference, ModelValue[] Values, ModelDocument[] Children)
{
    public const ushort Tag = 100;
    public static ModelDocument Load(AssetReader file) => file.Read(Tag, r =>
    {
        int remaining = 1_000_000;
        return Read(0);

        ModelDocument Read(int depth)
        {
            AssetFile.Check(depth <= 256 && --remaining >= 0);
            string name = r.Text();
            if (r.ReadBoolean()) return new(name, r.ReadGuid(), [], []);
            var values = new ModelValue[r.Count(1_000_000, 2)];
            for (int i = 0; i < values.Length; ++i)
            {
                var kind = (ModelValueType)r.ReadByte();
                if (kind == ModelValueType.Number) values[i] = new(kind, r.Read7BitEncodedInt64(), r.ReadDouble(), [], []);
                else if (kind == ModelValueType.BlobArray)
                {
                    var blobs = new byte[r.Count(1_000_000)][];
                    for (int j = 0; j < blobs.Length; j++) blobs[j] = Bytes();
                    values[i] = new(kind, 0, 0, [], blobs);
                }
                else
                {
                    AssetFile.Check(Enum.IsDefined(kind));
                    var bytes = Bytes();
                    int stride = kind switch
                    {
                        ModelValueType.Int32Array or ModelValueType.Float32Array => 4,
                        ModelValueType.Int64Array or ModelValueType.Float64Array => 8,
                        _ => 1,
                    };
                    AssetFile.Check(bytes.Length % stride == 0);
                    values[i] = new(kind, 0, 0, bytes, []);
                }
            }
            var children = new ModelDocument[r.Count(remaining, 4)];
            for (int i = 0; i < children.Length; ++i) children[i] = Read(depth + 1);
            return new(name, default, values, children);
        }

        byte[] Bytes()
        {
            var bytes = GC.AllocateUninitializedArray<byte>(r.Count(ProjectPaths.MaxFile));
            r.BaseStream.ReadExactly(bytes);
            return bytes;
        }
    });
}
