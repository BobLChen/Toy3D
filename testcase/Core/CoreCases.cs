using Toy3D.Core;
using static Verify;

internal static class CoreCases
{
    private sealed class Module<T>(List<string> events) : IEngineModule
    {
        public Action? Validate;
        public Action<EngineHost>? Begin;
        public Action? End;
        public Action? Tick;
        public Action<FrameTime>? Fixed;
        public void ValidateStart(EngineHost engine) => Validate?.Invoke();
        public void Start(EngineHost engine) { events.Add("+" + typeof(T).Name); Begin?.Invoke(engine); }
        public void Update(in FrameTime time) { events.Add("u" + typeof(T).Name); Tick?.Invoke(); }
        public void FixedUpdate(in FrameTime time) { events.Add("f" + typeof(T).Name); Fixed?.Invoke(time); }
        public void Stop() { events.Add("-" + typeof(T).Name); End?.Invoke(); }
    }

    public static void Run()
    {
        Ordering();
        Clock();
        Dispatch();
        Failures();
    }

    private static void Ordering()
    {
        List<string> events = [];
        using var host = new EngineHost(0.5);
        var root = new Module<int>(events);
        host.Add(new Module<bool>(events), typeof(Module<double>), typeof(Module<int>));
        Type[] dependencies = [typeof(Module<int>)];
        host.Add(new Module<double>(events), dependencies);
        dependencies[0] = typeof(Module<bool>);
        Throws<InvalidOperationException>(() => host.Tick(0));
        Throws<InvalidOperationException>(() => host.Start());
        Check(events.Count == 0 && host.State == EngineState.Configuring);
        Throws<ArgumentException>(() => host.Add(root, typeof(string)));
        host.Add(root);
        Check(host.Get<Module<int>>() == root);
        Throws<KeyNotFoundException>(() => host.Get<Module<byte>>());
        Throws<InvalidOperationException>(() => host.Add(new Module<int>(events)));
        host.Start();
        Throws<InvalidOperationException>(() => host.Start());
        Throws<InvalidOperationException>(() => host.Add(new Module<byte>(events)));
        host.Tick(0.5);
        host.Dispose();
        host.Dispose();
        Check(events.SequenceEqual(["+Int32", "+Double", "+Boolean", "fInt32", "fDouble", "fBoolean",
            "uInt32", "uDouble", "uBoolean", "-Boolean", "-Double", "-Int32"]));
        Check(host.State == EngineState.Stopped && host.Stopping.IsCancellationRequested);
        Throws<InvalidOperationException>(() => host.Start());
        Throws<InvalidOperationException>(() => host.Tick(0));

        using var cycle = new EngineHost();
        cycle.Add(root, typeof(Module<bool>));
        cycle.Add(new Module<bool>(events), typeof(Module<int>));
        Throws<InvalidOperationException>(() => cycle.Start());
        Check(cycle.State == EngineState.Configuring);
    }

