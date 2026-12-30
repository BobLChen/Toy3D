using System.Numerics;
using Toy3D.Core.Reflection;
using Plan = Toy3D.Scenes.Behavior<Toy3D.Scenes.NavigationAgent>;

namespace Toy3D.Scenes;

public enum AgentTask
{
    Selector, Sequence, WhileVisible, WhileRemembered, Visible, HasMemory, WithinRange, Wait,
    Chase, Search, Patrol, MoveHome, MoveToDestination, Flee, Idle,
}

/// <summary>Preorder display order also determines execution priority. Depth zero is the root.</summary>
public readonly record struct BehaviorStep(AgentTask Task, int Depth, double Value = 0)
{
    public bool Branch => Task is AgentTask.Selector or AgentTask.Sequence or AgentTask.WhileVisible or AgentTask.WhileRemembered;
    public bool Parameter => Task is AgentTask.Wait or AgentTask.WithinRange or AgentTask.Flee;

    public static BehaviorStep[] Default() =>
        [new(AgentTask.Selector, 0), new(AgentTask.Chase, 1), new(AgentTask.Search, 1), new(AgentTask.Patrol, 1)];
}

public sealed partial class NavigationAgent
{
    public const int MaxSteps = 128, MaxDepth = 8;
    [EngineProperty(Hidden = true)] private AgentTask[] Tasks { get; set; } = [];
    [EngineProperty(Hidden = true)] private int[] Depths { get; set; } = [];
    [EngineProperty(Hidden = true)] private double[] Arguments { get; set; } = [];
    private BehaviorStatus?[] _trace = [];
    public ReadOnlySpan<BehaviorStatus?> Trace => _trace;
    public int StepCount => Tasks.Length;
    public BehaviorStep[] GetTree() => Enumerable.Range(0, StepCount)
        .Select(i => new BehaviorStep(Tasks[i], Depths[i], Arguments[i])).ToArray();

    /// <summary>Replace the whole plan atomically. Empty restores the built-in navigation policy.</summary>
    public void SetTree(params ReadOnlySpan<BehaviorStep> steps)
    {
        ValidateSteps(steps);
        var nodes = steps.ToArray();
        Tasks = nodes.Select(s => s.Task).ToArray();
        Depths = nodes.Select(s => s.Depth).ToArray();
        Arguments = nodes.Select(s => s.Value).ToArray();
        CompilePlan();
    }

    internal void ValidateTree()
    {
        if (Tasks.Length > MaxSteps || Tasks.Length != Depths.Length || Tasks.Length != Arguments.Length)
            throw new InvalidDataException("Mismatched behavior tree arrays.");
        if (StepCount != 0) ValidateSteps(GetTree());
    }

    private static void ValidateSteps(ReadOnlySpan<BehaviorStep> nodes)
    {
        if (nodes.Length == 0) return;
        if (nodes.Length > MaxSteps || nodes[0].Depth != 0 || !nodes[0].Branch)
            throw new InvalidDataException("Expected a behavior tree with one root branch and up to 128 steps.");
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            bool child = i + 1 < nodes.Length && nodes[i + 1].Depth > node.Depth;
            if (!Enum.IsDefined(node.Task) || node.Depth is < 0 or > MaxDepth ||
                i != 0 && (node.Depth == 0 || node.Depth > nodes[i - 1].Depth + 1) ||
                node.Branch != child || !(node.Value is >= 0 and <= 86400) ||
                node.Task == AgentTask.Flee && node.Value == 0)
                throw new InvalidDataException($"Invalid behavior step {i + 1}. Branches require children, leaves cannot own children.");
        }
    }

    private void CompilePlan()
    {
        int next = 0;
        Planner = StepCount == 0 ? DefaultPlan() : Build();
        _trace = new BehaviorStatus?[StepCount];

        Plan Build()
        {
            int index = next++;
            var op = Tasks[index];
            double value = Arguments[index];
            var children = new List<Plan>();
            while (next < Tasks.Length && Depths[next] > Depths[index]) children.Add(Build());
            Plan step = op switch
            {
                AgentTask.Selector => Plan.Selector([.. children]),
                AgentTask.Sequence => Plan.Sequence([.. children]),
                AgentTask.WhileVisible => Plan.While(static a => a.CanSeeTarget, Plan.Sequence([.. children])),
                AgentTask.WhileRemembered => Plan.While(static a => a._memory > 0, Plan.Sequence([.. children])),
                AgentTask.Visible => Plan.Check(static a => a.CanSeeTarget),
                AgentTask.HasMemory => Plan.Check(static a => a._memory > 0),
                AgentTask.WithinRange => Plan.Check(a => a.CanSeeTarget &&
                    Vector3.DistanceSquared(a.Node.World.Translation, a._lastSeen) <= value * value),
                AgentTask.Wait => Plan.Wait(value),
                AgentTask.MoveHome => Plan.Action(static (a, _) => a.MoveUntil(a._home)),
                AgentTask.MoveToDestination => Plan.Action(static (a, _) => a.MoveUntil(a.Destination)),
                AgentTask.Flee => Plan.Action((a, _) => a.Flee((float)value)),
                AgentTask.Idle => Plan.Action(static (_, _) => BehaviorStatus.Success),
                _ => StandardTask(op),
            };
            return new Observed(step, index);
        }
    }

    private sealed class Observed(Plan step, int index) : Plan
    {
        protected override BehaviorStatus Run(NavigationAgent agent, double seconds)
        {
            var result = step.Tick(agent, seconds);
            if (index < agent._trace.Length) agent._trace[index] = result;
            return result;
        }

        public override void Reset() => step.Reset();
    }

    private static Plan DefaultPlan() => Plan.Selector(StandardTask(AgentTask.Chase), StandardTask(AgentTask.Search),
        StandardTask(AgentTask.Patrol));

    private static Plan StandardTask(AgentTask op) => op switch
    {
        AgentTask.Chase => Plan.Action(static (agent, _) =>
        {
            if (!agent.CanSeeTarget) return BehaviorStatus.Failure;
            agent.Navigate(agent._lastSeen, AgentState.Chase);
            return BehaviorStatus.Success;
        }),
        AgentTask.Search => Plan.Action(static (agent, _) =>
        {
            if (agent._memory <= 0) return BehaviorStatus.Failure;
            agent.Navigate(agent._lastSeen, AgentState.Search);
            return BehaviorStatus.Success;
        }),
        AgentTask.Patrol => Plan.Action(static (agent, _) =>
        {
            agent.Navigate(agent._returning && agent.Patrol ? agent._home : agent.Destination);
            return BehaviorStatus.Success;
        }),
        _ => throw new InvalidDataException("Unknown navigation task."),
    };

    private BehaviorStatus MoveUntil(Vector3 point)
    {
        var offset = point - Node.World.Translation;
        if (new Vector2(offset.X, offset.Z).Length() <= StopDistance &&
            Math.Abs(offset.Y) <= Node.Get<CharacterMotor>()!.Height * 0.5f + _grid!.MaxStep)
            return BehaviorStatus.Success;
        Navigate(point);
        return BehaviorStatus.Running;
    }

    private BehaviorStatus Flee(float distance)
    {
        if (!CanSeeTarget && _memory <= 0) return BehaviorStatus.Failure;
        var offset = Node.World.Translation - _lastSeen;
        offset.Y = 0;
        var heading = offset.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(offset);
        Navigate(Node.World.Translation + heading * distance, AgentState.Flee);
        return BehaviorStatus.Success;
    }
}
