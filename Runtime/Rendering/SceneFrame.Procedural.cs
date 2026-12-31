using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using Toy3D.Shaders;

namespace Toy3D.Rendering;

public sealed partial class SceneFrame
{
    /// <summary>Single forward quad for a procedural view. The caller owns the shader and data texture through submission.</summary>
    public void BuildProcedural(CameraView camera, ShaderVariant shader, TextureData texture, InstanceData parameters)
    {
        BeginBuild();
        TrimViews(0);
        Coast = null;
        Trace = null;
        Camera = camera;
        ClearColor = new(0, 0, 0, 1);
        Scene = new(camera.ViewProjection, Vector4.UnitY, Vector4.One);
        var mesh = Primitives.Get(Primitive.Quad);
        var sampler = new Sampling(WrapMode.Clamp, WrapMode.Clamp, true, true, true, true);
        _keys.Add(new(shader, texture, sampler, mesh, 0));
        _visible.Add(new(0, Guid.Empty, parameters, mesh.Bounds[0], null, default));
        _instances.Add(parameters);
        _batches.Add(new(shader, texture, sampler, mesh, 0, 0, 1));
        Triangles = 2;
        _models.Trim(_generation);
        _textures.Trim(_generation);
        _shaders.Trim(_generation);
        if (StreamStatus != default) { _stream.Reset(); StreamStatus = default; }
    }
}