    private static void Clock()
    {
        foreach (double bad in new[] { -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Throws<ArgumentOutOfRangeException>(() => new EngineHost(bad));
            using var test = new EngineHost();
            test.Start();
            Throws<ArgumentOutOfRangeException>(() => test.Tick(bad));
            Throws<ArgumentOutOfRangeException>(() => test.TimeScale = bad);
            Check(test.Time.Frame == 0);
        }
        Throws<ArgumentOutOfRangeException>(() => new EngineHost(0));
        Throws<ArgumentOutOfRangeException>(() => new EngineHost(maxFixedSteps: 0));
        using var host = new EngineHost(0.25, 3);
        host.Start();
        Throws<InvalidOperationException>(host.Step);
        host.Tick(0.125);
        Check(host.Time == new FrameTime(1, 0.125, 0.125, 0, 0.25));
        host.Paused = true;
        host.Tick(20);
        Check(host.Time.Frame == 1);
        host.TimeScale = 2;
        host.Step();
        Check(host.Paused && host.Time == new FrameTime(2, 0.25, 0.375, 1, 0.25));
        host.Paused = false;
        host.Tick(0.0625);
        Check(host.Time == new FrameTime(3, 0.125, 0.5, 2, 0.25));
        host.Tick(10);
        Check(host.Time.FixedStep == 5 && host.Time.ElapsedSeconds == 20.5);
        host.Tick(0.125);
        Check(host.Time.FixedStep == 6);
        Throws<ArgumentOutOfRangeException>(() => host.Tick(double.MaxValue));
        host.TimeScale = 0;
        host.Tick(1);
        Check(host.Time.Frame == 5);

        List<FrameTime> times = [];
        using var decimalClock = new EngineHost(0.1);
        decimalClock.Add(new Module<int>([]) { Fixed = times.Add });
        decimalClock.Start();
        decimalClock.Tick(0.3);
        Check(times.Count == 3 && times.All(t => t.DeltaSeconds == 0.1));
        Check(times.Select(t => t.FixedStep).SequenceEqual([1L, 2L, 3L]));
        Check(times[1].ElapsedSeconds == 0.2 && decimalClock.Time.ElapsedSeconds == 0.3);
        decimalClock.Tick(0.09999);
        Check(times.Count == 3);
        decimalClock.Tick(0.00001);
        Check(times.Count == 4);
    }

    private static void Dispatch()
    {
        using var host = new EngineHost();
        int owner = Environment.CurrentManagedThreadId;
        int count = 0;
        host.Start();
        host.Paused = true;
        Task.Run(() =>
        {
            Throws<InvalidOperationException>(() => host.Tick(1));
            Throws<InvalidOperationException>(host.Dispose);
            Throws<InvalidOperationException>(() => host.Paused = false);
            Throws<InvalidOperationException>(() => host.TimeScale = 1);
        }).GetAwaiter().GetResult();
        Parallel.For(0, 4096, _ => host.Post(() =>
        {
            if (Environment.CurrentManagedThreadId != owner) throw new Exception("Wrong thread.");
            count++;
        }));
        host.Post(() =>
        {
            host.Post(() => count++);
            Throws<InvalidOperationException>(() => host.Tick(0));
            Throws<InvalidOperationException>(host.Dispose);
        });
        host.Tick(0);
        Check(count == 4096 && host.Time.Frame == 0);
        host.Tick(0);
        Check(count == 4097);
        host.Post(() => count++);
        host.Dispose();
        host.Post(() => count++);
        Check(count == 4097);
    }

    private static void Failures()
    {
        List<string> events = [];
        using var rejected = new EngineHost();
        rejected.Add(new Module<int>(events));
        rejected.Add(new Module<bool>(events) { Validate = () => throw new InvalidOperationException() }, typeof(Module<int>));
        Throws<InvalidOperationException>(rejected.Start);
        Check(rejected.State == EngineState.Stopped && events.SequenceEqual(["+Int32", "-Int32"]));
        events.Clear();

        List<EngineLog> logs = [];
        using var failed = new EngineHost(log: logs.Add);
        failed.Add(new Module<byte>(events));
        failed.Add(new Module<int>(events) { Begin = _ => throw new FormatException(), End = () => throw new IOException() });
        failed.Add(new Module<bool>(events));
        var error = Throws<AggregateException>(failed.Start);
        Check(error.InnerExceptions is [FormatException, IOException]);
        Check(events.SequenceEqual(["+Byte", "+Int32", "-Int32", "-Byte"]));
        Check(logs is [{ Severity: LogSeverity.Error, Error: FormatException }]);
        Check(failed.State == EngineState.Stopped);
        events.Clear();

        using var update = new EngineHost(log: _ => throw new Exception("broken sink"));
        update.Add(new Module<int>(events) { Tick = () => throw new ArithmeticException() });
        update.Start();
        Throws<ArithmeticException>(() => update.Tick(0));
        Check(events.SequenceEqual(["+Int32", "uInt32", "-Int32"]));
        Check(update.State == EngineState.Stopped);
        using var posted = new EngineHost();
        posted.Start();
        posted.Post(() => throw new IOException());
        Throws<IOException>(() => posted.Tick(1));
        Check(posted.Stopping.IsCancellationRequested);

        events.Clear();
        using var shutdown = new EngineHost();
        shutdown.Add(new Module<int>(events) { End = () => throw new IOException() });
        shutdown.Add(new Module<bool>(events) { End = () => throw new FormatException() });
        shutdown.Start();
        using var registration = shutdown.Stopping.Register(() => throw new ArithmeticException());
        var errors = Throws<AggregateException>(shutdown.Dispose).Flatten().InnerExceptions;
        Check(errors.Count == 3 && errors.Any(e => e is ArithmeticException));
        Check(events.SequenceEqual(["+Int32", "+Boolean", "-Boolean", "-Int32"]));
    }
}
