using HezbClean.Booster.Core.Engine;
using Microsoft.Extensions.Logging;

namespace HezbClean.Tests.Booster.Fakes;

public sealed class FakeLiveness : IProcessLiveness
{
    public HashSet<int> Dead { get; } = new();
    public List<(int Pid, string ExePath)> Running { get; } = new();

    public bool IsAlive(int pid) => !Dead.Contains(pid);

    public IReadOnlyList<(int Pid, string ExePath)> Snapshot() => Running.ToList();
}

public sealed class ListLogger<T> : ILogger<T>
{
    private readonly List<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get { lock (_entries) return _entries.ToList(); }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_entries) _entries.Add((logLevel, formatter(state, exception)));
    }
}
