using System.Globalization;
using System.Text.Json;
using MemoryProfiler.Core;

namespace Toy3D.Profile;

internal sealed class Replay : IDisposable
{
    private readonly CaptureStreamWriter _gpu;
    private readonly CaptureIndex _index;
    private readonly StreamWriter _stages;
    private readonly Dictionary<Guid, CapturedEtwEvent> _active = [];
    private readonly Dictionary<int, CpuStateSegment[]> _states = [];
    private readonly Dictionary<string, int> _counts = [];
    private long _frequency;
    private long _presented;
    private long _completed;
    private long _errors;
    private long _deviceBytes;
    private long _peak;
    private int _allocations;
    private int _frees;
    private int _frameCount;
    private int _managedCollections;
    private long _managedAllocations = -1;
    private long _managedFrees = -1;
    private long _reclaimed;
    private long _moved;

    private Replay(CaptureIndex index, string folder)
    {
        _index = index;
        _gpu = new CaptureStreamWriter(Path.Combine(folder, "gpu.mstream"), encodingVersion: 3);
        _stages = new StreamWriter(new FileStream(Path.Combine(folder, "stages.csv"), FileMode.CreateNew));
        _stages.WriteLine("Frame,Thread,Stage,StartMs,EndMs,ElapsedMs,ThreadAllocatedBytes,RunningMs,ReadyMs,WaitingMs,OtherOrUnknownMs");
    }

    public void Dispose()
    {
        _stages.Dispose();
        _gpu.Dispose();
    }

    public static void Process(string path, string folder, int? expected = null, bool exercise = false)
    {
        var symbols = new SymbolSettings { Path = AppContext.BaseDirectory };
        string indexPath = Path.Combine(folder, "capture.midx");
        var stats = CaptureIndexBuilder.Build(path, indexPath, symbols);
        using var index = new CaptureIndex(indexPath);
        var trace = index.Metadata;
        using var replay = new Replay(index, folder);
        var read = CaptureStreamReader.Read(path, replay.Record, recoverIncomplete: false);
        replay._gpu.Complete();
        replay._stages.Flush();
        if (!read.Complete || read.TruncatedTail || trace.EventsLost != 0 || replay._active.Count != 0 ||
            replay._errors != 0 || replay._completed == 0 || replay._completed != replay._presented ||
            expected.HasValue && replay._completed != expected || replay._counts.GetValueOrDefault("Frame") != replay._frameCount)
        {
            throw new InvalidDataException($"Incomplete trace: {replay._completed}/{expected} frames, {replay._presented} presents, " +
                $"{trace.EventsLost} lost, {replay._errors} errors, {replay._active.Count} open scopes.");
        }
        if (exercise && expected >= 12 && (replay._counts.GetValueOrDefault("RecreateSwapchain") < 3 ||
            replay._counts.GetValueOrDefault("ExerciseGC") != 2 || replay._counts.GetValueOrDefault("HeapAfterGc") < 2))
        {
            throw new InvalidDataException("Expected two window size changes and two explicit collections.");
        }

        var gpu = CaptureIndexBuilder.Build(replay._gpu.Path, Path.Combine(folder, "gpu.midx"), symbols);
        using var device = new CaptureIndex(Path.Combine(folder, "gpu.midx"));
        var deviceMemory = Totals(device);
        if (gpu.Events != replay._allocations + replay._frees ||
            deviceMemory.AllocCount != replay._allocations || deviceMemory.FreeCount != replay._frees ||
            deviceMemory.LiveBytes != replay._deviceBytes)
        {
            throw new InvalidDataException("Vulkan index count differs from device memory events.");
        }
        var counters = new Dictionary<string, ulong>();
        var memory = new Dictionary<string, MemoryStatistics>();
        if (trace.CpuEnabled)
        {
            if (!index.ReadCpuSamples(false).Any() || !index.ReadCpuStates(0, trace.DurationMs).Any() ||
                trace.CpuPmcSources.Length != 0 && trace.CpuCapture?.PmcSamples is not > 0)
            {
                throw new InvalidDataException("Missing requested CPU samples, scheduling or PMC evidence.");
            }
            foreach (var source in trace.CpuCounters)
            {
                var complete = index.ReadCpuCounters(0, trace.DurationMs, source: source.Id)
                    .Where(x => x.Event.Count.HasValue).Select(x => x.Event.Count!.Value);
                counters.Add(source.Name, complete.Aggregate((sum, value) => checked(sum + value)));
            }
        }
        else if (trace.CaptureSource == CaptureSources.PixMemory)
        {
            var objects = Totals(index);
            memory.Add("Managed", objects);
            if (objects.AllocCount == 0 || objects.AllocCount != replay._managedAllocations ||
                objects.FreeCount != replay._managedFrees || objects.FreeCount != replay._reclaimed ||
                objects.LiveBytes != objects.AllocBytes - objects.FreeBytes ||
                exercise && expected >= 12 && (replay._managedCollections < 2 || replay._managedFrees == 0))
            {
                throw new InvalidDataException("CLR callback counts disagree with the replayed allocation ledger.");
            }
        }
        else if (trace.CaptureSource == CaptureSources.NativeMemory)
        {
            foreach (var layer in Enum.GetValues<NativeMemoryKind>())
            {
                memory.Add(layer.ToString(), Totals(index, layer));
            }
            if (memory["Heap"].AllocCount == 0 || memory["Heap"].FreeCount == 0)
            {
                throw new InvalidDataException("Missing native heap allocation or free events.");
            }
        }
        else
        {
            throw new InvalidDataException("Unexpected Toy3D recording source.");
        }
        var summary = new
        {
            trace.CaptureSource, trace.ProcessId, trace.EventsLost, trace.DurationMs,
            Frames = replay._completed, Events = replay._counts,
            Vulkan = new { Memory = deviceMemory, PeakBytes = replay._peak, device.Metadata.Warnings },
            Memory = memory, ManagedCollections = replay._managedCollections, Moved = replay._moved, Counters = counters,
            trace.CpuCapture, trace.CpuActivities, trace.Warnings, Index = stats,
        };
        File.WriteAllText(Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(summary, ProfileTrace.JsonOptions));
        Console.WriteLine($"{indexPath}: {stats.Events:N0} events, {replay._completed} presented frames, {gpu.Events} Vulkan events");
    }

