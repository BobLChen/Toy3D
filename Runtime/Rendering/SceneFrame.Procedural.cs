using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using Toy3D.Shaders;

namespace Toy3D.Rendering;

/// <summary>Generated surface. The owner keeps meshes and textures alive through submission.
/// Opt into SolidMeshShadow only when submitting every part with the same transform and
/// fully opaque alpha. Part zero then casts one shadow for the complete mesh.</summary>
public readonly record struct ProceduralSurface(MeshData Mesh, int Part, InstanceData Instance, TextureData Albedo,
    Sampling Sampling, bool HiddenByPvs = false, bool SolidMeshShadow = false);

public sealed partial class SceneFrame
{
    /// <summary>Feed generated geometry into the same deferred, shadow and ray queues as scene objects.</summary>
    public void BuildProcedural(SceneWorld world, CameraView camera, ReadOnlySpan<ProceduralSurface> surfaces)
        => BuildScene(world, MathF.Abs(camera.Projection.M22 / camera.Projection.M11), camera, surfaces);

    private void AddSurfaces(ReadOnlySpan<ProceduralSurface> surfaces)
    {
        if (Coast == null) throw new InvalidOperationException("Generated surfaces require the realtime pipeline.");
        var shader = _shaders.Get((Guid.Empty, ""), _generation, assets, static (a, _) => a.BuiltInShader("mesh"));
        _programs.TryAdd(shader, _programs.Count);
        bool cull = Coast.On(RenderFeature.FrustumCulling), pvs = Coast.World.UsePvs && Coast.On(RenderFeature.PVS);
        foreach (ref readonly var surface in surfaces)
        {
            var (mesh, part, data, texture, sampler, hidden, solid) = surface;
            if (mesh == null || texture == null || (uint)part >= (uint)mesh.Parts.Length)
                throw new ArgumentException("Expected a valid mesh part and albedo texture.", nameof(surfaces));
            var bounds = mesh.Bounds[part].Transform(data.Model);
            hidden &= pvs;
            bool visible = !hidden && (!cull || _relativeFrustum.Intersects(new(bounds.Min - _eye, bounds.Max - _eye)));
            if (!visible) Culled++;
            // PVS restricts the primary camera only. Unseen geometry still casts shadows and bounces light.
            if (Coast.Rays)
                TraceObjects.Add(new(mesh, part, data, data.Surface.Y > 0.5f ? SurfaceModel.Metal : SurfaceModel.Diffuse,
                    data.Surface.X, 1.5f, data.Emission, texture, sampler, null, 0, null, null));
            if (!solid && !visible && !InShadowRange(bounds)) continue;
            var key = new Key(shader, texture, sampler, mesh, part, solid);
            if (!_groups.TryGetValue(key, out int group))
            {
                _groups.Add(key, group = _keys.Count);
                _keys.Add(key);
                _images.TryAdd(texture, _images.Count);
            }
            Enqueue(group, Guid.Empty, in data, bounds, null, default, visible, false, hidden);
            if (visible) Triangles += mesh.Parts[part].IndexCount / 3;
        }
    }

    /// <summary>Single forward quad for a procedural view. The caller owns the shader and data texture through submission.</summary>
    public void BuildProcedural(CameraView camera, ShaderVariant shader, TextureData texture, InstanceData parameters)
    {
        ArgumentNullException.ThrowIfNull(shader);
        ArgumentNullException.ThrowIfNull(texture);
        BeginBuild();
        try
        {
            TrimViews(0);
            // Even a world with no streamed meshes is referenced by the streaming camera.
            if (Coast != null || StreamStatus != default) { _stream.Reset(); StreamStatus = default; }
        }
        catch (Exception failure)
        {
            Discard(failure);
            throw;
        }
        Coast = null;
        Trace = null;
        Camera = camera;
        ClearColor = new(0, 0, 0, 1);
        Scene = new(camera.ViewProjection, Vector4.UnitY, Vector4.One);
        var mesh = Primitives.Get(Primitive.Quad);
        var sampler = new Sampling(WrapMode.Clamp, WrapMode.Clamp, true, true, true, true);
        _keys.Add(new(shader, texture, sampler, mesh, 0));
        Enqueue(0, Guid.Empty, in parameters, mesh.Bounds[0], null, default, true, false);
        _batches.Add(new(shader, texture, sampler, mesh, 0, 0, 1));
        Triangles = 2;
        ClearPickIndices();
        _models.Trim(_generation);
        _textures.Trim(_generation);
        _shaders.Trim(_generation);
    }
}
