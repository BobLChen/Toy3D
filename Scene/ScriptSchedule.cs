using System.Runtime.CompilerServices;

#if DEBUG
[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Toy3D.Scenes.ScriptSchedule))]
#endif

namespace Toy3D.Scenes;

/// <summary>Subsets of the active list in start order. Eligibility is still checked at each callback.</summary>
internal sealed class ScriptSchedule
{
    private delegate void Tick(in Toy3D.Core.FrameTime time);
    private sealed record Callbacks(bool Fixed, bool Update, bool Late);
    private readonly ConditionalWeakTable<Type, Callbacks> _types = new();

    internal readonly List<ScriptComponent> Fixed = [], Updates = [], Late = [];
    internal readonly List<ScriptComponent> Navigation = [], Agents = [];
    internal readonly List<Blackboard> Boards = [];
    internal readonly List<CharacterMotor> Motors = [];
    internal readonly List<Timeline> Timelines = [];
    internal readonly List<IKGoal> Goals = [];
    internal readonly List<FullBodyIK> Rigs = [];
    internal readonly List<TwoBoneIK> Limbs = [];
    internal readonly List<AnimationPlayer> Players = [];

#if DEBUG
    private static int _revision;
    private int _version;
    public static void ClearCache(Type[]? updatedTypes) => Interlocked.Increment(ref _revision);

    internal void Refresh(List<ScriptComponent> active)
    {
        int revision = Volatile.Read(ref _revision);
        if (_version == revision) return;
        _types.Clear();
        Rebuild(active);
        _version = revision;
    }
#endif

    internal void Add(ScriptComponent script)
    {
        var type = script.GetType();
        if (!_types.TryGetValue(type, out var callbacks))
        {
            // Bind the base virtual slots, including inherited implementations. A hidden
            // method with the same name does not participate in virtual dispatch.
            static bool Implemented(Tick tick) => tick.Method.DeclaringType != typeof(ScriptComponent);
            callbacks = new(Implemented(script.FixedUpdate), Implemented(script.Update), Implemented(script.LateUpdate));
            _types.Add(type, callbacks);
        }
        if (callbacks.Fixed) Fixed.Add(script);
        if (callbacks.Update) Updates.Add(script);
        if (callbacks.Late) Late.Add(script);
        switch (script)
        {
            case NavigationGrid or NavigationLink: Navigation.Add(script); break;
            case NavigationAgent: Agents.Add(script); break;
            case Blackboard board: Boards.Add(board); break;
            case CharacterMotor motor: Motors.Add(motor); break;
            case Timeline director: Timelines.Add(director); break;
            case IKGoal point: Goals.Add(point); break;
            case FullBodyIK rig: Rigs.Add(rig); break;
            case TwoBoneIK limb: Limbs.Add(limb); break;
            case AnimationPlayer player: Players.Add(player); break;
        }
    }

    internal void Rebuild(List<ScriptComponent> active)
    {
        Fixed.Clear();
        Updates.Clear();
        Late.Clear();
        Navigation.Clear();
        Agents.Clear();
        Boards.Clear();
        Motors.Clear();
        Timelines.Clear();
        Goals.Clear();
        Rigs.Clear();
        Limbs.Clear();
        Players.Clear();
        foreach (var script in active) Add(script);
    }
}
