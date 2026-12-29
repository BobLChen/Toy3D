using System.Globalization;
using System.Text.Json;
using MemoryProfiler.Core;
using RuntimeProfiling;

namespace Toy3D.Profile;

// Only generate a device view for streams that contain device events.
internal sealed class DeviceMemoryReplay(CaptureStreamWriter output)
{
    private long _deviceBytes;
    private long _peak;
    private int _allocations;
    private int _frees;

    public static object Build(string path, string folder, SymbolSettings symbols)
    {
        using var output = new CaptureStreamWriter(Path.Combine(folder, "gpu.mstream"), encodingVersion: 3);
        var replay = new DeviceMemoryReplay(output);
        CaptureStreamReader.Read(path, replay.Record, recoverIncomplete: false);
        output.Complete();
        string view = Path.Combine(folder, "gpu.midx");
        var gpu = CaptureIndexBuilder.Build(output.Path, view, symbols);
        using var device = new CaptureIndex(view);
        var memory = Replay.Totals(device);
        if (gpu.Events != replay._allocations + replay._frees ||
            memory.AllocCount != replay._allocations || memory.FreeCount != replay._frees ||
            memory.LiveBytes != replay._deviceBytes)
        {
            throw new InvalidDataException("Vulkan index count differs from device memory events.");
        }
        return new { Memory = memory, PeakBytes = replay._peak, device.Metadata.Warnings };
    }

    private void Record(StreamRecord kind, ReadOnlySpan<byte> bytes)
    {
        switch (kind)
        {
            case StreamRecord.Metadata:
            case StreamRecord.End:
                var metadata = JsonSerializer.Deserialize<ProfileTrace>(bytes)!;
                metadata.CaptureSource = "windows-vulkan-device-memory";
                metadata.DataType = "memory";
                metadata.MemoryMetric = CaptureSources.VulkanMemoryMetric;
                metadata.CpuEnabled = metadata.CpuSchedulingRecorded = false;
                metadata.CpuCapture = null;
                metadata.CpuActivities.Clear();
                metadata.CpuCounters = [];
                metadata.CpuPmcSources = [];
                metadata.CpuSampleIntervalMs = metadata.CpuSchedulingEndMs = 0;
                metadata.CpuSamplingLimits = null;
                metadata.CustomEtwProviders = [Program.Provider];
                output.WriteJson(kind, metadata);
                break;
            case StreamRecord.Image:
            case StreamRecord.ImageSymbols:
            case StreamRecord.Method:
            case StreamRecord.Generation:
            case StreamRecord.Observation:
                output.Write(kind, bytes);
                break;
            case StreamRecord.CustomEtwEvent:
                var row = JsonSerializer.Deserialize<CapturedEtwEvent>(bytes)!;
                if (row.ProviderId == Program.Provider && row.EventId is ProfileProtocol.DeviceMemory or ProfileProtocol.HeapBudget)
                {
                    if (row.EventId == ProfileProtocol.DeviceMemory)
                    {
                        DeviceMemory(row);
                    }
                    output.Write(kind, bytes);
                }
                break;
        }
    }

    private void DeviceMemory(CapturedEtwEvent row)
    {
        string op = Replay.Field(row, "Operation").GetString()!;
        bool free = op is "Free" or "Unimport";
        if (!free && op is not ("Allocate" or "Import"))
        {
            return;
        }

        // Profile Explorer's Vulkan ledger uses opaque IDs, not address ranges.
        long bytes = Replay.Field(row, "Bytes").GetInt64();
        Span<byte> record = stackalloc byte[52];
        var data = new StreamEncoder(record);
        data.Int64(row.Qpc);
        data.Double(row.TimeMs);
        data.Int32(row.ThreadId);
        data.UInt64(Replay.Field(row, "MemoryObjectId").GetUInt64());
        data.Int64(bytes);
        data.Int32(0); // The device-memory protocol uses a single device per stream.
        data.UInt64(Replay.Field(row, "Handle").GetUInt64());
        data.Int32(free ? 1 : 0);
        output.Write(StreamRecord.AllocatorMemory, record);
        if (row.Stack is { Length: > 0 and <= 512 } stack)
        {
            Span<byte> payload = stackalloc byte[16 + stack.Length * 8];
            var frames = new StreamEncoder(payload);
            frames.Int64(row.Qpc);
            frames.Int32(row.ThreadId);
            frames.Int32(stack.Length);
            foreach (string address in stack)
            {
                frames.UInt64(ulong.Parse(address.AsSpan(2), NumberStyles.HexNumber));
            }
            output.Write(StreamRecord.Stack, payload);
        }
        if (free) _frees++;
        else _allocations++;
        _deviceBytes = checked(_deviceBytes + (free ? -bytes : bytes));
        _peak = Math.Max(_peak, _deviceBytes);
    }
}
