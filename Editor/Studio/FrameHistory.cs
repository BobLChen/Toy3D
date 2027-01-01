using System.Diagnostics;
using System.Text.Json;
using Toy3D.Rendering;
using VulkanMemory;

namespace Toy3D.Editor.Studio;

/// <summary>UI thread only. GPU timestamps become available when Vulkan recycles the corresponding submission.</summary>
internal sealed class FrameHistory
{
    public sealed class Sample
    {
        public ulong Id;
        public double Tick, Build, Submit;
        public double Cpu => Tick + Build + Submit;
        public double? Gpu;
        public long Allocated, Assets;
        public ulong Graphics;
        public VmaUsage Allocator;
        public int Draws, Triangles, Bodies, Voices;
        public SkinningStatistics Skinning;
        public RenderPassTiming[] Passes = [];
        public int PassCount;
        private RenderPassTiming[] _views = [];
        public RenderGraphProfile[] Graphs = [];

        public void Complete(SceneRenderer renderer)
        {
            var passes = renderer.LastPassTimings;
            if (Passes.Length < passes.Length) Array.Resize(ref Passes, passes.Length);
            passes.CopyTo(Passes);
            PassCount = passes.Length;
            var graphs = renderer.CompletedGraphs;
            if (Graphs.Length != graphs.Length) Array.Resize(ref Graphs, graphs.Length);
            if (graphs.IsEmpty) return;
            Graphs[0] = new(graphs[0].Graph, Passes.AsMemory(0, graphs[0].Timings.Length));
            int length = 0;
            foreach (var view in graphs[1..]) length += view.Timings.Length;
            if (_views.Length < length) Array.Resize(ref _views, length);
            int start = 0;
            for (int i = 1; i < graphs.Length; i++)
            {
                var view = graphs[i];
                var destination = _views.AsMemory(start, view.Timings.Length);
                view.Timings.CopyTo(destination);
                Graphs[i] = new(view.Graph, destination);
                start += destination.Length;
            }
        }
    }

    public const int Capacity = 240;
    private readonly Sample?[] _ring = new Sample[Capacity];
    private readonly double[] _scratch = new double[Capacity];
    private long _start, _bytes;
    private double _tick, _build;
    private int _head;
    public int Count { get; private set; }
    public int Selected { get; private set; } = -1;
    public bool Visible { get; set; }
    public bool Recording => Visible && Selected < 0;
    public Sample this[int index] => index >= 0 && index < Count
        ? _ring[(_head + Capacity - Count + index) % Capacity]! : throw new ArgumentOutOfRangeException(nameof(index));

    public void Select(int index) => Selected = Math.Clamp(index, -1, Count - 1);

    public void Clear()
    {
        Array.Clear(_ring);
        _head = Count = 0;
        Selected = -1;
    }

    public void Begin()
    {
        _bytes = GC.GetAllocatedBytesForCurrentThread();
        _start = Stopwatch.GetTimestamp();
    }

    public void AfterTick() => _tick = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
    public void AfterBuild() => _build = Stopwatch.GetElapsedTime(_start).TotalMilliseconds - _tick;

    public void End(StudioSession session, SceneRenderer renderer)
    {
        double submit = Stopwatch.GetElapsedTime(_start).TotalMilliseconds - _tick - _build;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - _bytes;
        var stats = renderer.Statistics;
        if (Count != 0 && renderer.Submission <= this[Count - 1].Id) Clear();
        var frame = _ring[_head] ??= new();
        frame.Id = renderer.Submission;
        frame.Tick = _tick;
        frame.Build = _build;
        frame.Submit = submit;
        frame.Gpu = null;
        frame.Allocated = allocated;
        frame.Assets = session.Assets.ResidentBytes;
        frame.Graphics = stats.BufferCapacity + stats.ImageBytes;
        frame.Allocator = renderer.GetAllocatorUsage();
        frame.Draws = stats.DrawCalls;
        frame.Skinning = renderer.LastSkinning;
        frame.Triangles = stats.Triangles;
        frame.Bodies = session.World.Physics.ActorCount;
        frame.Voices = session.World.Audio.Voices;
        Array.Clear(frame.Passes, 0, frame.PassCount);
        frame.PassCount = 0;
        Array.Clear(frame.Graphs);
        _head = (_head + 1) % Capacity;
        Count = Math.Min(Count + 1, Capacity);
        for (int i = Count - 1; i >= 0; i--)
        {
            var completed = this[i];
            if (completed.Id < renderer.CompletedSubmission) break;
            if (completed.Id != renderer.CompletedSubmission) continue;
            completed.Gpu = stats.GpuMilliseconds;
            completed.Complete(renderer);
            break;
        }
    }

    public int Display
    {
        get
        {
            if (Selected >= 0) return Selected;
            for (int i = Count - 1; i >= 0; i--)
                if (this[i].PassCount > 0 || this[i].Gpu.HasValue) return i;
            return Count - 1;
        }
    }

    public double CpuP95()
    {
        if (Count == 0) return 0;
        for (int i = 0; i < Count; i++) _scratch[i] = this[i].Cpu;
        _scratch.AsSpan(0, Count).Sort();
        return _scratch[(int)Math.Ceiling(Count * 0.95) - 1];
    }

    public byte[] Export()
    {
        Dictionary<RenderGraphInfo, int> layouts = new(ReferenceEqualityComparer.Instance);
        object Describe(RenderGraphProfile entry, int index)
        {
            bool known = layouts.TryGetValue(entry.Graph, out int id);
            if (!known) layouts.Add(entry.Graph, id = layouts.Count);
            return new
            {
                id, layout = known ? null : entry.Graph,
                timings = index == 0 ? null : entry.Timings.ToArray(),
            };
        }
        var rows = Enumerable.Range(0, Count).Select(i =>
        {
            var s = this[i];
            return new
            {
                submission = s.Id, cpuMs = s.Cpu, simulationMs = s.Tick, buildMs = s.Build, submitMs = s.Submit,
                gpuMs = s.Gpu, threadAllocatedBytes = s.Allocated, cachedAssetBytes = s.Assets,
                renderResourceBytes = s.Graphics, allocator = s.Allocator, draws = s.Draws, triangles = s.Triangles,
                bodies = s.Bodies, voices = s.Voices, skinning = s.Skinning, passes = s.Passes.Take(s.PassCount),
                graphs = s.PassCount == 0 ? [] : s.Graphs.Select(Describe).ToArray(),
            };
        });
        return JsonSerializer.SerializeToUtf8Bytes(rows, new JsonSerializerOptions
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });
    }
}
