namespace Toy3D.Scenes;

public enum BehaviorStatus { Failure, Success, Running }

/// <summary>One stateful tree per actor. Selectors recheck higher priorities, sequences resume the running step.</summary>
public abstract class Behavior<T>
{
    public BehaviorStatus Tick(T actor, double seconds)
    {
        if (!(seconds >= 0 && double.IsFinite(seconds))) throw new ArgumentOutOfRangeException(nameof(seconds));
        var result = Run(actor, seconds);
        if (result != BehaviorStatus.Running) Reset();
        return result;
    }

    protected abstract BehaviorStatus Run(T actor, double seconds);
    public virtual void Reset() { }

    public static Behavior<T> Action(Func<T, double, BehaviorStatus> step) =>
        new Leaf(step ?? throw new ArgumentNullException(nameof(step)));

    public static Behavior<T> Check(Predicate<T> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Action((actor, _) => condition(actor) ? BehaviorStatus.Success : BehaviorStatus.Failure);
    }

    public static Behavior<T> Wait(double seconds) => seconds >= 0 && double.IsFinite(seconds)
        ? new Timer(seconds) : throw new ArgumentOutOfRangeException(nameof(seconds));

    public static Behavior<T> Sequence(params Behavior<T>[] steps) => new Branch(false, steps);
    public static Behavior<T> Selector(params Behavior<T>[] steps) => new Branch(true, steps);

    public static Behavior<T> While(Predicate<T> condition, Behavior<T> child) =>
        new Guard(condition ?? throw new ArgumentNullException(nameof(condition)), child ?? throw new ArgumentNullException(nameof(child)));

    private sealed class Leaf(Func<T, double, BehaviorStatus> step) : Behavior<T>
    {
        protected override BehaviorStatus Run(T actor, double seconds) => step(actor, seconds);
    }

    private sealed class Timer(double duration) : Behavior<T>
    {
        private double _time;
        protected override BehaviorStatus Run(T actor, double seconds) =>
            (_time += seconds) + 1e-10 >= duration ? BehaviorStatus.Success : BehaviorStatus.Running;
        public override void Reset() => _time = 0;
    }

    private sealed class Guard(Predicate<T> test, Behavior<T> child) : Behavior<T>
    {
        protected override BehaviorStatus Run(T actor, double seconds) =>
            test(actor) ? child.Tick(actor, seconds) : BehaviorStatus.Failure;
        public override void Reset() => child.Reset();
    }

    private sealed class Branch : Behavior<T>
    {
        private readonly bool _selector;
        private readonly Behavior<T>[] _steps;
        private int _running = -1;

        public Branch(bool selector, Behavior<T>[] steps)
        {
            ArgumentNullException.ThrowIfNull(steps);
            if (steps.Length == 0 || steps.Any(s => s == null) || steps.Distinct(ReferenceEqualityComparer.Instance).Count() != steps.Length)
                throw new ArgumentException("Expected distinct behavior steps.", nameof(steps));
            _steps = (Behavior<T>[])steps.Clone();
            _selector = selector;
        }

        protected override BehaviorStatus Run(T actor, double seconds)
        {
            int start = _selector ? 0 : Math.Max(0, _running);
            for (int i = start; i < _steps.Length; i++)
            {
                var result = _steps[i].Tick(actor, seconds);
                if (i == _running) _running = -1;
                if (result == BehaviorStatus.Running)
                {
                    Reset();
                    _running = i;
                    return result;
                }
                if (_selector == (result == BehaviorStatus.Success)) return result;
            }
            return _selector ? BehaviorStatus.Failure : BehaviorStatus.Success;
        }

        public override void Reset()
        {
            if (_running >= 0) _steps[_running].Reset();
            _running = -1;
        }
    }
}
