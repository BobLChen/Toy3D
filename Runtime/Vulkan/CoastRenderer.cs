using System.Numerics;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using State = Toy3D.Rendering.ResourceState;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    internal delegate void DrawObjects(RenderSlot slot, SceneFrame frame, PipelineLayout layout, DescriptorSetLayout material);
    internal delegate BufferSlice StageData(ReadOnlySpan<byte> bytes);
    private static readonly IReadOnlyList<RenderPassPlan> Graph = BuildGraph();
    private CommandBuffer _cmd;
    private const ulong ParticleBinsStart = (256 + 12 * CoastTerrain.MaxObjects) * 4;
    private readonly CoastParticles _sparks = new();
    private int? _atlasSeed;
    private uint _frame;
    private float _lastTime;
    private Matrix4x4 _previous;
    private (Vector3 Lift, Vector3 Gain)? _grade;
    private readonly Vector4[] _lut = new Vector4[17 * 17 * 17];
    private Vector3 _previousOrigin;
    private bool _reset, _pending;
    private Reconstruction _lastMode;
    private CoastView _lastView;
    private Weather _weather;
    private int _settleFrames;
    private DlssSession? _dlss;
    private Vector2 _jitter;
    private float _delta;
    public bool DlssActive { get; private set; }
    public bool GeneratedFrame { get; private set; }
    public int GeneratedCount { get; private set; }
    public bool Accumulating => _pending || (_settleFrames < 16 && _lastMode != Reconstruction.Native);

    private struct Uniforms
    {
        public Matrix4x4 VP, Inverse, Previous, Light0, Light1, Light2;
        public Vector4 EyeTime, Sun, Origin, Size, Jitter, Sky, Lighting, Sea, Lens, Post, Style, Options, Wind, Fx, Counts;
    }

    public static Extent2D InternalSize(CoastFrame frame, Extent2D display)
    {
        float scale = frame.Film.Reconstruction is Reconstruction.TAAU or Reconstruction.DLSS ? frame.Film.Scale : 1;
        return new(Math.Max(1, (uint)MathF.Round(display.Width * scale)), Math.Max(1, (uint)MathF.Round(display.Height * scale)));
    }

    private static IReadOnlyList<RenderPassPlan> BuildGraph()
    {
        var g = new RenderGraph();
        foreach (string input in new[] { "previous depth", "old color" }) g.Import(input, State.StorageRead);
        foreach (string output in new[] { "scene", "visibility", "shadows", "moments", "gbuffer", "pyramid", "sky", "geometry AS", "material pages", "rays", "lit",
                     "indirect", "spectrum", "waves", "atmosphere", "field", "particles", "effects", "exposure", "resolved", "glow", "display" }) g.Import(output);
        g.Add("Stream", new ResourceUse("scene", State.TransferDestination));
        g.Add("Acceleration", new("scene", State.StorageRead), new("geometry AS", State.StorageWrite));
        g.Add("VirtualTexture", new("scene", State.StorageRead), new("material pages", State.StorageWrite));
        g.Add("Cull", new("scene", State.StorageRead), new("previous depth", State.StorageRead), new("visibility", State.StorageWrite));
        g.Add("CSM", new("visibility", State.Indirect), new("shadows", State.Depth));
        g.Add("Moments", new("shadows", State.Sampled), new("moments", State.StorageWrite));
        g.Add("GBuffer", new("visibility", State.Indirect), new("material pages", State.StorageRead), new("gbuffer", State.Color));
        g.Add("HiZ", new("gbuffer", State.Sampled), new("pyramid", State.StorageWrite));
        g.Add("Sky", new("scene", State.StorageRead), new("sky", State.StorageWrite));
        g.Add("RayQueries", new("geometry AS", State.StorageRead), new("gbuffer", State.Sampled),
            new("sky", State.StorageRead), new("rays", State.StorageWrite));
        g.Add("Lighting", new("moments", State.StorageRead), new("gbuffer", State.Sampled), new("rays", State.StorageRead),
            new("sky", State.StorageRead), new("lit", State.StorageWrite));
        g.Add("ScreenSpace", new("lit", State.StorageRead), new("pyramid", State.StorageRead), new("indirect", State.StorageWrite));
        g.Add("Spectrum", new("scene", State.StorageRead), new("spectrum", State.StorageWrite));
        g.Add("Ocean", new("indirect", State.StorageRead), new("spectrum", State.StorageRead), new("waves", State.StorageWrite));
        g.Add("Atmosphere", new("waves", State.StorageRead), new("atmosphere", State.StorageWrite));
        g.Add("Fluid", new("scene", State.StorageRead), new("field", State.StorageWrite));
        g.Add("Emit", new("field", State.StorageRead), new("particles", State.StorageWrite));
        g.Add("Particles", new("atmosphere", State.StorageRead), new("particles", State.StorageRead), new("effects", State.StorageWrite));
        g.Add("Exposure", new("effects", State.StorageRead), new("exposure", State.StorageWrite));
        g.Add("Temporal", new("exposure", State.StorageRead), new("old color", State.StorageRead), new("resolved", State.StorageWrite));
        g.Add("Bloom", new("resolved", State.StorageRead), new("glow", State.StorageWrite));
        g.Add("Composite", new("resolved", State.StorageRead), new("glow", State.StorageRead), new("display", State.Color));
        return g.Compile();
    }

    public void Draw(RenderSlot slot, SceneFrame frame, ImageView target, StageData stage, FrameProfiler profiler,
        DrawObjects drawObjects, Action waitForSlots, ulong serial)
    {
        var command = slot.Command;
        _cmd = command;
        Draws = 0;
        var coast = frame.Coast!;
        MeshActive = _mesh != null && coast.World.MeshShading;
        RateActive = _vrs && coast.World.VariableRate;
        Barrier();
        if (!_initialized) Initialize();
        GeneratedFrame = false;
        if (_pending && coast.Film.FrameGeneration && coast.Film.Reconstruction == _lastMode && coast.World.View == _lastView)
        {
            _pending = false;
            Bind();
            Composite(target);
            return;
        }
        _pending = false;
        foreach (var pass in Graph)
        {
            using var measure = profiler.Profiler.Begin(pass.Name);
            if (pass.Transitions.Count != 0) Barrier();
            switch (pass.Name)
            {
                case "Stream": Stream(frame, coast, stage); break;
                case "Acceleration": UpdateAcceleration(frame, stage, waitForSlots, serial); break;
                case "VirtualTexture":
                    if (_world.Changes.Count > 0) Dispatch("bake", (uint)_world.Changes.Count, 1);
                    break;
                case "Cull": Dispatch("cull", (uint)(_world.Items.Count + 63) / 64, 1); break;
                case "CSM": Geometry(true, slot, frame, drawObjects); break;
                case "Moments":
                    if (coast.Lighting.Shadows == ShadowFilter.Variance) Screen("variance", _targets[14].Extent);
                    break;
                case "GBuffer": Geometry(false, slot, frame, drawObjects); break;
                case "HiZ": Pyramid(); break;
                case "Sky": Screen("sky", _targets[20].Extent); break;
                case "RayQueries": if (_rays != null) Screen("rays", _size); break;
                case "Lighting": Screen("lighting", _size); break;
                case "ScreenSpace": Screen("screen", _size); break;
                case "Spectrum":
                    if (coast.Ocean?.FourierWaves == true)
                    {
                        Push(0);
                        Dispatch("fft", WaveSide, 1);
                        Barrier();
                        Push(1);
                        Dispatch("fft", WaveSide, 1);
                    }
                    break;
                case "Ocean": Screen("ocean", _size); break;
                case "Atmosphere": Screen("atmosphere", _size); break;
                case "Fluid": if (coast.Effects?.Smoke == true) Fluid(); break;
                case "Emit":
                    var bins = _buffers[3];
                    _vk.CmdFillBuffer(command, bins.Buffer, bins.Offset + ParticleBinsStart, bins.Size - ParticleBinsStart, 0);
                    Barrier();
                    Dispatch("emit", 128 + 3, 1);
                    break;
                case "Particles": Screen("particles", _size); break;
                case "Exposure": Dispatch("exposure", 1, 1); break;
                case "Temporal":
                    Resolve(coast);
                    GeneratedFrame = coast.Film.FrameGeneration && !_reset && coast.World.View == CoastView.Beauty;
                    if (GeneratedFrame)
                    {
                        _pending = true;
                        GeneratedCount++;
                    }
                    break;
                case "Bloom":
                    if (coast.Film.Bloom > 0 && coast.World.View == CoastView.Beauty)
                    {
                        for (uint passIndex = 0; passIndex < 3; passIndex++)
                        {
                            Push(passIndex);
                            Screen("bloom", new((_display.Width + 3) / 4, (_display.Height + 3) / 4));
                            if (passIndex != 2) Barrier();
                        }
                    }
                    break;
                case "Composite": Composite(target); break;
            }
        }
        CopyCounters(slot);
        _initialized = true;
        _frame++;
    }

    private const int CounterCount = 101;

    private void CopyCounters(RenderSlot slot)
    {
        // Read only the generated commands and two culling counters. The normal slot fence protects the CPU read.
        if (!_counters.TryGetValue(slot, out var target))
            _counters.Add(slot, target = _readback.Allocate(CounterCount * 4, 16));
        Barrier();
        var src = _buffers[3];
        var copy = new BufferCopy(src.Offset, target.Offset, CounterCount * 4);
        _vk.CmdCopyBuffer(_cmd, src.Buffer, target.Buffer, 1, &copy);
        TraceScene.Barrier(_vk, _cmd, Stage.CopyBit, Access.TransferWriteBit, Stage.HostBit, Access.HostReadBit);
    }

    public void Complete(RenderSlot slot)
    {
        _rays?.Collect(slot.Submission);
        if (!_counters.TryGetValue(slot, out var target)) return;
        Span<uint> entries = stackalloc uint[CounterCount];
        _readback.Read(target, MemoryMarshal.AsBytes(entries));
        int visible = 0, triangles = 0;
        for (int i = 0; i < 6; i++)
        {
            int count = (int)entries[i * 8 + 1];
            visible += count;
            triangles += count * (int)entries[i * 8] / 3;
        }
        Visible = visible + (int)entries[98];
        Rejected = (int)entries[96] - visible + (int)entries[99];
        Occluded = (int)entries[97];
        Impostors = (int)entries[3 * 8 + 1];
        GrassClusters = (int)entries[4 * 8 + 1];
        Triangles = triangles + (int)entries[100];
    }

    private void Resolve(CoastFrame coast)
    {
        bool previous = DlssActive;
        DlssActive = false;
        if (coast.Film.Reconstruction == Reconstruction.DLSS && coast.World.View == CoastView.Beauty)
        {
            _dlss ??= new DlssSession(_context);
            if (_dlss.Available)
            {
                DlssActive = _dlss.Resolve(_cmd, _targets, (_frame & 1) == 0 ? 17 : 18, _jitter, _delta, !previous || _reset);
                // NGX owns compute state during evaluation. Restore both bind points before subsequent passes.
                Barrier();
                Bind();
                if (DlssActive && !previous)
                    Console.WriteLine("[DLSS] NGX Super Resolution created and evaluated.");
            }
        }
        Screen(DlssActive ? "dlssDepth" : "temporal", _display);
    }

    private void Bind()
    {
        var set = _set;
        _vk.CmdBindDescriptorSets(_cmd, PipelineBindPoint.Compute, _layout, 0, 1, &set, 0, null);
        _vk.CmdBindDescriptorSets(_cmd, PipelineBindPoint.Graphics, _layout, 0, 1, &set, 0, null);
    }

    private void Initialize()
    {
        for (int i = FirstTexture; i < BindingCount; i++)
        {
            var target = _targets[i];
            var image = new ImageMemoryBarrier2
            {
                SType = StructureType.ImageMemoryBarrier2, Image = target.Image, SubresourceRange = target.Range,
                OldLayout = ImageLayout.Undefined, NewLayout = ImageLayout.General,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstStageMask = Stage.AllCommandsBit, DstAccessMask = Access.MemoryReadBit | Access.MemoryWriteBit,
            };
            var dep = new DependencyInfo
            {
                SType = StructureType.DependencyInfo, ImageMemoryBarrierCount = 1, PImageMemoryBarriers = &image,
            };
            _vk.CmdPipelineBarrier2(_cmd, &dep);
        }
        foreach (int i in new[] { 5, 6, 7, 8, 9 })
            _vk.CmdFillBuffer(_cmd, _buffers[i].Buffer, _buffers[i].Offset, _buffers[i].Size, 0);
    }

    private void Stream(SceneFrame frame, CoastFrame coast, StageData stage)
    {
        var world = coast.World;
        var sky = coast.Sky;
        var film = coast.Film;
        var lens = coast.Lens;
        Matrix4x4.Invert(frame.Camera.View, out var pose);
        var eye = pose.Translation;
        bool changed = _world.Update(eye, world.Seed, world.Foliage, world.Grass, world.UsePvs);
        _worldChanged = changed;
        if (changed)
        {
            Upload(1, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_world.Items)), stage);
            Upload(2, MemoryMarshal.AsBytes(_world.Table.AsSpan()), stage, CoastTerrain.TableOffset * 16);
            if (_world.Changes.Count > 0)
                Upload(2, MemoryMarshal.AsBytes(_world.Dirty.AsSpan(0, _world.Changes.Count)), stage, CoastTerrain.DirtyOffset * 16);
            foreach (var (slot, values) in _world.Changes)
                Upload(2, MemoryMarshal.AsBytes(values.AsSpan()), stage, (ulong)slot * CoastTerrain.PageSize * 16);
        }
        if (!_initialized) Upload(4, MemoryMarshal.AsBytes(_beacon.AsSpan()), stage);
        if (film.Grade && _grade != (film.Lift, film.Gain))
        {
            _grade = (film.Lift, film.Gain);
            for (int b = 0; b <= 16; b++)
            for (int g = 0; g <= 16; g++)
            for (int r = 0; r <= 16; r++)
            {
                var rgb = new Vector3(r, g, b) / 16;
                var graded = rgb * film.Gain + film.Lift * (Vector3.One - rgb);
                _lut[r + 17 * g + 289 * b] = new(Vector3.Clamp(graded, Vector3.Zero, Vector3.One), 1);
            }
            Upload(8, MemoryMarshal.AsBytes(_lut.AsSpan()), stage);
        }
        var origin = _world.Origin;
        var localEye = eye - origin;
        float time = world.Seconds;
        float dt = _initialized ? Math.Clamp(time - _lastTime, 0, 0.1f) : 0;
        float hour = sky.Hour + (sky.DayLengthSeconds > 0 ? (float)world.Elapsed * 24 / sky.DayLengthSeconds : 0);
        float altitude = 1.12f * MathF.Sin((hour - 6) * MathF.PI / 12);
        float azimuth = float.DegreesToRadians(sky.Azimuth) + (hour - 17.2f) * 0.11f;
        var sun = new Vector3(MathF.Sin(azimuth) * MathF.Cos(altitude), MathF.Sin(altitude),
            -MathF.Cos(azimuth) * MathF.Cos(altitude));
        var lighting = coast.Lighting;
        bool hardware = _context.SupportsPathTracing && coast.Rays;
        var ao = !hardware && lighting.Occlusion == AmbientOcclusion.RayTraced ? AmbientOcclusion.GTAO : lighting.Occlusion;
        var shadows = !hardware && lighting.Shadows == ShadowFilter.RayTraced ? ShadowFilter.PCSS : lighting.Shadows;
        var ocean = coast.Ocean;
        var fx = coast.Effects;
        if (fx != null || sky.Weather != Weather.Clear)
        {
            if (_atlasSeed != world.Seed)
            {
                var atlas = CoastParticles.BakeAtlas(world.Seed);
                Upload(8, MemoryMarshal.AsBytes(atlas.AsSpan()), stage, CoastParticles.FlipbookBase * 16);
                _atlasSeed = world.Seed;
            }
            if (fx?.Embers == true)
                Upload(8, MemoryMarshal.AsBytes(_sparks.Animate(time, fx.Wind, origin)), stage, CoastParticles.VertexBase * 16);
        }
        Vector2 jitter = film.Reconstruction == Reconstruction.Native ? default :
            new Vector2(Halton(_frame % 16 + 1, 2), Halton(_frame % 16 + 1, 3)) - new Vector2(0.5f);
        var projection = frame.Camera.Projection;
        var view = Matrix4x4.CreateTranslation(origin) * frame.Camera.View;
        var vp = view * projection;
        var previous = Matrix4x4.CreateTranslation(origin - _previousOrigin) * _previous;
        _reset = !_initialized || changed || time < _lastTime || film.Reconstruction != _lastMode ||
            world.View != _lastView || sky.Weather != _weather;
        _settleFrames = _reset || vp != _previous ? 1 : Math.Min(_settleFrames + 1, 16);
        _weather = sky.Weather;
        _lastMode = film.Reconstruction;
        _lastView = world.View;
        _jitter = jitter;
        _delta = dt;
        if (_reset) previous = vp;
        projection.M31 -= 2 * jitter.X / _size.Width;
        projection.M32 -= 2 * jitter.Y / _size.Height;
        var current = view * projection;
        if (!Matrix4x4.Invert(current, out var inverse)) throw new InvalidDataException("Invalid landscape camera.");
        var parameters = new Uniforms
        {
            VP = current, Inverse = inverse, Previous = previous,
            Light0 = Light(24), Light1 = Light(90), Light2 = Light(380),
            EyeTime = new(localEye, time), Sun = new(sun, hour),
            Origin = new(origin, dt), Size = new(_size.Width, _size.Height, _display.Width, _display.Height),
            Jitter = new(jitter, _frame % 65536, _reset ? 1 : 0),
            Sky = new(sky.CloudCover, sky.Haze, sky.HeightFog, (int)sky.Weather * sky.Intensity),
            Lighting = new((int)ao, (int)shadows, lighting.ScreenGI ? 1 : 0,
                (lighting.Reflections ? 1 : 0) + (lighting.EnvironmentLight ? 2 : 0) + (hardware && lighting.RayGI ? 4 : 0)),
            Sea = new(ocean?.Level ?? -10000, ocean?.Swell ?? 0, ocean?.Foam ?? 0,
                (ocean?.FourierWaves == true ? 1 : 0) + (ocean?.GerstnerWaves == true ? 2 : 0)),
            Lens = new(lens?.ApertureRadius ?? 0, lens?.FocusDistance ?? 10, film.MotionBlur, film.LensFlare),
            Post = new(film.ExposureEV, film.Bloom, film.ChromaticAberration, film.Vignette),
            Style = new(film.FilmGrain, film.Sharpen, film.Outline, film.Saturation),
            Options = new((int)film.Reconstruction, film.AutoExposure ? 1 : 0, film.Dither ? 1 : 0, film.Grade ? 1 : 0),
            Wind = new(fx?.Wind ?? default, fx?.Distortion ?? 0, fx?.Dissolve ?? 0),
            Fx = new(fx?.Spray == true ? 1 : 0, fx?.Embers == true ? 1 : 0, fx?.Smoke == true ? 1 : 0, fx?.Trails == true ? 1 : 0),
            Counts = new(_world.Items.Count, (int)world.View, world.OcclusionCulling && !_reset ? 1 : 0, (int)sky.Weather),
        };
        _previous = vp;
        _previousOrigin = origin;
        _lastTime = time;
        _vk.CmdUpdateBuffer(_cmd, _buffers[0].Buffer, _buffers[0].Offset, (uint)sizeof(Uniforms), &parameters);
        ResetDraws(frame);

        Matrix4x4 Light(float radius)
        {
            var center = localEye - Vector3.TransformNormal(Vector3.UnitZ, pose) * radius * 0.62f;
            var direction = sun.Y >= 0 ? sun : -sun;
            var light = Matrix4x4.CreateLookAt(center + direction * 800, center, Vector3.UnitY);
            var projection = Matrix4x4.CreateOrthographic(2 * radius, 2 * radius, 1, 1600);
            projection.M22 *= -1;
            var result = light * projection;
            result.M41 = MathF.Round(result.M41 * ShadowSide * 0.5f) * 2 / ShadowSide;
            result.M42 = MathF.Round(result.M42 * ShadowSide * 0.5f) * 2 / ShadowSide;
            return result;
        }
    }

    private static float Halton(uint index, uint radix)
    {
        float sum = 0, f = 1;
        while (index > 0)
        {
            f /= radix;
            sum += f * (index % radix);
            index /= radix;
        }
        return sum;
    }

    private void Upload(int binding, ReadOnlySpan<byte> bytes, StageData stage, ulong offset = 0)
    {
        var target = _buffers[binding];
        if (offset + (ulong)bytes.Length > target.Size) throw new InvalidOperationException("Coast upload exceeds buffer.");
        var source = stage(bytes);
        var copy = new BufferCopy(source.Offset, target.Offset + offset, source.Size);
        _vk.CmdCopyBuffer(_cmd, source.Buffer, target.Buffer, 1, &copy);
    }

    private void Barrier() => TraceScene.Barrier(_vk, _cmd, Stage.AllCommandsBit,
        Access.MemoryReadBit | Access.MemoryWriteBit, Stage.AllCommandsBit, Access.MemoryReadBit | Access.MemoryWriteBit);

    private void Push(uint a = 0, uint b = 0, uint c = 0, uint d = 0)
    {
        uint* data = stackalloc uint[4] { a, b, c, d };
        _vk.CmdPushConstants(_cmd, _layout, ShaderStageFlags.All, 0, 16, data);
    }

    private void Dispatch(string name, uint x, uint y)
    {
        _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Compute, Program(name));
        _vk.CmdDispatch(_cmd, x, y, 1);
    }

    private void Screen(string name, Extent2D size) => Dispatch(name, (size.Width + 7) / 8, (size.Height + 7) / 8);

    private void Fluid()
    {
        // Advect, compute divergence, solve pressure with Jacobi iterations, then project.
        for (uint pass = 0; pass <= 14; pass++)
        {
            Push(pass);
            Dispatch("fluid", 16, 16);
            if (pass != 14) Barrier();
        }
    }

    private void Pyramid()
    {
        var size = _size;
        uint offset = 0, previous = 0;
        for (uint mip = 0; ; mip++)
        {
            Push(mip, offset, previous);
            Screen("hiz", size);
            if (size.Width == 1 && size.Height == 1) break;
            previous = offset;
            offset += size.Width * size.Height;
            size = new((size.Width + 1) / 2, (size.Height + 1) / 2);
            Barrier();
        }
    }
}
