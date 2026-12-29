using System.Diagnostics.Tracing;

namespace RuntimeProfiling;

// CLR notifications arrive on a listener thread. Keep the runtime timestamp and OS thread.
internal sealed class RuntimeGcListener : EventListener
{
    private readonly ProfileEvents? _trace;

    public RuntimeGcListener(ProfileEvents trace)
    {
        // EventListener calls OnEventSourceCreated before the derived constructor runs.
        _trace = trace;
        foreach (var source in EventSource.GetSources())
        {
            OnEventSourceCreated(source);
        }
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (_trace != null && source.Name == "Microsoft-Windows-DotNETRuntime")
        {
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)1);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs data)
    {
        var trace = _trace;
        if (trace == null || !trace.IsEnabled())
        {
            return;
        }

        if (data.EventId == 10 && data.Payload is { } fields && data.PayloadNames is { } names)
        {
            var size = names.IndexOf("AllocationAmount64");
            var type = names.IndexOf("TypeName");
            if (size >= 0 && fields[size] is ulong bytes)
            {
                trace.AllocationSample(data.TimeStamp.Ticks, data.OSThreadId, (long)bytes,
                    type >= 0 ? fields[type] as string ?? "" : "");
            }
        }
        else if (data.EventId is 1 or 2 or 3 or 7 or 8 or 9)
        {
            trace.RuntimeGc(data.TimeStamp.Ticks, data.OSThreadId, data.EventName ?? "");
        }
    }
}