    private static MemoryStatistics Totals(CaptureIndex index, NativeMemoryKind? layer = null) =>
        index.QueryStatistics(0, index.Metadata.DurationMs, kind: layer)
            .Aggregate(default(MemoryStatistics), (sum, group) => sum + group.Statistics);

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
                _gpu.WriteJson(kind, metadata);
                break;
            case StreamRecord.Image:
            case StreamRecord.ImageSymbols:
            case StreamRecord.Method:
            case StreamRecord.Generation:
            case StreamRecord.Observation:
                _gpu.Write(kind, bytes);
                break;
            case StreamRecord.CustomEtwEvent:
                var row = JsonSerializer.Deserialize<CapturedEtwEvent>(bytes)!;
                if (row.ProcessId != _index.Metadata.ProcessId)
                {
                    throw new InvalidDataException("Unexpected event process.");
                }
                if (row.ProviderId == Program.Provider)
                {
                    Visit(row);
                    if (row.EventId is 6 or 7)
                    {
                        _gpu.Write(kind, bytes);
                    }
                }
                else if (row.ProviderId == Program.ManagedProvider)
                {
                    if (row.EventName == "Collection")
                    {
                        _managedCollections++;
                        _reclaimed += Field(row, "Reclaimed").GetInt64();
                        _moved += Field(row, "Moved").GetInt64();
                    }
                    if (row.EventName == "Shutdown")
                    {
                        _managedAllocations = Field(row, "Allocations").GetInt64();
                        _managedFrees = Field(row, "Frees").GetInt64();
                        _errors += Field(row, "Errors").GetInt64();
                    }
                }
                break;
        }
    }

    private static JsonElement Field(CapturedEtwEvent row, string name) =>
        row.Fields?.FirstOrDefault(f => f.Name == name)?.Value ??
        throw new InvalidDataException($"Missing {row.EventName}.{name}");

    private void Visit(CapturedEtwEvent row)
    {
        switch (row.EventId)
        {
            case 1:
                if (row.ActivityId == Guid.Empty || !_active.TryAdd(row.ActivityId, row))
                {
                    throw new InvalidDataException("Duplicate or missing activity.");
                }
                return;
            case 2:
                if (!_active.Remove(row.ActivityId, out var start) || start.ThreadId != row.ThreadId || _frequency <= 0)
                {
                    throw new InvalidDataException("Stage without a matching start or QPC frequency.");
                }
                Stage(start, row);
                return;
            case 3:
                _frameCount++;
                return;
            case 6:
                DeviceMemory(row);
                break;
            case 8:
                _completed = Field(row, "Frames").GetInt64();
                _errors += Field(row, "Errors").GetInt64();
                break;
            case 9:
                if (Field(row, "Result").GetInt64() >= 0)
                {
                    _presented++;
                }
                break;
            case 12:
                _frequency = Field(row, "QpcFrequency").GetInt64();
                break;
            case 65534:
                return;
        }
        _counts[row.EventName] = _counts.GetValueOrDefault(row.EventName) + 1;
    }

    private void Stage(CapturedEtwEvent start, CapturedEtwEvent stop)
    {
        string name = Field(start, "Name").GetString()!;
        if (string.IsNullOrEmpty(name) || !name.All(char.IsAsciiLetterOrDigit))
        {
            throw new InvalidDataException("Invalid stage label.");
        }
        _counts[name] = _counts.GetValueOrDefault(name) + 1;
        long frame = Field(start, "FrameId").GetInt64();
        long allocated = Field(stop, "ThreadAllocatedBytes").GetInt64();
        double from = stop.TimeMs + (Field(stop, "StartQpc").GetInt64() - stop.Qpc) * 1000.0 / _frequency;
        double elapsed = Field(stop, "ElapsedQpc").GetInt64() * 1000.0 / _frequency;
        double to = from + elapsed;
        _stages.Write($"{frame},{start.ThreadId},{name},{from:F6},{to:F6},{elapsed:F6},{allocated}");
        if (!_index.Metadata.CpuEnabled)
        {
            _stages.WriteLine(",,,,");
            return;
        }

        if (!_states.TryGetValue(start.ThreadId, out var states))
        {
            states = _index.ReadCpuStates(0, _index.Metadata.DurationMs, start.ThreadId).ToArray();
            _states.Add(start.ThreadId, states);
        }
        int low = 0, high = states.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (states[mid].ToMs <= from) low = mid + 1;
            else high = mid;
        }
        double running = 0, ready = 0, waiting = 0;
        for (int i = low; i < states.Length && states[i].FromMs < to; i++)
        {
            var state = states[i];
            var overlap = Math.Min(to, state.ToMs) - Math.Max(from, state.FromMs);
            switch (state.State)
            {
                case CpuThreadState.Running: running += overlap; break;
                case CpuThreadState.Ready: ready += overlap; break;
                case CpuThreadState.Waiting: waiting += overlap; break;
            }
        }
        _stages.WriteLine($",{running:F6},{ready:F6},{waiting:F6},{Math.Max(0, elapsed - running - ready - waiting):F6}");
    }

    private void DeviceMemory(CapturedEtwEvent row)
    {
        string op = Field(row, "Operation").GetString()!;
        bool free = op is "Free" or "Unimport";
        if (!free && op is not ("Allocate" or "Import"))
        {
            return;
        }

        // Profile Explorer's Vulkan ledger uses opaque IDs, not address ranges.
        long bytes = Field(row, "Bytes").GetInt64();
        Span<byte> record = stackalloc byte[52];
        var data = new StreamEncoder(record);
        data.Int64(row.Qpc);
        data.Double(row.TimeMs);
        data.Int32(row.ThreadId);
        data.UInt64(Field(row, "MemoryObjectId").GetUInt64());
        data.Int64(bytes);
        data.Int32(0); // Toy3D owns a single VkDevice.
        data.UInt64(Field(row, "Handle").GetUInt64());
        data.Int32(free ? 1 : 0);
        _gpu.Write(StreamRecord.AllocatorMemory, record);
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
            _gpu.Write(StreamRecord.Stack, payload);
        }
        if (free) _frees++;
        else _allocations++;
        _deviceBytes = checked(_deviceBytes + (free ? -bytes : bytes));
        _peak = Math.Max(_peak, _deviceBytes);
    }
}
