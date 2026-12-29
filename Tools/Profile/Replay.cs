using System.Text.Json;
using MemoryProfiler.Core;
using RuntimeProfiling;

namespace Toy3D.Profile;

internal sealed record ReplayResult(long Presented, int FrameCount, IReadOnlyDictionary<string, int> Events,
    bool Managed, int Collections, long Frees);

internal sealed class Replay : IDisposable
{
    private readonly CaptureIndex _index;
    private readonly StreamWriter _stages;
    private readonly Dictionary<Guid, CapturedEtwEvent> _active = [];
    private readonly Dictionary<int, CpuStateSegment[]> _states = [];
    private readonly Dictionary<string, int> _counts = [];
    private long _frequency;
    private long _presented;
    private long _completed;
    private long _errors;
    private bool _hasDeviceData;
    private bool _sessionOpen;
    private bool _finished;
    private int _frameCount;
    private int _managedCollections;
    private long _managedAllocations = -1;
    private long _managedFrees = -1;
    private long _reclaimed;
    private long _moved;

    private Replay(CaptureIndex index, string folder)
    {
        _index = index;
        _stages = new StreamWriter(new FileStream(Path.Combine(folder, "stages.csv"), FileMode.CreateNew));
        _stages.WriteLine("Frame,Thread,Stage,StartMs,EndMs,ElapsedMs,ThreadAllocatedBytes,RunningMs,ReadyMs,WaitingMs,OtherOrUnknownMs");
    }

    public void Dispose() => _stages.Dispose();

    public static ReplayResult Process(string path, string folder)
    {
        var symbols = new SymbolSettings { Path = AppContext.BaseDirectory };
        string indexPath = Path.Combine(folder, "capture.midx");
        var stats = CaptureIndexBuilder.Build(path, indexPath, symbols);
        using var index = new CaptureIndex(indexPath);
        var trace = index.Metadata;
        using var replay = new Replay(index, folder);
        var read = CaptureStreamReader.Read(path, replay.Record, recoverIncomplete: false);
        replay._stages.Flush();
        if (!read.Complete || read.TruncatedTail || trace.EventsLost != 0 || replay._active.Count != 0 ||
            replay._errors != 0 || replay._sessionOpen || !replay._finished || replay._completed != replay._presented)
        {
            throw new InvalidDataException($"Incomplete trace: {replay._completed} frames, {replay._presented} presents, " +
                $"{trace.EventsLost} lost, {replay._errors} errors, {replay._active.Count} open scopes, " +
                $"session complete: {replay._finished && !replay._sessionOpen}.");
        }

        var gpu = replay._hasDeviceData ? DeviceMemoryReplay.Build(path, folder, symbols) : null;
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
                objects.LiveBytes != objects.AllocBytes - objects.FreeBytes)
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
            throw new InvalidDataException("Unexpected recording source.");
        }
        var summary = new
        {
            trace.CaptureSource, trace.ProcessId, trace.EventsLost, trace.DurationMs,
            Frames = replay._completed, Events = replay._counts,
            Vulkan = gpu,
            Memory = memory, ManagedCollections = replay._managedCollections, Moved = replay._moved, Counters = counters,
            trace.CpuCapture, trace.CpuActivities, trace.Warnings, Index = stats,
        };
        File.WriteAllText(Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(summary, ProfileTrace.JsonOptions));
        Console.WriteLine($"{indexPath}: {stats.Events:N0} events, {replay._completed} presented frames");
        return new ReplayResult(replay._completed, replay._frameCount, replay._counts,
            trace.CaptureSource == CaptureSources.PixMemory, replay._managedCollections, replay._managedFrees);
    }

    internal static MemoryStatistics Totals(CaptureIndex index, NativeMemoryKind? layer = null) =>
        index.QueryStatistics(0, index.Metadata.DurationMs, kind: layer)
            .Aggregate(default(MemoryStatistics), (sum, group) => sum + group.Statistics);

    private void Record(StreamRecord kind, ReadOnlySpan<byte> bytes)
    {
        if (kind != StreamRecord.CustomEtwEvent)
        {
            return;
        }
        var row = JsonSerializer.Deserialize<CapturedEtwEvent>(bytes)!;
        if (row.ProcessId != _index.Metadata.ProcessId)
        {
            throw new InvalidDataException("Unexpected event process.");
        }
        if (row.ProviderId == Program.Provider)
        {
            Visit(row);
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
    }

    internal static JsonElement Field(CapturedEtwEvent row, string name) =>
        row.Fields?.FirstOrDefault(f => f.Name == name)?.Value ??
        throw new InvalidDataException($"Missing {row.EventName}.{name}");

    private void Visit(CapturedEtwEvent row)
    {
        switch (row.EventId)
        {
            case ProfileProtocol.StageStart:
                if (row.ActivityId == Guid.Empty || !_active.TryAdd(row.ActivityId, row))
                {
                    throw new InvalidDataException("Duplicate or missing activity.");
                }
                return;
            case ProfileProtocol.StageStop:
                if (!_active.Remove(row.ActivityId, out var start) || start.ThreadId != row.ThreadId || _frequency <= 0)
                {
                    throw new InvalidDataException("Stage without a matching start or QPC frequency.");
                }
                Stage(start, row);
                return;
            case ProfileProtocol.Frame:
                _frameCount++;
                return;
            case ProfileProtocol.DeviceMemory:
            case ProfileProtocol.HeapBudget:
                _hasDeviceData = true;
                break;
            case ProfileProtocol.CaptureFinished:
                if (!_sessionOpen || _active.Count != 0)
                {
                    throw new InvalidDataException("Unexpected session end or open stages.");
                }
                _sessionOpen = false;
                _finished = true;
                _completed += Field(row, "Frames").GetInt64();
                _errors += Field(row, "Errors").GetInt64();
                break;
            case ProfileProtocol.Presented:
                if (Field(row, "Result").GetInt64() >= 0)
                {
                    _presented++;
                }
                break;
            case ProfileProtocol.Session:
                _frequency = Field(row, "QpcFrequency").GetInt64();
                if (_sessionOpen || _frequency <= 0)
                {
                    throw new InvalidDataException("Duplicate session or invalid QPC frequency.");
                }
                _sessionOpen = true;
                break;
            case 65534:
                return;
        }
        _counts[row.EventName] = _counts.GetValueOrDefault(row.EventName) + 1;
    }

    private void Stage(CapturedEtwEvent start, CapturedEtwEvent stop)
    {
        string name = Field(start, "Name").GetString()!;
        if (!ProfileProtocol.IsValidLabel(name))
        {
            throw new InvalidDataException("Invalid stage label.");
        }
        _counts[name] = _counts.GetValueOrDefault(name) + 1;
        // Protect spreadsheets from formulas and preserve labels with punctuation.
        if (name.AsSpan().TrimStart()[0] is '=' or '+' or '-' or '@')
        {
            name = "'" + name;
        }
        if (name.Contains(',') || name.Contains('"'))
        {
            name = "\"" + name.Replace("\"", "\"\"") + "\"";
        }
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
}
