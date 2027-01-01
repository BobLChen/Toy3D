using Toy3D.Core;

namespace Toy3D.Scenes;

/// <summary>Changes made by scripts are picked up at the next update boundary.</summary>
public sealed class SceneSimulation(SceneWorld world, Toy3D.Assets.AssetManager? assets = null,
    Multiplayer? network = null) : IEngineModule, IEngineAccess
{
    private readonly List<ScriptComponent> _active = [];
    private readonly ScriptSchedule _schedule = new();
    private readonly List<ScriptComponent> _scripts = [];
    private long _scriptRevision = -1, _activationRevision = -1;
    private bool _client;
    private readonly HashSet<ScriptComponent> _started = new(ReferenceEqualityComparer.Instance);

    private readonly NavigationCrowd _crowd = new();
    private bool _startedPhysics;

    void IEngineModule.ValidateStart(EngineHost engine) => world.RequireIdle();
    void IEngineAccess.CheckAccess() => world.CheckAccess();

    public void Start(EngineHost engine)
    {
        world.ThrowIfDisposed();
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
        foreach (var board in _schedule.Boards)
            if (Enabled(board)) board.BeginStep(time.FixedDeltaSeconds);
        foreach (var script in _schedule.Fixed)
            if (Enabled(script)) script.FixedUpdate(time);
        _crowd.Resolve(_schedule.Agents);
        foreach (var motor in _schedule.Motors)
            if (Enabled(motor)) motor.Move((float)time.FixedDeltaSeconds);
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
        foreach (var script in _schedule.Updates)
            if (Enabled(script)) script.Update(time);
        foreach (var director in _schedule.Timelines)
            if (Enabled(director)) director.Advance(time);
        if (_schedule.Rigs.Count != 0)
        {
            // Resolve ownership once after animation and timeline edits. Solve in script
            // order so a goal targeting another rig sees the same pose as before.
            foreach (var point in _schedule.Goals)
                if (point.Target is { IsAlive: true, ActiveInHierarchy: true } &&
                    Enabled(point) && point.Root() is { Weight: not 0 } owner && Enabled(owner) && _started.Contains(owner))
                    owner.AddGoal(point);
            foreach (var rig in _schedule.Rigs)
                if (Enabled(rig)) rig.Solve();
        }
        foreach (var constraint in _schedule.Limbs)
            if (Enabled(constraint)) constraint.Solve();
        foreach (var player in _schedule.Players)
            if (Enabled(player)) player.ApplySkin();
        foreach (var script in _schedule.Late)
            if (Enabled(script)) script.LateUpdate(time);
        world.Audio.Pump(time.DeltaSeconds);
        world.Input.Finish();
    }

    private void RestorePose()
    {
        for (int i = _schedule.Limbs.Count - 1; i >= 0; i--) _schedule.Limbs[i].Restore();
        for (int i = _schedule.Rigs.Count - 1; i >= 0; i--) _schedule.Rigs[i].Restore();
    }

    private bool Enabled(ScriptComponent script) =>
        (network is not { Server: false } || script is PresentationScript or AudioSource or AudioListener or AnimationPlayer or TwoBoneIK or Spin or ParticleEmitter) &&
        script.IsAlive && script.Enabled && script.Node.ActiveInHierarchy;

    private void Synchronize(double fixedDelta = 0)
    {
#if DEBUG
        _schedule.Refresh(_active);
#endif
        long activation = world.ActivationRevision, membership = world.ScriptRevision;
        bool client = network is { Server: false };
        if (_activationRevision == activation && _scriptRevision == membership && _client == client)
        {
            // Moving navigation surfaces still need their fixed-step refresh.
            world.Navigation.Sync(_schedule.Navigation, fixedDelta);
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
        SkinInstance.BindingPlan? model = null;
        foreach (var script in _scripts)
        {
            if (_started.Contains(script) || !Enabled(script)) continue;
            _started.Add(script);
            _active.Add(script);
            _schedule.Add(script);
            if (script is AnimationPlayer player) player.StartWithBindings(ref model);
            else script.Start();
        }
        world.Navigation.Sync(_schedule.Navigation, fixedDelta);
        for (int i = firstNew; i < _active.Count; i++)
            if (_active[i] is Timeline director && Enabled(director)) director.SourcesReady();
        // A Stop callback can remove a script already visited by the reverse
        // pass. Recheck activation next time even if discovery saw the removal.
        _activationRevision = world.ScriptRevision == membership ? activation : -1;
        _client = client;
    }

    private void StopScript(ScriptComponent script)
    {
        if (script is StreamingCell cell) world.Streaming.Detach(cell, defer: true);
        else script.Stop();
    }

    private void StopInactive()
    {
        bool restored = false;
        int count = _active.Count, first = count;
        try
        {
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var script = _active[i];
                if (world.Streaming.FlushBefore(script)) world.Streaming.Evict(world);
                if (Enabled(script)) continue;
                // A later limb pass may still be holding a disabled body's output as its saved pose.
                if (!restored && script is TwoBoneIK or FullBodyIK)
                {
                    RestorePose();
                    restored = true;
                }
                first = i;
                _started.Remove(script);
                StopScript(script);
            }
            world.Streaming.Evict(world);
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
            if (first < count) _schedule.Rebuild(_active);
        }
    }

    public void Stop()
    {
        if (!_startedPhysics) return;
        RestorePose();
        List<Exception>? failures = null;
        void FlushCells()
        {
            try { world.Streaming.Evict(world); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var script = _active[i];
            if (world.Streaming.FlushBefore(script)) FlushCells();
            try { StopScript(script); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        FlushCells();
        world.Streaming.Stop();
        world.ClearEntities();
        _crowd.Clear();
        _active.Clear();
        _schedule.Rebuild(_active);
        world.Navigation.Sync(_schedule.Navigation);
        _started.Clear();
        _scripts.Clear();
        _scriptRevision = _activationRevision = -1;
        if (network != null && world.Network == network)
            try { network.Stop(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        world.Audio.Stop();
        world.Input.Reset();
        world.Assets = null;
        world.Physics.Stop();
        _startedPhysics = false;
        if (failures != null) throw new AggregateException(failures);
    }
}
