using System.Numerics;
using RuntimeProfiling;
using Toy3D.Assets;
using Toy3D.Scenes;
using Toy3D.Shaders;
using VulkanMemory;

namespace Toy3D.Rendering;

/// <summary>Render a material on a unit sphere or UV quad using the PC forward pipeline, in linear RGBA.</summary>
public sealed class MaterialPreview : IDisposable
{
    private readonly AssetManager _assets = new();
    private readonly SceneWorld _world = new();
    private readonly SceneFrame _frame;
    private readonly SceneRenderer _renderer;
    private readonly FloatRenderTarget _target;
    private readonly MeshFilter _filter;
    private bool _disposed;

    public MaterialPreview(int size)
    {
        if (size is < 16 or > 2048) throw new ArgumentOutOfRangeException(nameof(size));
        try
        {
            var camera = _world.Settings.MainCamera = _world.Add<Camera>(_world.Create("Preview"));
            camera.Orthographic = true;
            camera.Height = 1.12f;
            camera.Node.Transform.Position = new(0, 0, 4);
            _world.Settings.Background = new(0.008f, 0.009f, 0.015f, 1);
            _filter = _world.CreateMesh(Primitive.Sphere, _world.CreateMaterial("Surface")).Get<MeshFilter>()!;
            _frame = new SceneFrame(_assets);
            _renderer = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
            _target = new FloatRenderTarget(_renderer, size, size);
        }
        catch { Dispose(); throw; }
    }

    public ReadOnlySpan<Vector4> Render(ShaderVariant shader, float seconds, bool sphere = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        _filter.Shape = sphere ? Primitive.Sphere : Primitive.Quad;
        _frame.BuildPreview(_world, shader, seconds);
        return _target.DrawScene(_frame);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _target?.Dispose();
        _renderer?.Dispose();
        _frame?.Dispose();
        _world.Dispose();
        _assets.Dispose();
    }
}
