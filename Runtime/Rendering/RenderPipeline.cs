using System.Numerics;
using Toy3D.Scenes;

#if DEBUG
[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Toy3D.Rendering.RenderPipeline))]
#endif

namespace Toy3D.Rendering;

/// <summary>Share an asset across views. Each SceneFrame owns and disposes a separate pipeline instance.</summary>
public abstract class RenderPipelineAsset
{
    public abstract RenderPipeline CreatePipeline();
}

public enum RenderPath { Forward, Realtime, PathTracing }

/// <summary>Local camera overrides applied before visibility, streaming, shader selection and history tests.</summary>
public struct CameraPipelineSettings
{
    public RenderPath Path { get; set; }
    public Vector4 Background { get; set; }
    private CoastFrame? _scene;
    private ShadowFilter? _shadows;
    private AmbientOcclusion? _occlusion;
    private Reconstruction? _reconstruction;
    private bool? _gi, _interpolate;
    private float? _scale;
    private UInt128 _enable, _disable;
    public ShadowFilter Shadows
    {
        readonly get => _shadows ?? _scene?.Lighting.Shadows ?? ShadowFilter.PCSS;
        set => _shadows = value;
    }
    public AmbientOcclusion Occlusion
    {
        readonly get => _occlusion ?? _scene?.Lighting.Occlusion ?? AmbientOcclusion.GTAO;
        set => _occlusion = value;
    }
    public Reconstruction Reconstruction
    {
        readonly get => _reconstruction ?? _scene?.Film.Reconstruction ?? Reconstruction.Native;
        set => _reconstruction = value;
    }
    public bool RayGI
    {
        readonly get => _gi ?? _scene?.Lighting.RayGI ?? false;
        set => _gi = value;
    }
    public bool FrameGeneration
    {
        readonly get => _interpolate ?? _scene?.Film.FrameGeneration ?? false;
        set => _interpolate = value;
    }
    public float ResolutionScale
    {
        readonly get => _scale ?? _scene?.Film.Scale ?? 1;
        set => _scale = value;
    }
    public readonly UInt128 Disabled => ((_scene?.World.DisabledMask ?? 0) & ~_enable) | _disable;

    internal CameraPipelineSettings(CoastFrame? coast, bool trace, Vector4 background)
    {
        _scene = coast;
        Path = coast != null ? RenderPath.Realtime : trace ? RenderPath.PathTracing : RenderPath.Forward;
        Background = background;
    }

    public readonly bool IsEnabled(RenderFeature feature) => (Disabled & Bit(feature)) == 0;

    public void SetFeature(RenderFeature feature, bool enabled)
    {
        var bit = Bit(feature);
        _enable = enabled ? _enable | bit : _enable & ~bit;
        _disable = enabled ? _disable & ~bit : _disable | bit;
    }

    private static UInt128 Bit(RenderFeature feature)
    {
        if (feature is <= RenderFeature.None or > RenderFeature.OIT)
            throw new ArgumentOutOfRangeException(nameof(feature));
        return UInt128.One << ((int)feature - 1);
    }

    internal void BindDefaults(CoastFrame scene) => _scene = scene;

    internal readonly void Validate()
    {
        if (!Enum.IsDefined(Path) || !Enum.IsDefined(Shadows) || !Enum.IsDefined(Occlusion) ||
            !Enum.IsDefined(Reconstruction) || !float.IsFinite(ResolutionScale) || !float.IsFinite(Background.LengthSquared()))
            throw new InvalidOperationException("Invalid camera pipeline settings.");
    }
}

/// <summary>Configure per frame. Record on a camera layout change. Invalidate after changing a pass or captured value.</summary>
public class RenderPipeline : IDisposable
{
    private uint _revision;
#if DEBUG
    private static uint _generation;
    public static void ClearCache(Type[]? updatedTypes) => Interlocked.Increment(ref _generation);
    internal ulong Revision => ((ulong)Volatile.Read(ref _generation) << 32) | _revision;
#else
    internal ulong Revision => _revision;
#endif
    public void Invalidate() => _revision++;
    public virtual void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings) { }
    public virtual GraphTexture RecordRenderGraph(CameraGraph graph) => graph.DrawScene();
    public virtual void Dispose() { }
}
