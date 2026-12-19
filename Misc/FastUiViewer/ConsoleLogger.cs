using Microsoft.Extensions.Logging;

namespace FastUi;

/// <summary>Writes renderer and loader messages to the console, which the console tab shows.</summary>
internal sealed class ConsoleLogger(string category) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        Console.WriteLine($"{category} [{logLevel}]: {formatter(state, exception)}");
    }
}
