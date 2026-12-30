using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum SplitLayout { Single, SideBySide, Stacked }

/// <summary>Attach to the main camera. Local views share one simulation, audio listener and input map.</summary>
[EngineType("SplitScreen")]
public sealed class SplitScreen : PresentationScript
{
    public const float DefaultDistance = 12;
    [EngineProperty] public SplitLayout Layout { get; set; } = SplitLayout.SideBySide;
    [EngineProperty] public bool FollowPlayers { get; set; } = true;
    [EngineProperty(Minimum = 0.1, Maximum = 10000)] public float Distance { get; set; } = DefaultDistance;
    [EngineProperty(Minimum = -100, Maximum = 100)] public float TargetHeight { get; set; }
    [EngineProperty] public GameObject? Camera2 { get; set; }
    [EngineProperty] public GameObject? Camera3 { get; set; }
    [EngineProperty] public GameObject? Camera4 { get; set; }
}
