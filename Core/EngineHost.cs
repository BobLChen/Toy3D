namespace Toy3D.Core;

public enum EngineState { Configuring, Starting, Running, Stopping, Stopped }
public enum LogSeverity { Trace, Info, Warning, Error }
public readonly record struct EngineLog(LogSeverity Severity, string Category, string Message, Exception? Error);
public readonly record struct FrameTime(long Frame, double DeltaSeconds, double ElapsedSeconds,
    long FixedStep, double FixedDeltaSeconds);

public interface IEngineModule
{
    // Check preconditions without acquiring resources. If this throws, only
    // modules whose Start was entered are stopped, in reverse order.
    void ValidateStart(EngineHost engine) { }
    void Start(EngineHost engine) { }
    void FixedUpdate(in FrameTime time) { }
    void Update(in FrameTime time) { }

    // Also called if Start was entered but threw. Release partially initialized resources here.
    void Stop() { }
}

// Engine-owned modules can reject entry while their scene is in a lifecycle
// callback or a structural job. Failure unwinding still calls Stop unconditionally.
internal interface IEngineAccess
{
    void CheckAccess();
}

/// <summary>One owner thread per host. Only Post and the cancellation token cross thread boundaries.</summary>
public sealed class EngineHost : IDisposable
{
    private sealed record Registration(IEngineModule Module, Type[] Dependencies);

    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly Dictionary<Type, Registration> _modules = [];
    private readonly List<IEngineModule> _order = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Action<EngineLog>? _log;
    private readonly Lock _gate = new();
    private Queue<Action> _pending = new(), _current = new();
    private readonly int _maxFixedSteps;
    private int _started;
    private bool _ticking;
    private double _fraction;
    private double _scale = 1;

