using System.Numerics;
using Toy3D.Core.Entities;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Local pose and material multiplier of one instance of a mesh prototype.</summary>
public struct EntityVisual(Guid prototype, Transform3 pose, Vector4 tint)
{
    public Guid Prototype = prototype;
    public Transform3 Current = pose, Previous = pose;
    public Vector4 Tint = tint;

    public void Move(Transform3 next)
    {
        Previous = Current;
        Current = next;
    }
}

[EngineType("EntityRenderer")]
public sealed class EntityRenderer : PresentationScript
{
    public bool Running { get; private set; }

    public override void Start()
    {
        if (Node.Get<MeshFilter>() == null || Node.Get<MeshRenderer>() == null || Node.Get<ParticleEmitter>() != null)
            throw new InvalidDataException("Use a mesh filter and renderer without a particle emitter on an entity prototype.");
        Running = true;
    }

    public EntityId Spawn(Transform3 pose, Vector4 tint)
    {
        pose.Validate();
        if (!float.IsFinite(tint.LengthSquared())) throw new ArgumentException("Expected a finite tint.");
        var store = Node.Scene.Entities;
        var id = store.Create(store.Query.With<EntityVisual>());
        store.Set(id, new EntityVisual(Node.Id, pose, tint));
        return id;
    }

    private readonly record struct Remove(Guid Prototype) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var visuals = chunk.Values<EntityVisual>();
            for (int i = 0; i < visuals.Length; i++)
                if (visuals[i].Prototype == Prototype) chunk.Destroy(i);
        }
    }

    public override void Stop()
    {
        var scene = Node.Scene;
        if (Running && scene.EntityCount != 0)
            scene.Entities.Run(scene.Entities.Query.With<EntityVisual>(), new Remove(Node.Id));
        Running = false;
    }
}
