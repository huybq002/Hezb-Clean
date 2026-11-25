using System.Text;
using Microsoft.Extensions.Logging;

namespace HezbClean.Booster.Hosting;

/// <summary>Minimal append-only file logger so the Booster needs no logging host.</summary>
public sealed class FileLogger<T>(string path) : ILogger<T>
{
    private static readonly object Gate = new();
    private const long MaxBytes = 2 * 1024 * 1024;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var line = new StringBuilder()
            .Append(DateTimeOffset.Now.ToString("O")).Append(' ')
            .Append(logLevel.ToString()[..3].ToUpperInvariant()).Append(' ')
            .Append(typeof(T).Name).Append(": ")
            .Append(formatter(state, exception));
        if (exception is not null) line.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
        line.AppendLine();
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, line.ToString());
            }
        }
        catch
        {
            // logging must never crash the app
        }
    }
}
