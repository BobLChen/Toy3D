using System.Numerics;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class CoastRenderer
{
    internal delegate void DrawObjects(RenderSlot slot, IReadOnlyList<DrawBatch> batches, PipelineLayout layout, DescriptorSetLayout material,
        IndirectMeshes indirect = default);
    internal delegate BufferSlice StageData(ReadOnlySpan<byte> bytes);
    private CoastGraph _graph;
    private CommandBuffer _cmd;
    private const ulong DebugMapStart = (256 + 12 * CoastTerrain.MaxObjects + CoastTerrain.Capacity) * 4;
    private const ulong ParticleBinsStart = DebugMapStart + 4 * 65536;
    private readonly CoastParticles _sparks = new();
    private int? _atlasSeed;
    private bool _fieldReady, _simulateSmoke, _smokeReady;
    private (bool GPU, bool Compute, bool Spray, int Count, bool Flow, bool Field, float Strength, Vector2 Wind, Vector2 Center, float Radius) _effectKey;
    private uint _cpuSegments;
    internal uint ActiveSprites { get; private set; }
    internal uint BusiestTile { get; private set; }
    private uint _frame;
    private float _lastTime;
    private Matrix4x4 _previous;
    private (Vector3 Lift, Vector3 Gain, string Path, Assets.AssetCatalog? Catalog)? _grade;
    private Matrix4x4 _lastProjection, _lastPose;
    private bool _cut;
    internal bool HistoryReset => _reset;
    internal BufferSlice ExposureBuffer => _buffers[9];
    internal ImageTarget Resolved => _targets[(_frame & 1) == 0 ? 18 : 17];
    private readonly Vector4[] _lut = new Vector4[17 * 17 * 17];
    private Vector3 _previousOrigin;
    private bool _reset, _pending, _foamReady;
    private float _lastWaveTime;
    private Reconstruction _lastMode;
    private CoastView _lastView;
    private Weather _weather;
    private RenderFeature _debug;
    private UInt128 _disabled;
    private long _meshRevision;
    private int _settleFrames;
    private DlssSession? _dlss;
    private Vector2 _jitter;
    private (Vector4 Sun, Vector4 Haze, float Altitude, UInt128 Mask, RenderFeature Debug, bool Multiple)? _skyKey;
    private (float Haze, bool Rayleigh, bool Mie)? _scatterKey;
    private (AmbientOcclusion AO, ShadowFilter Shadow, bool GI, bool ScreenGI, bool IBL, bool SSR,
        float Radius, float SunRadius, float Filter, int Bounces, int Samples, float Thickness, bool Denoise) _lastLight;
    private bool? _treeNoise;
    private bool _refreshSky, _dfgReady, _iblReady;
    private float _delta;
    public CoastStatus Status { get; private set; }
    public bool DlssActive { get; private set; }
    public bool GeneratedFrame { get; private set; }
    public int GeneratedCount { get; private set; }
    public bool Accumulating => Streaming || _pending || (_settleFrames < 16 && Status.Active is Reconstruction.TAA or Reconstruction.TAAU or Reconstruction.DLSS);

    private struct Uniforms
    {
        public Matrix4x4 VP, Inverse, Previous, Light0, Light1, Light2;
        public Vector4 EyeTime, Sun, Origin, Size, Jitter, Sky, Lighting, Sea, Lens, Post, Style, Options, Wind, Fx, Counts;
        public uint Low, Mid, High, Reserved;
        public uint Debug, Mip, Paths, Passes;
        public Vector4 Streaming, LightParameters, Atmosphere, Precipitation, Absorption, WaveParameters;
        public Vector4 Emitter, Particles, Simulation, Film, Grading, Distortion, FieldParameters, RaySettings;
    }

    public static Extent2D InternalSize(CoastFrame frame, Extent2D display)
    {
        float scale = frame.Reconstruction is Reconstruction.TAAU or Reconstruction.DLSS or Reconstruction.Spatial ? Math.Clamp(frame.Film.Scale, 0.5f, 1) : 1;
        return new(Math.Max(1, (uint)MathF.Round(display.Width * scale)), Math.Max(1, (uint)MathF.Round(display.Height * scale)));
    }

    public void Draw(RenderSlot slot, SceneFrame frame, ImageView target, StageData stage, FrameProfiler profiler,
        DrawObjects drawObjects, Action waitForSlots, ulong serial)
    {
        var command = slot.Command;
        _cmd = command;
        Draws = 0;
        _streamingMeshes = frame.StreamStatus.Loading;
        var coast = frame.Coast!;
        MeshActive = _terrain && _mesh != null && coast.World.MeshShading && coast.On(RenderFeature.MeshShader);
        RateActive = _terrain && _vrs && coast.World.VariableRate && coast.On(RenderFeature.VRS);
        Barrier();
        GeneratedFrame = false;
        bool interpolate = coast.Interpolate;
        var pose = frame.Camera.World;
        _cut = !_initialized || frame.StreamRevision != _meshRevision || frame.Camera.Projection != _lastProjection ||
            Vector3.DistanceSquared(pose.Translation, _lastPose.Translation) > 36 ||
            Vector3.Dot(new(pose.M31, pose.M32, pose.M33), new(_lastPose.M31, _lastPose.M32, _lastPose.M33)) < 0.82f ||
            Vector3.Dot(new(pose.M21, pose.M22, pose.M23), new(_lastPose.M21, _lastPose.M22, _lastPose.M23)) < 0.82f;
        if (_pending && interpolate && !_cut && coast.Reconstruction == _lastMode && coast.World.DisabledMask == _disabled &&
            coast.World.View == _lastView && _debug == coast.World.DebugFeature)
        {
            using var timing = slot.Measure("Composite");
            _pending = false;
            Bind();
            Composite(target);
            return;
        }
        _pending = false;
        _meshRevision = frame.StreamRevision;
        _lastPose = pose;
        _lastProjection = frame.Camera.Projection;
        var features = CoastFeatures.From(frame, _context.SupportsPathTracing);
        if (_graph.Features != features) Configure(CoastGraph.Get(features), waitForSlots);
        ReserveMeshes(features.GpuDriven ? frame.OpaqueCount : 0, waitForSlots);
        if (!_initialized) Initialize();
        foreach (var pass in _graph.Steps)
        {
            using var measure = profiler.Profiler.Begin(pass.Name);
            using var timing = slot.Measure(pass.Name);
            if (pass.Before != 0 && pass.After != 0)
                TraceScene.Barrier(_vk, _cmd, pass.Before, Access.MemoryWriteBit, pass.After, Access.MemoryReadBit | Access.MemoryWriteBit);
            switch (pass.Name)
            {
                case "Stream":
                    Stream(frame, coast, stage);
                    if (_meshCount > 0) UploadMeshes(slot, frame, stage);
                    break;
                case "Acceleration": UpdateAcceleration(frame, stage, waitForSlots, serial); break;
                case "VirtualTexture":
                    if (_terrain && _treeNoise != coast.On(RenderFeature.Noise) && coast.World.Foliage && coast.On(RenderFeature.Foliage) && coast.On(RenderFeature.Impostor))
                    {
                        Dispatch("impostor", 6, 12 * 8);
                        _treeNoise = coast.On(RenderFeature.Noise);
                        ComputeBarrier();
                    }
                    if (_world.BakeCount > 0) Dispatch("bake", (uint)_world.BakeCount, 1);
                    break;
                case "Cull" when !features.GpuDriven: break;
                case "Cull":
                case "CullDetail":
                    if (_meshCount > 0 && pass.Name == "CullDetail")
                        TraceScene.Barrier(_vk, _cmd, Stage.VertexInputBit | Stage.DrawIndirectBit,
                            Access.VertexAttributeReadBit | Access.IndirectCommandReadBit, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit);
                    Push(pass.Name == "CullDetail" ? 2u : features.Occlusion ? 1u : 0u,
                        (uint)_meshCount, (uint)(_meshStart / 4), (uint)sizeof(InstanceData) / 4);
                    uint jobs = (uint)(_world.Items.Count + _meshCount);
                    if (jobs != 0) Dispatch("cull", (jobs + 63) / 64, 1);
                    break;
                case "CSM": Geometry(GeometryPass.Shadows, slot, frame, drawObjects); break;
                case "Moments": Screen("variance", _targets[14].Extent); break;
                case "Occluders": Geometry(GeometryPass.Occluders, slot, frame, drawObjects); break;
                case "GBuffer":
                    Geometry(features.Occlusion ? GeometryPass.Detail : GeometryPass.All, slot, frame, drawObjects);
                    break;
                case "EarlyHiZ":
                case "HiZ": Pyramid(); break;
                case "Sky":
                    if (_refreshSky)
                    {
                        var key = (coast.Sky.Haze, coast.On(RenderFeature.Rayleigh), coast.On(RenderFeature.Mie));
                        if (coast.Sky.MultipleScattering && coast.On(RenderFeature.AtmosphericScattering) &&
                            coast.On(RenderFeature.RayMarching) && key != _scatterKey)
                        {
                            Push(1);
                            Screen("sky", new(32, 32));
                            ComputeBarrier();
                            _scatterKey = key;
                        }
                        Push();
                        Screen("sky", new(256, 128));
                        _iblReady = false;
                    }
                    if (coast.Ibl && !_iblReady)
                    {
                        ComputeBarrier();
                        Push(2);
                        Screen("prefilter", new(64, 32));
                        ComputeBarrier();
                        Push(_dfgReady ? 0u : 1u);
                        Screen("prefilter", new(128, 192));
                        _dfgReady = _iblReady = true;
                    }
                    break;
                case "RayQueries": Screen("rays", _size); break;
                case "Lighting": Screen("lighting", _size); break;
                case "ScreenSpace":
                    // Ray visibility is consumed at the same pixel before reusing the fog image for the bilateral pass.
                    Screen("indirect", _size);
                    ComputeBarrier();
                    Screen("screen", _size);
                    break;
                case "Spectrum":
                    Push(0);
                    Dispatch("fft", WaveSide, 1);
                    ComputeBarrier();
                    Push(1);
                    Dispatch("fft", WaveSide, 1);
                    break;
                case "Ocean":
                    if (coast.Foam)
                    {
                        float dt = _lastTime - _lastWaveTime;
                        Push(_foamReady && dt is >= 0 and <= 0.5f ? 0u : 1u, BitConverter.SingleToUInt32Bits(dt));
                        Screen("foam", new(WaveSide, WaveSide));
                        ComputeBarrier();
                    }
                    _lastWaveTime = _lastTime;
                    _foamReady = coast.Foam;
                    Screen("ocean", _size);
                    break;
                case "Atmosphere": Screen("atmosphere", _size); break;
                case "Transparency":
                    if (frame.TransparentBatches.Count != 0) Transparency(slot, frame, drawObjects);
                    break;
                case "Fluid":
                    if (_simulateSmoke) Fluid();
                    break;
                case "Emit":
                    var bins = _buffers[3];
                    _vk.CmdFillBuffer(command, bins.Buffer, bins.Offset + ParticleBinsStart, _meshStart - ParticleBinsStart, 0);
                    Barrier();
                    Dispatch("emit", 128 + (_cpuSegments + 63) / 64, 1);
                    break;
                case "Particles": Screen("particles", _size); break;
                case "Exposure": Dispatch("exposure", 1, 1); break;
                case "Temporal":
                    Resolve(coast);
                    GeneratedFrame = interpolate && !_reset;
                    if (GeneratedFrame)
                    {
                        _pending = true;
                        GeneratedCount++;
                    }
                    break;
                case "Bloom":
                    for (uint passIndex = 0; passIndex < 7; passIndex++)
                    {
                        uint level = passIndex <= 3 ? passIndex : 6 - passIndex;
                        uint factor = 4u << (int)level;
                        Push(passIndex, level);
                        Screen("bloom", new((_display.Width + factor - 1) / factor, (_display.Height + factor - 1) / factor));
                        if (passIndex != 6) ComputeBarrier();
                    }
                    break;
                case "Composite": Composite(target); break;
                default: throw new InvalidOperationException($"Unknown render pass '{pass.Name}'.");
            }
        }
        var active = coast.ActiveReconstruction(DlssActive);
        Status = new(coast.Requested, active, interpolate, _rays != null, features.GpuDriven,
            features.Deferred, MeshActive, RateActive, _debug, _disabled, coast.SelectShadow(features.Rays), coast.SelectOcclusion(features.Rays));
        CopyCounters(slot);
        _initialized = true;
        _frame++;
    }

    private const int FeedbackStart = 112, CounterCount = 128;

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
        for (int i = 0; i < 13; i++)
        {
            if (i is >= 6 and < 12) continue;
            int count = (int)entries[i * 8 + 1];
            visible += count;
            triangles += count * (int)entries[i * 8] / 3;
        }
        ActiveSprites = entries[110];
        BusiestTile = entries[111];
        VisiblePages = 0;
        foreach (var mask in entries[FeedbackStart..(FeedbackStart + CoastTerrain.VirtualPages / 32)]) VisiblePages += BitOperations.PopCount(mask);
        visible -= (int)entries[109];
        Visible = visible + (int)entries[106];
        Rejected = (int)entries[104] - visible + (int)entries[107];
        Occluded = (int)entries[105];
        Impostors = (int)entries[3 * 8 + 1];
        GrassClusters = (int)entries[4 * 8 + 1];
        Triangles = triangles + (int)entries[108];
    }

    private void Resolve(CoastFrame coast)
    {
        bool previous = DlssActive;
        DlssActive = false;
        if (coast.Reconstruction == Reconstruction.DLSS && coast.FilmView)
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
        Push(coast.ActiveReconstruction(DlssActive) == Reconstruction.Spatial || (previous && !DlssActive) ? 1u : 0u);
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
            if (i != 21 || !_graph.ReuseLighting) InitializeImage(_targets[i]);
        for (int i = 5; i <= 9; i++)
            _vk.CmdFillBuffer(_cmd, _buffers[i].Buffer, _buffers[i].Offset, _buffers[i].Size, 0);
        Barrier();
    }

    private void InitializeImage(ImageTarget target)
    {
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

    private void Stream(SceneFrame frame, CoastFrame coast, StageData stage)
    {
        var world = coast.World;
        var sky = coast.Sky;
        var film = coast.Film;
        var lens = coast.Lens;
        var pose = frame.Camera.World;
        var eye = pose.Translation;
        bool changed = _world.Update(eye, world, frame.Assets);
        _worldChanged = _world.GeometryChanged;
        if (changed)
        {
            if (_world.InstancesChanged && _world.Items.Count > 0) Upload(1, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_world.Items)), stage);
            if (_world.Changes.Count > 0) Upload(2, MemoryMarshal.AsBytes(_world.Table.AsSpan()), stage, CoastTerrain.TableOffset * 16);
            if (_world.DirtyCount > 0)
                Upload(2, MemoryMarshal.AsBytes(_world.Dirty.AsSpan(0, _world.DirtyCount)), stage, CoastTerrain.DirtyOffset * 16);
            foreach (var (slot, values) in _world.Changes)
                Upload(2, MemoryMarshal.AsBytes(values.AsSpan()), stage, (ulong)slot * CoastTerrain.PageSize * 16);
        }
        if (!_initialized && _beacon.Length > 0) Upload(4, MemoryMarshal.AsBytes(_beacon.AsSpan()), stage);
        string path = film.LutPath ?? "";
        var grade = (film.Lift, film.Gain, path, path.Length > 0 ? frame.Assets.Catalog : null);
        if (coast.On(RenderFeature.LUT) && film.LutStrength > 0 && _grade != grade)
        {
            ColorLut? table = null;
            if (path.Length > 0)
            {
                try { table = ColorLut.Load(frame.Assets, path); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"[Coast] LUT unavailable ({ex.GetType().Name}). Using lift and gain.");
                }
            }
            for (int b = 0; b <= 16; b++)
            for (int g = 0; g <= 16; g++)
            for (int r = 0; r <= 16; r++)
            {
                var rgb = new Vector3(r, g, b) / 16;
                var graded = table?.Sample(rgb) ?? (rgb * film.Gain + film.Lift * (Vector3.One - rgb));
                _lut[r + 17 * g + 289 * b] = new(Vector3.Clamp(graded, Vector3.Zero, Vector3.One), 1);
            }
            Upload(8, MemoryMarshal.AsBytes(_lut.AsSpan()), stage);
            _grade = grade;
        }
        var origin = _world.Origin;
        var localEye = eye - origin;
        float time = world.Seconds;
        float dt = _initialized ? Math.Clamp(time - _lastTime, 0, 0.1f) : 0;
        var solar = sky.SunAt(world.Elapsed, coast.On(RenderFeature.DayNight));
        var sun = new Vector3(solar.X, solar.Y, solar.Z);
        var rainSnow = coast.On(RenderFeature.Weather) ? sky.PrecipitationAt(world.Elapsed) : default;
        var weather = rainSnow == default ? Weather.Clear : rainSnow.X >= rainSnow.Y ? Weather.Rain : Weather.Snow;
        var lighting = coast.Lighting;
        bool hardware = _graph.Features.Rays;
        PrepareRayMaterials(frame, hardware);
        var ao = coast.SelectOcclusion(hardware);
        var shadows = coast.SelectShadow(hardware);
        var ocean = coast.Ocean;
        var fx = coast.Effects;
        bool cpu = fx?.Embers == true && coast.On(RenderFeature.CPUParticle);
        bool gpu = coast.On(RenderFeature.GPUParticle);
        int sparks = cpu ? Math.Clamp(fx!.EmberCount, 0, CoastParticles.MaxSparks) : 0;
        _cpuSegments = (uint)(sparks * CoastParticles.Segments);
        if (fx != null || weather != Weather.Clear || world.DebugFeature is >= RenderFeature.Flipbook and <= RenderFeature.VectorField)
        {
            if (_atlasSeed != world.Seed)
            {
                var atlas = CoastParticles.BakeAtlas(world.Seed);
                Upload(8, MemoryMarshal.AsBytes(atlas.AsSpan()), stage, CoastParticles.FlipbookBase * 16);
                _atlasSeed = world.Seed;
            }
            if (!_fieldReady && coast.On(RenderFeature.VectorField))
            {
                var field = CoastParticles.BakeField();
                Upload(8, MemoryMarshal.AsBytes(field.AsSpan()), stage, CoastParticles.FieldBase * 16);
                _fieldReady = true;
            }
            if (sparks != 0)
            {
                var points = _sparks.Animate(time, fx!.Wind, origin, fx.Emitter, sparks, fx.TrailLifetime);
                Upload(8, MemoryMarshal.AsBytes(points), stage, CoastParticles.VertexBase * 16);
            }
        }
        bool spatial = coast.Reconstruction == Reconstruction.Spatial ||
            (coast.Reconstruction == Reconstruction.DLSS && !coast.On(RenderFeature.TAAU) &&
                (!coast.FilmView || _dlss is { Available: false }));
        Vector2 jitter = coast.Reconstruction == Reconstruction.Native || spatial ? default :
            new Vector2(Halton(_frame % 16 + 1, 2), Halton(_frame % 16 + 1, 3)) - new Vector2(0.5f);
        var projection = frame.Camera.Projection;
        var view = frame.Camera.ViewRelativeTo(origin);
        var vp = view * projection;
        var previous = Matrix4x4.CreateTranslation(origin - _previousOrigin) * _previous;
        var lightKey = (ao, shadows, hardware && coast.RayGI, coast.ScreenGI, coast.Ibl, coast.Reflections,
            lighting.OcclusionRadius, lighting.SunRadius, lighting.FilterRadius, lighting.DiffuseBounces,
            lighting.OcclusionSamples, lighting.ReflectionThickness, lighting.DenoiseIndirect);
        _reset = _materialsChanged || lightKey != _lastLight || _cut || _worldChanged || time < _lastTime || coast.Reconstruction != _lastMode ||
            world.View != _lastView || weather != _weather || world.DebugFeature != _debug || world.DisabledMask != _disabled;
        var effectKey = (gpu, coast.On(RenderFeature.ComputeParticles), fx?.Spray == true, fx?.SprayCount ?? 0,
            coast.On(RenderFeature.FlowMap), coast.On(RenderFeature.VectorField), fx?.FieldStrength ?? 0, fx?.Wind ?? default,
            fx?.SprayCenter ?? default, fx?.SprayRadius ?? 0);
        bool seek = !_initialized || time < _lastTime || time - _lastTime > 0.5f;
        bool resetParticles = seek || effectKey != _effectKey || origin != _previousOrigin || weather != _weather;
        bool resetSmoke = seek || !_smokeReady || effectKey != _effectKey;
        _smokeReady = _graph.Features.Smoke;
        _simulateSmoke = resetSmoke || dt > 0;
        _effectKey = effectKey;
        _lastLight = lightKey;
        _debug = world.DebugFeature;
        _disabled = world.DisabledMask;
        _settleFrames = _reset || vp != _previous ? 1 : Math.Min(_settleFrames + 1, 16);
        _weather = weather;
        _lastMode = coast.Reconstruction;
        _lastView = world.View;
        _jitter = jitter;
        _delta = dt;
        if (_reset) previous = vp;
        // Shift clip XY by the requested subpixel offset times clip W. W is constant for orthographic views.
        float dx = 2 * jitter.X / _size.Width, dy = 2 * jitter.Y / _size.Height;
        projection.M31 += dx * projection.M34;
        projection.M32 += dy * projection.M34;
        projection.M41 += dx * projection.M44;
        projection.M42 += dy * projection.M44;
        var current = view * projection;
        if (!Matrix4x4.Invert(current, out var inverse)) throw new InvalidDataException("Invalid landscape camera.");
        var parameters = new Uniforms
        {
            VP = current, Inverse = inverse, Previous = previous,
            Light0 = Light(24), Light1 = Light(90), Light2 = Light(380),
            EyeTime = new(localEye, time), Sun = solar,
            Origin = new(origin, dt), Size = new(_size.Width, _size.Height, _display.Width, _display.Height),
            Jitter = new(jitter, _frame % 65536, _reset ? 1 : 0),
            Sky = new(sky.CloudCover, sky.Haze, sky.HeightFog, rainSnow.X + rainSnow.Y),
            Precipitation = new(rainSnow, 0, 0),
            Atmosphere = new(Math.Clamp(sky.VolumeDensity, 0, 5), Math.Clamp(sky.CloudSteps, 4, 96),
                Math.Clamp(sky.FogSteps, 4, 96), sky.MultipleScattering ? 1 : 0),
            WaveParameters = new(Math.Clamp(ocean?.WaveSteepness ?? 1, 0, 2), fx?.SprayCenter.X ?? 0,
                fx?.SprayCenter.Y ?? 0, Math.Clamp(fx?.SprayRadius ?? 0, 0, 250)),
            Lighting = new((int)ao, (int)shadows, coast.ScreenGI ? 1 : 0,
                (coast.Reflections ? 1 : 0) + (coast.Ibl ? 2 : 0) + (hardware && coast.RayGI ? 4 : 0)),
            Sea = new(ocean?.Level ?? -10000, Math.Clamp(ocean?.Swell ?? 0, 0, 3), coast.Foam ? ocean!.Foam : 0,
                (_graph.Features.Spectrum ? 1 : 0) + (coast.Gerstner ? 2 : 0) + (coast.Foam ? 4 : 0)),
            Absorption = new(Vector3.Clamp(ocean?.Absorption ?? default, Vector3.Zero, new Vector3(100)),
                Math.Clamp(ocean?.FoamHalfLife ?? 2.4f, 0.1f, 20)),
            Lens = new(coast.On(RenderFeature.DepthOfField) ? lens?.ApertureRadius ?? 0 : 0,
                Math.Max(0.01f, lens?.FocusDistance ?? 10), coast.On(RenderFeature.MotionBlur) ? film.MotionBlur : 0,
                coast.On(RenderFeature.LensFlare) ? film.LensFlare : 0),
            Post = new(film.ExposureEV, _graph.Features.Bloom ? film.Bloom : 0,
                coast.On(RenderFeature.ChromaticAberration) ? film.ChromaticAberration : 0,
                coast.On(RenderFeature.Vignette) ? film.Vignette : 0),
            Style = new(coast.On(RenderFeature.FilmGrain) ? film.FilmGrain : 0, coast.On(RenderFeature.Sharpen) ? film.Sharpen : 0,
                coast.On(RenderFeature.Outline) ? film.Outline : 0, film.Saturation),
            Film = new(Math.Clamp(film.BloomThreshold, 0, 16), Math.Clamp(film.ExposureSpeed, 0.1f, 12),
                Math.Clamp(film.OutlineWidth, 1, 6), Math.Clamp(film.Contrast, 0.1f, 2)),
            Grading = new(coast.On(RenderFeature.LUT) ? Math.Clamp(film.LutStrength, 0, 1) : 0,
                projection.M44 == 1 ? 0 : 0.5f * MathF.Abs(projection.M22), projection.M44, 0),
            Options = new(spatial ? 0 : (int)coast.Reconstruction, film.AutoExposure && coast.On(RenderFeature.AutoExposure) ? 1 : 0,
                film.Dither && coast.On(RenderFeature.Dithering) ? 1 : 0, film.Grade && coast.On(RenderFeature.ColorGrading) ? 1 : 0),
            Wind = new(fx?.Wind ?? default, coast.On(RenderFeature.Distortion) ? fx?.Distortion ?? 0 : 0,
                coast.On(RenderFeature.Dissolve) ? fx?.Dissolve ?? 0 : 0),
            Fx = new(gpu && fx?.Spray == true ? 1 : 0, cpu ? 1 : 0, _graph.Features.Smoke ? 1 : 0,
                fx?.Trails == true && coast.On(RenderFeature.Trail) ? 1 : 0),
            RaySettings = new(_rayMaterials.Length, Math.Clamp(lighting.OcclusionSamples, 1, 32),
                Math.Clamp(lighting.ReflectionThickness, 0.01f, 1), lighting.DenoiseIndirect ? 1 : 0),
            Distortion = new((fx?.DistortionSource ?? default) - origin, Math.Clamp(fx?.DistortionRadius ?? 2, 0.01f, 50)),
            FieldParameters = new(Math.Clamp(fx?.FlowSpeed ?? 0.34f, -5, 5), Math.Clamp(fx?.NoiseFrequency ?? 1, 0.05f, 16),
                hardware && frame.TraceObjects.Exists(item => item.Instance.Dissolve > 0) ? 1 : 0, MathF.Abs(projection.M22)),
            Emitter = new(fx?.Emitter ?? default, Math.Clamp(fx?.RibbonWidth ?? 0.036f, 0.003f, 0.2f)),
            Particles = new(_cpuSegments, Math.Clamp(fx?.SprayCount ?? 0, 0, 1024),
                Math.Clamp(fx?.SoftDistance ?? 0.34f, 0.01f, 2), Math.Clamp(fx?.FieldStrength ?? 0, 0, 4)),
            Simulation = new(world.Seed & 65535, dt, frame.TransparentBatches.Count,
                (resetParticles ? 1 : 0) + (resetSmoke ? 2 : 0)),
            Counts = new(_world.Items.Count, DiagnosticView(world), coast.Cull ? 1 : 0, (int)weather),
            Low = (uint)_disabled, Mid = (uint)(_disabled >> 32), High = (uint)(_disabled >> 64),
            Debug = (uint)_debug, Mip = (uint)Math.Clamp(world.DepthMip, 0, _pyramid.Length - 1),
            Paths = (MeshActive ? 1u : 0u) | (RateActive ? 2u : 0u) | (hardware ? 4u : 0u) | (world.Beacon ? 8u : 0u),
            Passes = (uint)_graph.Steps.Length,
            LightParameters = new(Math.Clamp(lighting.OcclusionRadius, 0.05f, 6), Math.Clamp(lighting.SunRadius, 0.001f, 0.1f),
                Math.Clamp(lighting.DiffuseBounces, 1, 4), Math.Clamp(lighting.FilterRadius, 0.25f, 9)),
            Streaming = new(_world.Resident, _world.Changes.Count, _world.Loading ? 1 : 0, _world.HiddenCells),
        };
        var skyKey = (parameters.Sun, parameters.Sky, localEye.Y, _disabled, _debug, sky.MultipleScattering);
        _refreshSky = _skyKey != skyKey;
        _skyKey = skyKey;
        _previous = vp;
        _previousOrigin = origin;
        _lastTime = time;
        _vk.CmdUpdateBuffer(_cmd, _buffers[0].Buffer, _buffers[0].Offset, (uint)sizeof(Uniforms), &parameters);
        if (_debug == RenderFeature.RenderGraph) Upload(0, _graph.Chart, stage, (ulong)sizeof(Uniforms));
        ResetDraws(frame, current, localEye, stage);

        float Snap(float value, float x, float z)
        {
            const double units = ShadowSide * 0.5;
            double shift = (origin.X * (double)x + origin.Z * (double)z) * units;
            return (float)((Math.Round(value * units - shift) + shift) / units);
        }

        Matrix4x4 Light(float radius)
        {
            var center = localEye - Vector3.TransformNormal(Vector3.UnitZ, pose) * radius * 0.62f;
            var direction = sun.Y >= 0 ? sun : -sun;
            var light = Matrix4x4.CreateLookAt(center + direction * 800, center, Vector3.UnitY);
            var projection = Matrix4x4.CreateOrthographic(2 * radius, 2 * radius, 1, 1600);
            projection.M22 *= -1;
            var result = light * projection;
            // Quantize in the global light grid. Only the fractional texel offset enters the local float matrix.
            result.M41 = Snap(result.M41, result.M11, result.M31);
            result.M42 = Snap(result.M42, result.M12, result.M32);
            return result;
        }
    }

    private static int DiagnosticView(Coast world) => world.DebugFeature switch
    {
        RenderFeature.None => (int)world.View,
        RenderFeature.SSAO or RenderFeature.HBAO or RenderFeature.GTAO or RenderFeature.RTAO => (int)CoastView.Occlusion,
        RenderFeature.GI or RenderFeature.SSGI => (int)CoastView.Indirect,
        RenderFeature.SSR => (int)CoastView.Reflections,
        RenderFeature.CSM => (int)CoastView.Cascades,
        RenderFeature.RayTracing or RenderFeature.PBR or RenderFeature.IBL or RenderFeature.PCF or RenderFeature.PCSS or
            RenderFeature.VSM or RenderFeature.RayTracedShadow => 13,
        >= RenderFeature.AtmosphericScattering and <= RenderFeature.RayMarching or RenderFeature.DayNight or
            RenderFeature.Weather => 14,
        >= RenderFeature.FFTOcean and <= RenderFeature.Underwater => 15,
        >= RenderFeature.CPUParticle and <= RenderFeature.OIT => 16,
        RenderFeature.HiZ => (int)CoastView.HiZ,
        RenderFeature.WorldPartition or RenderFeature.WorldStreaming or RenderFeature.FloatingOrigin or RenderFeature.PVS or
            RenderFeature.Heightmap or RenderFeature.TerrainLOD or RenderFeature.GeometryClipmap or RenderFeature.VirtualTexture or
            RenderFeature.RuntimeVirtualTexture or RenderFeature.ProceduralGeneration or RenderFeature.PCG or
            RenderFeature.MeshShader or RenderFeature.VRS or RenderFeature.Grass or RenderFeature.Foliage or
            RenderFeature.Impostor or RenderFeature.Billboard => (int)CoastView.Albedo,
        RenderFeature.RenderGraph or RenderFeature.GPUDriven or RenderFeature.OcclusionCulling or
            RenderFeature.FrustumCulling or RenderFeature.Deferred => 12,
        _ => 0,
    };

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

    private void ComputeBarrier() => TraceScene.Barrier(_vk, _cmd, Stage.ComputeShaderBit,
        Access.ShaderStorageWriteBit, Stage.ComputeShaderBit, Access.ShaderStorageReadBit | Access.ShaderStorageWriteBit);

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
        for (uint pass = 0; pass <= 34; pass++)
        {
            Push(pass);
            Dispatch("fluid", 16, 16);
            if (pass != 34) ComputeBarrier();
        }
    }

    private void Pyramid()
    {
        for (int i = 0; i < _pyramid.Length; i++)
        {
            if (i != 0) ComputeBarrier();
            var level = _pyramid[i];
            Push((uint)i, level.Offset, i == 0 ? 0 : _pyramid[i - 1].Offset);
            Screen("hiz", new(level.Width, level.Height));
        }
    }
}
