using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Vulkan;

namespace Toy3D;

public sealed unsafe partial class SceneRenderer
{
    private readonly bool _ownsContext;
    private string? _viewName;
    private readonly List<SceneRenderer> _viewRenderers = [];
    private static readonly string[] ViewNames = ["View 1", "View 2", "View 3", "View 4"];

    // Round shared edges, not sizes, so odd window dimensions have no gaps or overlaps.
    private static Rect2D Tile(Vector4 area, Extent2D extent)
    {
        uint x = (uint)(area.X * extent.Width), y = (uint)(area.Y * extent.Height);
        uint right = (uint)((area.X + area.Z) * extent.Width), bottom = (uint)((area.Y + area.W) * extent.Height);
        return new(new((int)x, (int)y), new(right - x, bottom - y));
    }

    private void DrawViews(RenderSlot slot, SceneFrame frame, Extent2D extent, Format format)
    {
        int count = frame.ViewCount == 1 ? 0 : frame.ViewCount;
        if (_viewRenderers.Count > count)
        {
            WaitForSlots();
            foreach (var item in _slots) item.TrimViews(count);
            while (_viewRenderers.Count > count)
            {
                _viewRenderers[^1].Dispose();
                _viewRenderers.RemoveAt(_viewRenderers.Count - 1);
            }
        }

        // Child submissions transition to Sampled on the same graphics queue before composition.
        slot.Views.Clear();
        for (int i = 0; i < count; ++i)
        {
            var start = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            if (i == _viewRenderers.Count) _viewRenderers.Add(new(null, null, _frames, Strategy, parent: this));
            var child = _viewRenderers[i];
            child._viewName = ViewNames[i];
            child.ProfilePasses = ProfilePasses;
            var size = Tile(frame.Viewport(i), extent).Extent;
            var target = slot.ReserveView(i, new(Math.Max(1, size.Width), Math.Max(1, size.Height)), format);
            var submission = child.Next();
            child.Draw(submission, frame.View(i), target.Image, target.View, target.Extent, format, default, default);
            slot.Views.Add((submission, new(ViewNames[i], Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                null, GC.GetAllocatedBytesForCurrentThread() - bytes)));
        }
    }

    private void CompleteViews(RenderSlot slot)
    {
        bool profile = _timingCount != 0;
        int capacity = _timingCount + slot.Views.Count;
        if (profile && _timings.Length < capacity) Array.Resize(ref _timings, capacity);
        for (int i = 0; i < slot.Views.Count; ++i)
        {
            var (submission, timing) = slot.Views[i];
            var child = _viewRenderers[i];
            child.Wait(submission);
            _gpuTime += child._gpuTime;
            if (profile) _timings[_timingCount++] = timing with { GpuMilliseconds = child._gpuTime };
        }
    }

    // A new graph may already have been compiled when a fence completes. Read the plan on the
    // submitted slot and keep the per-pass samples separate from the per-view totals in LastPassTimings.
    private void CaptureProfiles(RenderSlot slot)
    {
        Array.Clear(_profiles, 0, _profileCount);
        _profileCount = 0;
        if (slot.ProfileGraph is not { } main) return;
        int required = _timingCount;
        foreach (var view in slot.Views) required += view.Slot.Timings.Length;
        if (_timings.Length < required) Array.Resize(ref _timings, required);
        if (_profiles.Length < slot.Views.Count + 1) Array.Resize(ref _profiles, slot.Views.Count + 1);
        _profiles[_profileCount++] = new(main, _timings.AsMemory(0, slot.Timings.Length));
        int offset = _timingCount;
        foreach (var view in slot.Views)
        {
            var child = view.Slot;
            child.Timings.CopyTo(_timings.AsSpan(offset));
            _profiles[_profileCount++] = new(child.ProfileGraph!, _timings.AsMemory(offset, child.Timings.Length));
            offset += child.Timings.Length;
        }
    }

    private void IncludeViewStatistics()
    {
        var total = Statistics with { Culled = 0 };
        foreach (var view in _viewRenderers)
        {
            // Each view owns independent animation and particle buffers. Count
            // the submitted work, including repeated draws of the same source.
            var skin = view.LastSkinning;
            LastSkinning = new(LastSkinning.Dispatches + skin.Dispatches, LastSkinning.Vertices + skin.Vertices,
                LastSkinning.PaletteBytes + skin.PaletteBytes, LastSkinning.SourceBytes + skin.SourceBytes);
            var particles = view.LastParticles;
            LastParticles = new(LastParticles.Dispatches + particles.Dispatches, LastParticles.Slots + particles.Slots,
                LastParticles.Steps + particles.Steps, LastParticles.UploadedBytes + particles.UploadedBytes,
                LastParticles.DeviceBytes + particles.DeviceBytes);
            var s = view.Statistics;
            total = total with
            {
                DrawCalls = total.DrawCalls + s.DrawCalls + 1, Triangles = total.Triangles + s.Triangles + 1,
                Culled = total.Culled + s.Culled, Instances = total.Instances + s.Instances,
                Pipelines = total.Pipelines + s.Pipelines, Textures = total.Textures + s.Textures,
                BufferCapacity = total.BufferCapacity + s.BufferCapacity, ImageBytes = total.ImageBytes + s.ImageBytes,
            };
        }
        Statistics = total;
    }
}
