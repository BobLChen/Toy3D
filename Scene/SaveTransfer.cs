using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Fields to transfer by stable object ID when importing a compatible earlier save.</summary>
[EngineType("SaveTransfer")]
public sealed class SaveTransfer : Component
{
    [EngineProperty] public bool ActiveState { get; set; } = true;
    [EngineProperty] public bool LocalPose { get; set; }
    [EngineProperty] public bool BodyVelocity { get; set; }

    internal void Restore(GameObject source)
    {
        if (!ActiveState && !LocalPose && !BodyVelocity) throw new InvalidDataException("No save fields selected.");
        if (ActiveState) Node.Active = source.Active;
        if (LocalPose)
        {
            if (source.Parent?.Id != Node.Parent?.Id)
                throw new InvalidDataException("Cannot transfer a pose between different parent spaces.");
            Node.Transform.Local = source.Transform.Local;
        }
        if (BodyVelocity)
        {
            if (source.Get<RigidBody>() is not { } before || Node.Get<RigidBody>() is not { } after)
                throw new InvalidDataException("Velocity transfer requires both rigid bodies.");
            after.LinearVelocity = before.LinearVelocity;
            after.AngularVelocity = before.AngularVelocity;
        }
    }
}
