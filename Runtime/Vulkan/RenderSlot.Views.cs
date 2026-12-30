using Silk.NET.Vulkan;
using Toy3D.Rendering;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class RenderSlot
{
    // The compositor fence protects every sampled target until the last read on this slot.
    private readonly List<ImageTarget> _viewTargets = [];
    public readonly List<(RenderSlot Slot, RenderPassTiming Timing)> Views = [];

    public ImageTarget ViewTarget(int index) => _viewTargets[index];

    public ImageTarget ReserveView(int index, Extent2D extent, Format format)
    {
        if (index < _viewTargets.Count)
        {
            var target = _viewTargets[index];
            if (target.Extent.Width == extent.Width && target.Extent.Height == extent.Height && target.Format == format)
                return target;
            TrimViews(index);
        }
        var color = new ImageTarget(_context, extent, format, 1, false,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit);
        ImageBytes += color.Bytes;
        _viewTargets.Add(color);
        return color;
    }

    public void TrimViews(int count)
    {
        while (_viewTargets.Count > count)
        {
            ImageBytes -= _viewTargets[^1].Bytes;
            _viewTargets[^1].Dispose();
            _viewTargets.RemoveAt(_viewTargets.Count - 1);
        }
        if (Views.Count > count) Views.RemoveRange(count, Views.Count - count);
    }
}
