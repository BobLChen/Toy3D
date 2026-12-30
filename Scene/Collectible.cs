using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>One-shot trigger picked up by characters on matching layers. Inactive items stay collected across saves.</summary>
[EngineType("Collectible")]
public sealed class Collectible : ScriptComponent
{
    [EngineProperty] public int PlayerLayers { get; set; } = -1;
    public event Action<GameObject>? Collected;
    internal GameObject? Collector { get; private set; }
    private Collider? _sensor;

    public override void Start()
    {
        if (Node.Get<Collider>() is not { IsTrigger: true } sensor) return;
        Collector = null;
        _sensor = sensor;
        sensor.Entered += Enter;
    }

    private void Enter(Collision collision)
    {
        if (!IsAlive || !Enabled || !Node.ActiveInHierarchy || (PlayerLayers & 1 << collision.Other.Layer) == 0 ||
            collision.Other.Node.Get<CharacterMotor>() is not { Enabled: true }) return;
        Node.Active = false;
        Collector = collision.Other.Node;
        Feedback(Collector);
        Collected?.Invoke(Collector);
    }

    internal static void Feedback(GameObject player)
    {
        if (player.Get<ParticleEmitter>() is { Enabled: true } emitter) emitter.Emit(32);
        if (player.Get<AudioSource>() is { Enabled: true } source && source.Sound != Guid.Empty &&
            player.Scene.Assets != null && player.Scene.Audio.OutputEnabled) source.Play();
    }

    public override void Stop()
    {
        if (_sensor != null) _sensor.Entered -= Enter;
        _sensor = null;
    }
}
