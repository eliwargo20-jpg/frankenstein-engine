using System.Diagnostics;

namespace Tessera.Debugging;

/// <summary>Severity of a log entry.</summary>
public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>A single log record.</summary>
public sealed record LogEntry(DateTime Time, LogLevel Level, string Category, string Message)
{
    public override string ToString() => $"[{Time:HH:mm:ss}] {Level.ToString().ToUpperInvariant()} {Category}: {Message}";
}

/// <summary>Engine-wide logger. Sinks (console, editor panel, file) subscribe to <see cref="Logged"/>.</summary>
public static class Log
{
    /// <summary>Raised for every log entry. Handlers may be called from any thread.</summary>
    public static event Action<LogEntry>? Logged;

    /// <summary>Minimum level that is dispatched.</summary>
    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public static void Write(LogLevel level, string category, string message)
    {
        if (level < MinimumLevel) return;
        Logged?.Invoke(new LogEntry(DateTime.Now, level, category, message));
    }

    public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public static void Warn(string category, string message) => Write(LogLevel.Warning, category, message);
    public static void Error(string category, string message) => Write(LogLevel.Error, category, message);
}

/// <summary>Rolling frame-time and memory statistics used by the runtime and (later) the editor debugger.</summary>
public sealed class FrameStats
{
    private readonly double[] _samples;
    private int _index, _count;
    private double _sum;
    private readonly Stopwatch _sinceReport = Stopwatch.StartNew();

    public FrameStats(int window = 120) => _samples = new double[Math.Max(1, window)];

    /// <summary>Average frame time in milliseconds over the sample window.</summary>
    public double AverageMs => _count == 0 ? 0 : _sum / _count;
    /// <summary>Worst frame time in milliseconds over the sample window.</summary>
    public double MaxMs { get; private set; }
    /// <summary>Frames per second derived from <see cref="AverageMs"/>.</summary>
    public double Fps => AverageMs > 0 ? 1000.0 / AverageMs : 0;
    /// <summary>Managed heap size in megabytes at the last sample.</summary>
    public double ManagedMemoryMb { get; private set; }
    /// <summary>Total frames recorded.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Records one frame's duration in seconds.</summary>
    public void Record(double seconds)
    {
        var ms = seconds * 1000.0;
        if (_count == _samples.Length) _sum -= _samples[_index]; else _count++;
        _samples[_index] = ms;
        _sum += ms;
        _index = (_index + 1) % _samples.Length;
        FrameCount++;
        if ((FrameCount & 31) == 0)
        {
            double max = 0;
            for (int i = 0; i < _count; i++) if (_samples[i] > max) max = _samples[i];
            MaxMs = max;
            ManagedMemoryMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        }
        else if (ms > MaxMs) MaxMs = ms;
    }

    /// <summary>Returns true once every <paramref name="interval"/>, for periodic reporting.</summary>
    public bool ShouldReport(TimeSpan interval)
    {
        if (_sinceReport.Elapsed < interval) return false;
        _sinceReport.Restart();
        return true;
    }

    public override string ToString() => $"{Fps:F0} fps | avg {AverageMs:F2} ms | max {MaxMs:F2} ms | heap {ManagedMemoryMb:F1} MB";
}
