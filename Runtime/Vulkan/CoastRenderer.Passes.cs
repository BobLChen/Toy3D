using System.Numerics;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Access = Silk.NET.Vulkan.AccessFlags2;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using Execution = Toy3D.SceneRenderer.Execution;

namespace Toy3D.Vulkan;

/// <summary>Vulkan recorders. The camera graph owns scheduling, dependencies and profiling.</summary>
internal sealed unsafe partial class CoastRenderer
{
    private Guid? _lastLens;

    private bool CameraCut(SceneFrame frame)
    {
        var pose = frame.Camera.World;
        return !_initialized || frame.Coast?.Lens?.Id != _lastLens || frame.StreamRevision != _meshRevision || frame.Camera.Projection != _lastProjection ||
            Vector3.DistanceSquared(pose.Translation, _lastPose.Translation) > 36 ||
            Vector3.Dot(new(pose.M31, pose.M32, pose.M33), new(_lastPose.M31, _lastPose.M32, _lastPose.M33)) < 0.82f ||
            Vector3.Dot(new(pose.M21, pose.M22, pose.M23), new(_lastPose.M21, _lastPose.M22, _lastPose.M23)) < 0.82f;
    }

    internal bool CanPresentHistory(SceneFrame frame, CompiledCameraGraph graph)
    {
        var coast = frame.Coast!;
        return _pending && graph == _graph && coast.Interpolate && !CameraCut(frame) &&
            coast.Reconstruction == _lastMode && coast.Settings.Disabled == _disabled &&
            coast.World.View == _lastView && _debug == coast.World.DebugFeature;
    }

    private void Begin(Execution c)
    {
        _cmd = c.Slot.Command;
        _surfaceSerial = c.Serial;
        Draws = 0;
        _streamingMeshes = c.Frame.StreamStatus.Loading;
        GeneratedFrame = _pending = false;
        Barrier();
    }

    internal void PresentHistory(Execution c)
    {
        Begin(c);
        Bind();
        Composite(c.Target);
    }

    internal void StreamScene(Execution c)
    {
        Begin(c);
        var frame = c.Frame;
        var coast = frame.Coast!;
        MeshActive = _terrain && _mesh != null && coast.World.MeshShading && coast.On(RenderFeature.MeshShader);
        RateActive = _terrain && _vrs && coast.World.VariableRate && coast.On(RenderFeature.VRS);
        _cut = CameraCut(frame);
        _lastLens = coast.Lens?.Id;
        _meshRevision = frame.StreamRevision;
        _lastPose = frame.Camera.World;
        _lastProjection = frame.Camera.Projection;
        if (_graph != c.Graph) Configure(c.Graph, c.WaitForSlots, c.Serial);
        ReserveMeshes(_graph.Features.GpuDriven ? frame.OpaqueCount : 0, c.WaitForSlots);
        if (!_initialized) Initialize();
        Stream(frame, coast, c.Stage);
        if (_meshCount > 0) UploadMeshes(c.Slot, frame, c.Stage);
    }

    internal void Acceleration(Execution c) => UpdateAcceleration(c.Frame, c.Stage, c.WaitForSlots, c.Serial);

    internal void VirtualTexture(Execution c)
    {
        var coast = c.Frame.Coast!;
        if (_terrain && _treeNoise != coast.On(RenderFeature.Noise) && coast.World.Foliage && coast.On(RenderFeature.Foliage) && coast.On(RenderFeature.Impostor))
        {
            Dispatch("impostor", 6, 12 * 8);
            _treeNoise = coast.On(RenderFeature.Noise);
            ComputeBarrier();
        }
        if (_world.BakeCount > 0) Dispatch("bake", (uint)_world.BakeCount, 1);
    }

    internal void Cull(bool detail)
    {
        if (!_graph.Features.GpuDriven) return;
        if (_meshCount > 0 && detail)
            TraceScene.Barrier(_vk, _cmd, Stage.VertexInputBit | Stage.DrawIndirectBit,
                Access.VertexAttributeReadBit | Access.IndirectCommandReadBit, Stage.ComputeShaderBit, Access.ShaderStorageWriteBit);
        uint meshes = (uint)_meshCount, start = (uint)(_meshStart / 4), stride = (uint)sizeof(InstanceData) / 4;
        uint meshGroups = (meshes + 63) / 64;
        uint groups = ((uint)_world.Items.Count + 63) / 64 + meshGroups;
        if (groups == 0) return;
        Push(detail ? 2u : _graph.Features.Occlusion ? 1u : 0u, meshes, start, stride);
        Dispatch("cull", groups, 1);
        // Ground patches share equal-depth edges. Order the two primary lists once,
        // alongside the mesh prefix scan, before either can feed the depth pass.
        bool terrain = !detail && _objectOffsets[7] != _objectOffsets[6];
        if (meshGroups <= 1 && !terrain) return;
        ComputeBarrier();
        Push(3, meshes, start, stride);
        Dispatch("cull", (meshGroups > 1 ? 1u : 0u) + (terrain ? 2u : 0u), 1);
        if (meshGroups <= 1) return;

        // Scatter visible mesh instances in input order across workgroups.
        ComputeBarrier();
        Push(4, meshes, start, stride);
        Dispatch("cull", meshGroups, 1);
    }

