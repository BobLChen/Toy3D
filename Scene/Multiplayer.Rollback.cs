using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    private Action<Peer, Input>? _record;
    private bool _simulation;

    /// <summary>True while replaying history or retiring an obsolete simulation. Skip external side effects.</summary>
    public bool IsResimulating { get; private set; }

    /// <summary>Opt-in dedicated server for short, fixed-rate matches with replayable gameplay scripts.</summary>
    public sealed class RollbackServer : IEngineModule
    {
        public const int MaxTicks = 3600, Window = 12;
        private const double Delta = 1.0 / 60;
        private readonly record struct Frame(Vector2 Axis, bool Jump, bool Sprint, bool Confirmed);
        private readonly Multiplayer _link;
        private readonly AssetManager? _assets;
        private readonly int _limit, _stride;
        private readonly Frame[] _history;
        private readonly bool[] _connected;
        private byte[] _seed = [];
        private InputBinding[] _bindings = [];
        private Simulation? _live;
        private bool _dirty;

        public int Tick { get; private set; }
        public int Corrections { get; private set; }
        public long ReplayedTicks { get; private set; }
        public int Resyncs { get; private set; }
        public SceneWorld World => _live?.World ?? throw new InvalidOperationException("Server is not running.");

        public RollbackServer(Multiplayer link, int ticks, AssetManager? assets = null)
        {
            if (ticks is < 1 or > MaxTicks) throw new ArgumentOutOfRangeException(nameof(ticks));
            if (link._listener == null && link._room == null)
                throw new ArgumentException("Rollback requires a dedicated server.", nameof(link));
            _link = link;
            _assets = assets;
            _limit = ticks;
            _stride = link._controls.Keys.Max() + 1;
            _history = new Frame[(ticks + 1) * _stride];
            _connected = new bool[_stride];
        }

        void IEngineModule.ValidateStart(EngineHost engine)
        {
            if (_live != null) throw new InvalidOperationException("The rollback server is already running.");
        }

        public void Start(EngineHost engine)
        {
            ObjectDisposedException.ThrowIf(_link._disposed, _link);
            if (engine.Time.FixedDeltaSeconds != Delta || _link._schema.Length != 0 ||
                _link._world.Network != null || _link._world.EntityCount != 0 || Tick != 0)
                throw new InvalidOperationException("Start with an unused 60 Hz host and authored scene.");
            if (_link._world.Nodes.Any(n => n.Get<StreamingCell>() is { Enabled: true }))
                throw new InvalidDataException("Rollback needs resident gameplay assets. Disable asynchronous scene cells.");
            _seed = _link._world.Serialize();
            _bindings = _link._world.Input.Bindings;
            _live = new Simulation(this, false);
            _link._schema = _live.State._schema;
            _link._record = Record;
        }

        // A command's original tick is relative to this connection's first packet. Excessive lag
        // starts a new baseline. A reconnect cannot change the previous occupant's history.
        private void Record(Peer peer, Input command)
        {
            long sequence = checked((long)command.Sequence);
            if (sequence == 1) peer.Origin = Tick - 1;
            long target = peer.Origin + sequence;
            if (target < Tick - Window)
            {
                target = Tick;
                peer.Origin = Tick - sequence;
                Resyncs++;
            }
            if (target > Tick) target = Tick;
            ref var frame = ref _history[(int)target * _stride + peer.Slot];
            bool jump = command.Jump || frame.Confirmed && frame.Jump;
            if (target < Tick && (command.Axis != frame.Axis || command.Sprint != frame.Sprint || jump != frame.Jump))
                _dirty = true;
            frame = new(command.Axis, jump, command.Sprint, true);
        }

        public void FixedUpdate(in FrameTime time)
        {
            if (_live == null || Tick >= _limit) throw new InvalidOperationException("Rollback round ended.");
            ++Tick;
            _link.BeforeStep();
            Array.Clear(_connected);
            foreach (var peer in _link._peers)
                if (peer.Ready) _connected[peer.Slot] = true;
            foreach (int slot in _link._controls.Keys)
                if (!_connected[slot]) _history[Tick * _stride + slot] = new(default, false, false, true);

            // Replay once per batch. Never rewind the sockets, repeat snapshots, or copy only
            // visible poses and lose solver contacts, trigger state, script fields and ECS jobs.
            if (_dirty)
            {
                var candidate = new Simulation(this, true);
                try
                {
                    for (int step = 1; step < Tick; step++) Advance(candidate, step);
                }
                catch { candidate.Dispose(); throw; }
                var previous = _live;
                _live = candidate;
                previous.State.IsResimulating = true;
                previous.Dispose();
                candidate.State.IsResimulating = false;
                _dirty = false;
                ++Corrections;
                ReplayedTicks += Tick - 1;
            }
            Advance(_live, Tick);
            _link.Synchronize(Delta, _live.State);
        }

        private void Advance(Simulation simulation, int tick)
        {
            foreach (var (slot, motor) in simulation.State._controls)
            {
                int index = tick * _stride + slot;
                ref var sample = ref _history[index];
                if (!sample.Confirmed)
                    sample = _history[index - _stride] with { Jump = false, Confirmed = false };
                motor.RemoteInput = (sample.Axis, sample.Jump, sample.Sprint);
            }
            simulation.Engine.Tick(Delta);
        }

        public void Stop()
        {
            if (_live == null) return;
            _link._record = null;
            var old = _live;
            _live = null;
            _seed = [];
            _bindings = [];
            old.Dispose();
        }

        private sealed class Simulation : IDisposable
        {
            public readonly SceneWorld World;
            public readonly EngineHost Engine = new();
            public readonly Multiplayer State;

            public Simulation(RollbackServer round, bool replay)
            {
                World = SceneWorld.Deserialize(round._seed, round._link._world.Schema);
                try
                {
                    World.Input.Configure(round._bindings);
                    // IDs from a discarded timeline cannot alias a new prefab on a connected client.
                    State = new Multiplayer(World)
                    {
                        _simulation = true, IsResimulating = replay, _sequence = round._live?.State._sequence ?? 0,
                    };
                    Engine.Add(new SceneSimulation(World, round._assets, State));
                    Engine.Start();
                    if (!State._layout.AsSpan().SequenceEqual(round._link._layout) ||
                        replay && !State._schema.AsSpan().SequenceEqual(round._link._schema))
                        throw new InvalidDataException("Network layout or asset revisions changed during the round.");
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                try { Engine.Dispose(); }
                finally { State?.Dispose(); World.Dispose(); }
            }
        }
    }
}
