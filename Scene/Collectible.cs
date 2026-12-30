using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>One-shot trigger picked up by characters on matching layers. Inactive items stay collected across saves.</summary>
[EngineType("Collectible")]
public sealed class Collectible : ScriptComponent
{
    [EngineProperty] public int PlayerLayers { get; set; } = -1;
    public event Action<GameObject>? Collected;
    private Collider? _sensor;

    public override void Start()
    {
        if (Node.Get<Collider>() is not { IsTrigger: true } sensor) return;
        _sensor = sensor;
        sensor.Entered += Enter;
    }

    private void Enter(Collision collision)
    {
        if (!IsAlive || !Enabled || !Node.ActiveInHierarchy || (PlayerLayers & 1 << collision.Other.Layer) == 0 ||
            collision.Other.Node.Get<CharacterMotor>() is not { Enabled: true }) return;
        Node.Active = false;
        var player = collision.Other.Node;
        if (player.Get<AudioSource>() is { Enabled: true } source && source.Sound != Guid.Empty &&
            Node.Scene.Assets != null && Node.Scene.Audio.OutputEnabled) source.Play();
        Collected?.Invoke(player);
    }

    public override void Stop()
    {
        if (_sensor != null) _sensor.Entered -= Enter;
        _sensor = null;
    }
}
