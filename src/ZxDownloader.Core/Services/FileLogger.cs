namespace ZxDownloader.Core.Services;

/// <summary>
/// Journalisation structurée vers un fichier avec rotation par taille.
/// Les messages utilisateur (français) et les détails techniques sont
/// conservés séparément pour le débogage.
/// </summary>
public sealed class FileLogger : IDisposable
{
    /// <summary>Plafond de taille du fichier courant avant rotation (10 Mo par
    /// jour : un journal d'erreurs massif ne doit pas gonfler le dossier logs
    /// sans borne). Au-delà, le fichier est archivé dans une génération
    /// horodatée « .{yyyyMMdd-HHmmss}.log ».</summary>
    public const long DefaultMaxSizeBytes = 10 * 1024 * 1024; // 10 Mo

    /// <summary>Nombre de générations conservées au maximum ; les plus anciennes
    /// sont supprimées à chaque rotation.</summary>
    public const int DefaultMaxGenerations = 5;

    /// <summary>Rétention des fichiers journaux dans le dossier (purge au
    /// démarrage via <see cref="PurgeOldLogs"/>).</summary>
    public const int RetentionDays = 30;

    private readonly string _filePath;
    private readonly string _directory;
    private readonly string _baseName;
    private readonly long _maxSizeBytes;
    private readonly int _maxGenerations;
    private readonly object _gate = new();

    public FileLogger(string filePath, long maxSizeBytes = DefaultMaxSizeBytes, int maxGenerations = DefaultMaxGenerations)
    {
        _filePath = filePath;
        _directory = Path.GetDirectoryName(filePath) ?? ".";
        _baseName = Path.GetFileNameWithoutExtension(filePath);
        _maxSizeBytes = Math.Max(1, maxSizeBytes);
        _maxGenerations = Math.Max(1, maxGenerations);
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
                // Rotation par taille : quand le fichier courant atteint le
                // plafond, on l'archive dans une génération horodatée et on
                // repart sur un fichier neuf avant d'écrire la ligne.
                if (ShouldRotate())
                    Rotate();
                File.AppendAllText(_filePath, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Un fichier verrouillé ne doit jamais faire tomber l'application.
            }
        }
    }

    private bool ShouldRotate()
    {
        try
        {
            var info = new FileInfo(_filePath);
            return info.Exists && info.Length >= _maxSizeBytes;
        }
        catch (IOException)
        {
            return false; // fichier inaccessible : la session de log continue
        }
    }

    private void Rotate()
    {
        var generation = Path.Combine(_directory, $"{_baseName}.{DateTime.UtcNow:yyyyMMdd-HHmmss}.log");
        // Collisions possibles à la seconde près (rotation rapide) : on
        // incrémente un suffixe tant que la génération existe déjà.
        var suffix = 1;
        while (File.Exists(generation))
        {
            generation = Path.Combine(_directory, $"{_baseName}.{DateTime.UtcNow:yyyyMMdd-HHmmss}-{suffix}.log");
            suffix++;
        }
        try
        {
            File.Move(_filePath, generation);
        }
        catch (IOException)
        {
            // Verrouillé : le fichier courant est conservé, la session continue.
            return;
        }
        PurgeGenerations();
    }

    /// <summary>Ne conserve que les plus récentes générations du journal courant ;
    /// les plus anciennes sont supprimées (le dossier logs reste borné).</summary>
    private void PurgeGenerations()
    {
        try
        {
            var generations = Directory.EnumerateFiles(_directory, $"{_baseName}.*.log")
                .Select(path => (Path: path, Time: File.GetLastWriteTimeUtc(path)))
                .OrderByDescending(g => g.Time)
                .Skip(_maxGenerations)
                .ToList();
            foreach (var g in generations)
            {
                try { File.Delete(g.Path); }
                catch (IOException) { } // génération verrouillée : retentée à la rotation suivante
            }
        }
        catch (IOException) { }
    }

    /// <summary>Supprime les fichiers journaux plus vieux que
    /// <see cref="RetentionDays"/> jours dans le dossier du journal. Appelée au
    /// démarrage de l'application (AppServices) : les journaux quotidiens
    /// s'accumuleraient sinon indéfiniment. Un fichier verrouillé par une autre
    /// instance est ignoré, jamais fatal.</summary>
    public void PurgeOldLogs()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
            var oldFiles = Directory.EnumerateFiles(_directory, "*.log")
                .Where(path => File.GetLastWriteTimeUtc(path) < cutoff)
                .ToList();
            foreach (var path in oldFiles)
            {
                try { File.Delete(path); }
                catch (IOException) { } // verrouillé : ignoré
            }
        }
        catch (IOException) { }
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
