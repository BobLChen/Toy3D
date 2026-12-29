using Buffer = Silk.NET.Vulkan.Buffer;

namespace VulkanMemory;

/// <summary>One bound Vulkan buffer. The caller must synchronize host and GPU access.</summary>
public interface IBufferBlock : IDisposable
{
    Buffer Buffer { get; }
    ulong MinimumAlignment { get; }
    void Write(ulong offset, ReadOnlySpan<byte> data);
    void Read(ulong offset, Span<byte> destination);
}