    internal void Shadows(Execution c) => Geometry(GeometryPass.Shadows, c.Slot, c.Frame, c.DrawObjects);
    internal void Moments() => Screen("variance", _targets[14].Extent);
    internal void Occluders(Execution c) => Geometry(GeometryPass.Occluders, c.Slot, c.Frame, c.DrawObjects);
    internal void GBuffer(Execution c) =>
        Geometry(_graph.Features.Occlusion ? GeometryPass.Detail : GeometryPass.All, c.Slot, c.Frame, c.DrawObjects);

    internal void Sky(Execution c)
    {
        var coast = c.Frame.Coast!;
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
    }

    internal void RayQueries() => Screen("rays", _size);
    internal void Lighting() => Screen("lighting", _size);

    // Binding 22 holds ray visibility, then per-pixel irradiance, then fog after the bilateral reader.
    internal void Indirect() => Screen("indirect", _size);
    internal void ScreenSpace(Execution c)
    {
        var coast = c.Frame.Coast!;
        // Reuse the not-yet-written surface target (16) and the last-use incident light (22).
        // No persistent history or additional full-resolution targets are needed.
        if (_graph.Features is { Rays: true, Indirect: true } && coast.Lighting.DenoiseIndirect &&
            (coast.RayGI || coast.Occlusion == AmbientOcclusion.RayTraced) &&
            (coast.FilmView || coast.World.View is CoastView.Occlusion or CoastView.Indirect or CoastView.Reflections ||
             coast.World.DebugFeature is RenderFeature.GI or RenderFeature.RTAO or RenderFeature.SSGI or RenderFeature.SSR))
        {
            Push(0);
            Screen("denoise", _size);
            ComputeBarrier();
            Push(1);
            Screen("denoise", _size);
            ComputeBarrier();
        }
        else Push(0);
        // Pass one leaves cmd.x set so the composer can skip its narrower bilateral filter.
        Screen("screen", _size);
    }

    internal void Spectrum()
    {
        Push(0);
        Dispatch("fft", WaveSide, 1);
        ComputeBarrier();
        Push(1);
        _vk.CmdDispatch(_cmd, WaveSide, 1, 1);
    }

    internal void Ocean(Execution c)
    {
        var coast = c.Frame.Coast!;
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
    }

    internal void CloudLattice()
    {
        if (_latticeReady) return;
        Dispatch("lattice", 16, 32);
        _latticeReady = true;
    }

    internal void Atmosphere() => Screen("atmosphere", _size);

    internal void Transparent(Execution c)
    {
        if (c.Frame.TransparentBatches.Count != 0) Transparency(c.Slot, c.Frame, c.DrawObjects);
    }

    internal void SimulateFluid()
    {
        if (_simulateSmoke) Fluid();
    }

    internal void Emit()
    {
        var bins = _buffers[3];
        _vk.CmdFillBuffer(_cmd, bins.Buffer, bins.Offset + ParticleBinsStart, _objectStart - ParticleBinsStart, 0);
        Barrier();
        uint jobs = _gpuParticles + _cpuSegments;
        if (jobs == 0) return;
        Push(_gpuParticles);
        Dispatch("emit", (jobs + 63) / 64, 1);
    }

    internal void Particles() => Screen("particles", _size);
    internal void Exposure() => Dispatch("exposure", 1, 1);

    internal void Temporal(Execution c)
    {
        var coast = c.Frame.Coast!;
        Resolve(coast);
        GeneratedFrame = coast.Interpolate && !_reset;
        if (GeneratedFrame)
        {
            _pending = true;
            GeneratedCount++;
        }
    }

    internal void Bloom()
    {
        _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Compute, Program("bloom"));
        for (uint passIndex = 0; passIndex < 7; passIndex++)
        {
            uint level = passIndex <= 3 ? passIndex : 6 - passIndex;
            uint factor = 4u << (int)level;
            Push(passIndex, level);
            uint tile = factor * 8;
            _vk.CmdDispatch(_cmd, (_display.Width + tile - 1) / tile, (_display.Height + tile - 1) / tile, 1);
            if (passIndex != 6) ComputeBarrier();
        }
    }

    internal void Present(Execution c)
    {
        Composite(c.Target);
        var coast = c.Frame.Coast!;
        var features = _graph.Features;
        var active = coast.ActiveReconstruction(DlssActive);
        Status = new(coast.Requested, active, coast.Interpolate, _rays != null, features.GpuDriven,
            features.Deferred, MeshActive, RateActive, _debug, _disabled, coast.SelectShadow(features.Rays), coast.SelectOcclusion(features.Rays));
        CopyCounters(c.Slot);
        _initialized = true;
        _frame++;
    }
}
