using System.Text.Json;
using System.Text.Json.Serialization;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;

namespace Toy3D.Editor.Studio;

/// <summary>Owns the timing data needed to save a capture while the UI keeps recycling history slots.</summary>
internal sealed class FrameCapture
{
    // Keep the existing JSON field names, including the nested engine types' original casing.
    private readonly record struct View(int id, RenderGraphInfo? layout, RenderPassTiming[]? timings);
    private readonly record struct Row(ulong submission, double cpuMs, double simulationMs, double buildMs,
        double submitMs, double? gpuMs, long threadAllocatedBytes, long cachedAssetBytes, ulong renderResourceBytes,
        VmaUsage allocator, int draws, int triangles, int bodies, int voices, SkinningStatistics skinning,
        RenderPassTiming[] passes, View[] graphs, AudioStatistics audio, NetworkStatistics? network,
        CpuParticleStatistics cpuParticles, ParticleStatistics gpuParticles, long instanceQueueBytes,
        PhysicsStepStatistics? physics);

    // Avoid boxing a timing for every pass of every view in the capture.
    private sealed class TimingWriter : JsonConverter<RenderPassTiming>
    {
        public override RenderPassTiming Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, RenderPassTiming value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString(nameof(value.Name), value.Name);
            writer.WriteNumber(nameof(value.CpuMilliseconds), value.CpuMilliseconds);
            if (value.GpuMilliseconds is { } gpu) writer.WriteNumber(nameof(value.GpuMilliseconds), gpu);
            else writer.WriteNull(nameof(value.GpuMilliseconds));
            writer.WriteNumber(nameof(value.ThreadAllocatedBytes), value.ThreadAllocatedBytes);
            writer.WriteEndObject();
        }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new TimingWriter(), new JsonStringEnumConverter() },
    };
    private readonly Row[] _frames;

    public FrameCapture(FrameHistory history)
    {
        var layouts = new Dictionary<RenderGraphInfo, int>(ReferenceEqualityComparer.Instance);
        _frames = new Row[history.Count];
        for (int i = 0; i < _frames.Length; i++)
        {
            var s = history[i];
            View[] views = s.PassCount == 0 || s.Graphs.Length == 0 ? [] : new View[s.Graphs.Length];
            for (int j = 0; j < views.Length; j++)
            {
                var entry = s.Graphs[j];
                bool known = layouts.TryGetValue(entry.Graph, out int id);
                if (!known) layouts.Add(entry.Graph, id = layouts.Count);
                // Graph metadata is immutable. The first view's timings are already in passes.
                views[j] = new(id, known ? null : entry.Graph, j == 0 ? null : entry.Timings.ToArray());
            }
            _frames[i] = new(s.Id, s.Cpu, s.Tick, s.Build, s.Submit, s.Gpu, s.Allocated, s.Assets, s.Graphics,
                s.Allocator, s.Draws, s.Triangles, s.Bodies, s.Audio.Voices, s.Skinning,
                s.Passes.AsSpan(0, s.PassCount).ToArray(), views, s.Audio, s.Network, s.CpuParticles, s.GpuParticles,
                s.InstanceQueueBytes, s.Physics.Step == 0 ? null : s.Physics);
        }
    }

    public void Write(Stream output) => JsonSerializer.Serialize(output, _frames, Options);

    public Task SaveAsync(string path, bool overwrite)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Select a .json file.");
        return Task.Run(() => ProjectPaths.WriteAtomic(path, Write, overwrite));
    }
}
