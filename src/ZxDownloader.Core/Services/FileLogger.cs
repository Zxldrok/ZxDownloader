namespace ZxDownloader.Core.Services;

/// <summary>
/// Journalisation structurée vers un fichier rotatif simple.
/// Les messages utilisateur (français) et les détails techniques sont
/// conservés séparément pour le débogage.
/// </summary>
public sealed class FileLogger : IDisposable
{
    private readonly string _filePath;
    private readonly object _gate = new();

    public FileLogger(string filePath)
    {
        _filePath = filePath;
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? ex = null)
    {
        Write("ERROR", ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");
        if (ex is not null) Write("ERROR", $"Détail technique : {ex}");
    }
    public void Debug(string message) => Write("DEBUG", message);

    private void Write(string level, string message)
    {
        var line = $"{DateTime.UtcNow:O} [{level}] {message}";
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_filePath, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Un fichier verrouillé ne doit jamais faire tomber l'application.
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // File.AppendAllText ferme le fichier à chaque écriture : rien à libérer.
        }
        GC.SuppressFinalize(this);
    }
}
