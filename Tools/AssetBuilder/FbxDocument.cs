using F = Toy3D.Assets.Build.FbxNative;

namespace Toy3D.Assets.Build;

internal sealed unsafe partial class FbxImporter
{
    private FbxExtensionValues _extensions = null!;

    // Stream directly from the native scene. Do not construct a second managed tree while importing.
    private void WriteAttributes(AssetWriter fields, nint root, Guid owner)
    {
        if (root == 0) return;
        fields.Field(ModelDocument.Tag, w => WriteNode(w, root, owner, default, 0), required: false);
    }

    private void WriteNode(BinaryWriter w, nint ptr, Guid owner, Guid media, int depth)
    {
        if (depth > 256) throw new InvalidDataException("FBX metadata too deep.");
        var node = *(F.Dom*)ptr;
        WriteBytes(w, node.Name);
        bool content = media != Guid.Empty && node.Name.As<byte>().SequenceEqual("Content"u8);
        if (content || _objects.TryGetValue(ptr, out var other) && other != owner)
        {
            w.Write(true);
            w.WriteGuid(content ? media : _objects[ptr]);
            return;
        }

        w.Write(false);
        if (!_extensions.Write(ptr, w)) WriteValues(w, node.Values);
        w.Write7BitEncodedInt(node.Children.Count);
        if (_content.TryGetValue(ptr, out var texture)) media = texture;
        foreach (var child in node.Children.As<nint>()) WriteNode(w, child, owner, media, depth + 1);
    }

    private static void WriteValues(BinaryWriter w, F.View values)
    {
        w.Write7BitEncodedInt(values.Count);
        foreach (var v in values.As<F.Value>())
        {
            var kind = (ModelValueType)v.Type;
            w.Write((byte)kind);
            switch (kind)
            {
                case ModelValueType.Number:
                    w.Write7BitEncodedInt64(v.Integer);
                    w.Write(v.Number);
                    break;
                case ModelValueType.BlobArray:
                    var blobs = new F.View(v.Bytes.Data, checked((nuint)v.Integer));
                    if (blobs.Length * (nuint)sizeof(F.View) != v.Bytes.Length) throw new InvalidDataException("Invalid blob array.");
                    w.Write7BitEncodedInt(blobs.Count);
                    foreach (var blob in blobs.As<F.View>()) WriteBytes(w, blob);
                    break;
                case >= ModelValueType.String and <= ModelValueType.Float64Array:
                    WriteBytes(w, v.Bytes);
                    break;
                default: throw new InvalidDataException("Unsupported FBX metadata type.");
            }
        }
    }

    private static void WriteBytes(BinaryWriter writer, F.View bytes)
    {
        writer.Write7BitEncodedInt(bytes.Count);
        writer.Write(bytes.As<byte>());
    }
}
