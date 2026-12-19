using Microsoft.Extensions.Logging;

namespace FastUi;

/// <summary>Writes renderer and loader messages to the console tab.</summary>
internal sealed class ConsoleLogger(string category) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);

        if (exception != null)
        {
            message = $"{message}\n{exception}";
        }

        switch (logLevel)
        {
            case LogLevel.Trace:
            case LogLevel.Debug:
                FastUi.Log.Debug(category, message);
                break;
            case LogLevel.Information:
                FastUi.Log.Info(category, message);
                break;
            case LogLevel.Warning:
                FastUi.Log.Warn(category, message);
                break;
            case LogLevel.Error:
            case LogLevel.Critical:
                FastUi.Log.Error(category, message);
                break;
        }
    }
}
