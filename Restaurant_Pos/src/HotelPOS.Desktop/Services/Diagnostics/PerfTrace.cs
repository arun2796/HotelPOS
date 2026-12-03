using System.Diagnostics;
using Serilog;

namespace HotelPOS.Desktop.Services.Diagnostics;

/// <summary>
/// Start-up and navigation stopwatch (PF1/PF4). Off unless the environment variable HOTELPOS_PERF_TRACE is 1 or the client
/// settings file has "PerformanceTrace": true; when off a measurement costs one boolean read. When on, every measured step
/// writes one log line "PERF name 123 ms" with the other desktop logs, so a cold and a warm start can be compared from the files.
/// </summary>
public static class PerfTrace
{
    private static readonly long ProcessStart = Stopwatch.GetTimestamp();
    private static volatile bool _enabled = Environment.GetEnvironmentVariable("HOTELPOS_PERF_TRACE") == "1";

    public static bool Enabled => _enabled;

    public static void Configure(bool fromSettings)
    {
        if (fromSettings)
        {
            _enabled = true;
        }
    }

    // "Time since the process started" marks, e.g. window shown, start-up flow finished.
    public static void Mark(string name)
    {
        if (_enabled)
        {
            Log.Information("PERF {Name} at {Ms} ms since start", name, (long)Stopwatch.GetElapsedTime(ProcessStart).TotalMilliseconds);
        }
    }

    public static async Task MeasureAsync(string name, Func<Task> action)
    {
        if (!_enabled)
        {
            await action();
            return;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            await action();
        }
        finally
        {
            Log.Information("PERF {Name} {Ms} ms", name, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
