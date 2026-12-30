using System.Numerics;
using Silk.NET.Vulkan;

namespace Toy3D.Rendering;

/// <summary>Borrowed Vulkan commands within dynamic rendering. Source is in ShaderReadOnlyOptimal for fragment reads.</summary>
public readonly ref struct RasterContext
{
    public Vk Api { get; }
    public Device Device { get; }
    public CommandBuffer Command { get; }
    public ImageView Source { get; }
    public Extent2D Extent { get; }
    public Format Format { get; }
    public SceneFrame Frame { get; }

    internal RasterContext(Vk api, Device device, CommandBuffer command, ImageView source,
        Extent2D extent, Format format, SceneFrame frame) =>
        (Api, Device, Command, Source, Extent, Format, Frame) = (api, device, command, source, extent, format, frame);

    public unsafe void Clear(Vector4 color)
    {
        if (!float.IsFinite(color.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(color));
        var attachment = new ClearAttachment(ImageAspectFlags.ColorBit, 0,
            new ClearValue { Color = new(color.X, color.Y, color.Z, color.W) });
        var rect = new ClearRect(new(default, Extent), 0, 1);
        Api.CmdClearAttachments(Command, 1, &attachment, 1, &rect);
    }
}