    public EngineHost(double fixedDeltaSeconds = 1.0 / 60, int maxFixedSteps = 8, Action<EngineLog>? log = null)
    {
        if (!double.IsFinite(fixedDeltaSeconds) || fixedDeltaSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(fixedDeltaSeconds));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFixedSteps);
        _maxFixedSteps = maxFixedSteps;
        _log = log;
        Stopping = _shutdown.Token;
        Time = new FrameTime(0, 0, 0, 0, fixedDeltaSeconds);
    }

    public EngineState State { get; private set; }
    public CancellationToken Stopping { get; }
    public FrameTime Time { get; private set; }
    public bool Paused
    {
        get;
        set { CheckOwner(); field = value; }
    }
    public double TimeScale
    {
        get => _scale;
        set
        {
            CheckOwner();
            _scale = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    public void Log(LogSeverity severity, string category, string message, Exception? error = null)
    {
        if (_log == null) return;
        try { _log(new EngineLog(severity, category, message, error)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); } // Logging must not interrupt shutdown.
    }

    public void Add(IEngineModule module, params Type[] dependencies)
    {
        CheckOwner();
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(dependencies);
        if (State != EngineState.Configuring) throw new InvalidOperationException("Registration is closed.");
        if (dependencies.Any(t => t == null || !typeof(IEngineModule).IsAssignableFrom(t)))
            throw new ArgumentException("Dependencies must be module types.", nameof(dependencies));
        if (!_modules.TryAdd(module.GetType(), new(module, [.. dependencies])))
            throw new InvalidOperationException($"Duplicate module {module.GetType().Name}.");
    }

    public T Get<T>() where T : class, IEngineModule =>
        _modules.TryGetValue(typeof(T), out var entry) ? (T)entry.Module :
            throw new KeyNotFoundException($"No module {typeof(T).Name}.");

    public void Start()
    {
        CheckOwner();
        if (State != EngineState.Configuring) throw new InvalidOperationException("Engine already started or stopped.");
        // Resolve everything before any user callback runs. A missing registration can still be supplied.
        var visiting = new HashSet<Type>();
        var resolved = new HashSet<Type>();
        _order.Clear();
        foreach (var type in _modules.Keys) Visit(type);
        State = EngineState.Starting;
        try
        {
            foreach (var module in _order)
            {
                module.ValidateStart(this);
                _started++;
                module.Start(this);
            }
            State = EngineState.Running;
            Log(LogSeverity.Info, "Engine", "Started");
        }
        catch (Exception error)
        {
            Shutdown(error);
            throw;
        }

        void Visit(Type type)
        {
            if (resolved.Contains(type)) return;
            if (!_modules.TryGetValue(type, out var entry)) throw new InvalidOperationException($"Missing module {type.Name}.");
            if (!visiting.Add(type)) throw new InvalidOperationException($"Circular dependency at {type.Name}.");
            foreach (var dependency in entry.Dependencies) Visit(dependency);
            visiting.Remove(type);
            resolved.Add(type);
            _order.Add(entry.Module);
        }
    }

    // Work posted by a callback is deferred to the next tick. A stopped host never retains late completions.
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            if (!Stopping.IsCancellationRequested) _pending.Enqueue(action);
        }
    }

    /// <summary>Queue CPU work on the thread pool after its prerequisites. Observe the returned task and use Post for engine changes.</summary>
    public Task Schedule(Action<CancellationToken> work, params Task[] prerequisites)
    {
        ArgumentNullException.ThrowIfNull(work);
        var ready = prerequisites switch
        {
            [] => Task.CompletedTask,
            [Task single] => single,
            _ => Task.WhenAll(prerequisites),
        };
        return Stopping.IsCancellationRequested ? Task.FromCanceled(Stopping) : Dispatch(work, ready, Stopping);

        static async Task Dispatch(Action<CancellationToken> work, Task ready, CancellationToken token)
        {
            if (!ready.IsCompletedSuccessfully) await ready.WaitAsync(token).ConfigureAwait(false);
            // A prerequisite may complete inline in Tick. Always yield after that wait so
            // user work cannot run inside SetResult or inherit the caller's UI scheduler.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            token.ThrowIfCancellationRequested();
            work(token);
        }
    }

    public void Require(bool condition, string message)
    {
        if (condition) return;
        Log(LogSeverity.Error, "Assertion", message);
        throw new InvalidOperationException(message);
    }

    public void Tick(double deltaSeconds) => Advance(deltaSeconds, false);
    public void Step() => Advance(Time.FixedDeltaSeconds, true);

    private void Advance(double seconds, bool single)
    {
        CheckOwner();
        if (State != EngineState.Running || _ticking) throw new InvalidOperationException("Expected a running, idle engine.");
        if (single && !Paused) throw new InvalidOperationException("Pause before single-stepping.");
        CheckModuleAccess();
        // Snapshot the clock. Changes made by callbacks apply on the following tick.
        bool frozen = !single && (Paused || TimeScale == 0);
        double delta = single ? Time.FixedDeltaSeconds : frozen ? 0 : seconds * TimeScale;
        double steps = _fraction + delta / Time.FixedDeltaSeconds;
        if (!double.IsFinite(seconds) || seconds < 0 || !double.IsFinite(Time.ElapsedSeconds + delta) || !double.IsFinite(steps))
            throw new ArgumentOutOfRangeException(nameof(seconds));

        _ticking = true;
        try
        {
            lock (_gate) (_pending, _current) = (_current, _pending);
            while (_current.TryDequeue(out var action)) action();
            if (frozen) return;

            Time = Time with { Frame = Time.Frame + 1, DeltaSeconds = delta, ElapsedSeconds = Time.ElapsedSeconds + delta };
            // Bound catch-up after a stall. Preserve sub-step time, including across pause/step.
            // Ratios such as 0.3 / 0.1 can fall one ULP short of a complete step.
            double nearest = Math.Round(steps);
            if (nearest > 0 && nearest - steps <= 4 * (Math.BitIncrement(nearest) - nearest) && steps < nearest)
                steps = nearest;
            int count = single ? 1 : (int)Math.Min(_maxFixedSteps, Math.Floor(steps));
            if (!single) _fraction = steps - Math.Floor(steps);
            for (int i = 0; i < count; i++)
            {
                Time = Time with { FixedStep = Time.FixedStep + 1 };
                var fixedTime = Time with
                {
                    DeltaSeconds = Time.FixedDeltaSeconds,
                    ElapsedSeconds = Time.FixedStep * Time.FixedDeltaSeconds,
                };
                foreach (var module in _order) module.FixedUpdate(fixedTime);
            }
            foreach (var module in _order) module.Update(Time);
        }
        catch (Exception error)
        {
            Shutdown(error);
            throw;
        }
        finally { _ticking = false; }
    }

    public void Dispose()
    {
        CheckOwner();
        if (State == EngineState.Stopped) return;
        if (_ticking || State is EngineState.Starting or EngineState.Stopping)
            throw new InvalidOperationException("Cannot stop inside an engine callback.");
        CheckModuleAccess();
        Shutdown(null);
    }

    private void CheckModuleAccess()
    {
        for (int i = 0; i < _started; i++)
            if (_order[i] is IEngineAccess module) module.CheckAccess();
    }

    private void Shutdown(Exception? failure)
    {
        State = EngineState.Stopping;
        List<Exception> errors = [];
        if (failure != null) Log(LogSeverity.Error, "Engine", "Engine callback failed.", failure);
        try { _shutdown.Cancel(); }
        catch (Exception error) { errors.Add(error); }
        lock (_gate) _pending.Clear();
        _current.Clear();
        while (_started > 0)
        {
            try { _order[--_started].Stop(); }
            catch (Exception error) { errors.Add(error); }
        }
        _order.Clear();
        _modules.Clear();
        _shutdown.Dispose();
        State = EngineState.Stopped;
        if (errors.Count == 0) return;
        if (failure != null) errors.Insert(0, failure);
        throw new AggregateException("Engine shutdown failed.", errors);
    }

    internal void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner)
            throw new InvalidOperationException("Use Post to schedule work on the engine thread.");
    }
}
