using Microsoft.Extensions.Logging;

namespace ZoatFtp.Ftp.Tests;

/// <summary>Records every log call, at every level, so tests can assert on warnings and on what is never logged.</summary>
internal sealed class CapturingLogger : ILogger<FtpClient>
{
    private readonly List<(LogLevel Level, EventId Id, string Message)> _entries = [];
    private readonly object _lock = new();

    public IReadOnlyList<(LogLevel Level, EventId Id, string Message)> Entries
    {
        get
        {
            lock (_lock)
            {
                return _entries.ToArray();
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_lock)
        {
            _entries.Add((logLevel, eventId, formatter(state, exception)));
        }
    }
}
