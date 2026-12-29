using RuntimeProfiling;

const int batches = 32;
var measurements = new List<StageMeasurement>(batches * 3);
var random = new Random(42);
using (var session = new ProfileSession(measurements.Add))
{
    for (int i = 0; i < batches; i++)
    {
        ProcessBatch(random, session.Profiler);
    }
}

// Report after measurement so console formatting isn't included in the measured work.
foreach (var group in measurements.GroupBy(sample => sample.Name))
{
    double elapsed = group.Sum(sample => sample.Elapsed.TotalMilliseconds);
    long bytes = group.Sum(sample => sample.ThreadAllocatedBytes);
    Console.WriteLine($"{group.Key}  {group.Count()} calls  {elapsed:F3} ms  {bytes:N0} B");
}

static void ProcessBatch(Random random, Profiler profiler = default)
{
    using var batch = profiler.Begin(nameof(ProcessBatch));
    int[] values;
    using (profiler.Begin("Batch.Create,填充"))
    {
        values = new int[128 * 1024];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = random.Next();
        }
    }
    using (profiler.Begin("Batch.Sort"))
    {
        Array.Sort(values);
    }
}
