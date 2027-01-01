using Toy3D.Core;

namespace Toy3D.Scenes;

/// <summary>Changes made by scripts are picked up at the next update boundary.</summary>
public sealed class SceneSimulation(SceneWorld world, Toy3D.Assets.AssetManager? assets = null,
    Multiplayer? network = null) : IEngineModule
{
    private readonly List<ScriptComponent> _active = [];
    private readonly List<ScriptComponent> _scripts = [];
    private long _scriptRevision = -1, _activationRevision = -1;
    private bool _client;
    private readonly HashSet<ScriptComponent> _started = new(ReferenceEqualityComparer.Instance);

    private readonly NavigationCrowd _crowd = new();
    private bool _startedPhysics;

    public void Start(EngineHost engine)
    {
        world.Physics.Start(engine, world.Settings.Gravity, assets);
        _startedPhysics = true;
        world.SimulationTime = 0;
        world.Assets = assets;
        network?.Start(world);
        world.Audio.Start(world, engine);
        Synchronize();
    }

    public void FixedUpdate(in FrameTime time)
    {
        world.Input.BeginFixed();
        network?.BeforeStep();
        if (network is { Server: false })
        {
            network.Synchronize(time.FixedDeltaSeconds);
            world.Input.Finish();
            return;
        }
        Synchronize(time.FixedDeltaSeconds);
        // Expire squad information before any observer can publish a new fact this step.
        foreach (var script in _active)
            if (script is Blackboard board && Enabled(board)) board.BeginStep(time.FixedDeltaSeconds);
        foreach (var script in _active)
            if (Enabled(script)) script.FixedUpdate(time);
        _crowd.Resolve(_active);
        foreach (var script in _active)
            if (script is CharacterMotor motor && Enabled(motor)) motor.Move((float)time.FixedDeltaSeconds);
        world.Physics.Step(time.FixedDeltaSeconds, world.Settings.Gravity);
        network?.Synchronize(time.FixedDeltaSeconds);
        world.Input.Finish();
    }

    public void Update(in FrameTime time)
    {
        Synchronize();
        world.SimulationTime += time.DeltaSeconds;
        world.Streaming.Update(world);
        RestorePose();
        foreach (var script in _active)
            if (Enabled(script)) script.Update(time);
        bool hasBodies = false;
        foreach (var script in _active)
        {
            if (script is Timeline director && Enabled(director)) director.Advance(time);
            if (script is FullBodyIK) hasBodies = true;
        }
        if (hasBodies)
        {
            // Resolve ownership once after animation and timeline edits. Solve in script
            // order so a goal targeting another rig sees the same pose as before.
            foreach (var script in _active)
                if (script is IKGoal { Target: { IsAlive: true, ActiveInHierarchy: true } } point &&
                    Enabled(point) && point.Root() is { Weight: not 0 } owner && Enabled(owner) && _started.Contains(owner))
                    owner.AddGoal(point);
            foreach (var script in _active)
                if (script is FullBodyIK rig && Enabled(rig)) rig.Solve();
        }
        foreach (var script in _active)
            if (script is TwoBoneIK constraint && Enabled(constraint)) constraint.Solve();
        foreach (var script in _active)
            if (script is AnimationPlayer player && Enabled(player)) player.ApplySkin();
        foreach (var script in _active)
            if (Enabled(script)) script.LateUpdate(time);
        world.Audio.Pump(time.DeltaSeconds);
        world.Input.Finish();
    }

    private void RestorePose()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
            if (_active[i] is TwoBoneIK limb) limb.Restore();
        for (int i = _active.Count - 1; i >= 0; i--)
            if (_active[i] is FullBodyIK rig) rig.Restore();
    }

    private bool Enabled(ScriptComponent script) =>
        (network is not { Server: false } || script is PresentationScript or AudioSource or AudioListener or AnimationPlayer or TwoBoneIK or Spin or ParticleEmitter) &&
        script.IsAlive && script.Enabled && script.Node.ActiveInHierarchy;

    private void Synchronize(double fixedDelta = 0)
    {
        long activation = world.ActivationRevision, membership = world.ScriptRevision;
        bool client = network is { Server: false };
        if (_activationRevision == activation && _scriptRevision == membership && _client == client)
        {
            // Moving navigation surfaces still need their fixed-step refresh.
            world.Navigation.Sync(_active, fixedDelta);
            return;
        }

        StopInactive();
        // Stop callbacks may have changed membership. Freeze the ordered candidate
        // list before Start so any further edits are seen at the next boundary.
        if (_scriptRevision != world.ScriptRevision)
        {
            _scripts.Clear();
            for (int i = 0; i < world.Nodes.Count; i++)
            {
                var components = world.Nodes[i].Components;
                for (int j = 0; j < components.Count; j++)
                    if (components[j] is ScriptComponent script) _scripts.Add(script);
            }
            _scriptRevision = world.ScriptRevision;
        }
        int firstNew = _active.Count;
        foreach (var script in _scripts)
        {
            if (_started.Contains(script) || !Enabled(script)) continue;
            _started.Add(script);
            _active.Add(script);
            script.Start();
        }
        world.Navigation.Sync(_active, fixedDelta);
        for (int i = firstNew; i < _active.Count; i++)
            if (_active[i] is Timeline director && Enabled(director)) director.SourcesReady();
        // A Stop callback can remove a script already visited by the reverse
        // pass. Recheck activation next time even if discovery saw the removal.
        _activationRevision = world.ScriptRevision == membership ? activation : -1;
        _client = client;
    }

    private void StopInactive()
    {
        bool restored = false;
        int first = _active.Count;
        try
        {
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var script = _active[i];
                if (Enabled(script)) continue;
                // A later limb pass may still be holding a disabled body's output as its saved pose.
                if (!restored && script is TwoBoneIK or FullBodyIK)
                {
                    RestorePose();
                    restored = true;
                }
                first = i;
                _started.Remove(script);
                script.Stop();
            }
        }
        finally
        {
            // Stop may disable another script or throw. Keep callback order, then
            // compact once so shutdown never visits a script that already stopped.
            if (_active.Count - _started.Count == 1) _active.RemoveAt(first);
            else if (first < _active.Count)
            {
                int write = first;
                for (int read = first + 1; read < _active.Count && write < _started.Count; read++)
                {
                    var script = _active[read];
                    if (_started.Contains(script)) _active[write++] = script;
                }
                _active.RemoveRange(write, _active.Count - write);
            }
        }
    }

    public void Stop()
    {
        RestorePose();
        List<Exception>? failures = null;
        for (int i = _active.Count - 1; i >= 0; i--)
            try { _active[i].Stop(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        world.Streaming.Stop();
        world.ClearEntities();
        _crowd.Clear();
        _active.Clear();
        world.Navigation.Sync(_active);
        _started.Clear();
        _scripts.Clear();
        _scriptRevision = _activationRevision = -1;
        if (_startedPhysics)
        {
            if (network != null && world.Network == network)
                try { network.Stop(); }
                catch (Exception error) { (failures ??= []).Add(error); }
            world.Audio.Stop();
            world.Input.Reset();
            world.Assets = null;
            world.Physics.Stop();
        }
        _startedPhysics = false;
        if (failures != null) throw new AggregateException(failures);
    }
}
