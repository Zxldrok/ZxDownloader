using Microsoft.Extensions.Logging;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Adapter du FileLogger maison vers les interfaces Microsoft.Extensions.Logging :
/// les services construits manuellement (composition sans conteneur DI) reçoivent
/// ainsi le vrai journal au lieu d'un NullLogger qui avalait silencieusement
/// toutes les erreurs — cause des échecs « invisibles » dans le fichier de log.
/// </summary>
public sealed class FileLoggerAdapter<TCategory> : ILogger<TCategory>
{
    private readonly FileLogger _logger;

    public FileLoggerAdapter(FileLogger logger) => _logger = logger;

    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        switch (logLevel)
        {
            case LogLevel.Trace or LogLevel.Debug:
                _logger.Debug(message);
                break;
            case LogLevel.Information:
                _logger.Info(message);
                break;
            case LogLevel.Warning:
                _logger.Warn(exception is null ? message : $"{message} :: {exception.GetType().Name}: {exception.Message}");
                break;
            default:
                _logger.Error(message, exception);
                break;
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}