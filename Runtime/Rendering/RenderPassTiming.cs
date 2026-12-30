namespace Toy3D.Rendering;

/// <summary>Command recording time and optional graphics queue time for one completed pass, in milliseconds.</summary>
public readonly record struct RenderPassTiming(string Name, double CpuMilliseconds, double? GpuMilliseconds,
    long ThreadAllocatedBytes = 0);
