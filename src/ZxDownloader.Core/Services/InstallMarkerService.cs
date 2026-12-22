namespace ZxDownloader.Core.Services;

/// <summary>
/// Marqueur d'installation « premier lancement » : un petit fichier texte de
/// deux lignes (ligne 1 = version installée, ligne 2 = horodatage ISO-8601)
/// qui permet à l'application de savoir si l'assistant d'installation a déjà
/// été mené à terme. Toutes les lectures sont robustes : un fichier absent,
/// vide ou corrompu est traité comme « non installé » — aucune exception IO
/// n'est jamais propagée (le premier lancement ne doit jamais échouer à cause
/// du marqueur). Les écritures sont best-effort : un échec disque est ignoré.
/// </summary>
public sealed class InstallMarkerService
{
    private readonly string _filePath;

    /// <param name="filePath">Chemin complet du fichier marqueur (dossier inclus).</param>
    public InstallMarkerService(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        _filePath = filePath;
    }

    /// <summary>Chemin du fichier marqueur.</summary>
    public string FilePath => _filePath;

    /// <summary>
    /// True si le marqueur existe ET contient une ligne de version non vide.
    /// Ne propage jamais d'exception : fichier illisible ou absent → false.
    /// </summary>
    public bool IsInstalled()
    {
        var version = ReadVersion();
        return version is not null;
    }

    /// <summary>
    /// Écrit le marqueur : ligne 1 = version, ligne 2 = horodatage ISO-8601.
    /// Crée le dossier parent si besoin. Best-effort : ne propage pas les
    /// exceptions IO (un disque verrouillé ne doit pas bloquer l'assistant).
    /// </summary>
    /// <param name="version">Version à graver (ex. « 1.2.0 »). Null/blanc → ignore l'écriture.</param>
    public void Mark(string version)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(version))
                return; // rien à graver : on ne corrompt pas le marqueur existant

            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(_filePath,
                version.Trim() + "\n" + DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception)
        {
            // Best-effort : échec IO silencieux (le marqueur restera absent et
            // l'assistant sera rejoué au prochain lancement — comportement sûr).
        }
    }

    /// <summary>
    /// Retourne la version gravée (ligne 1 du marqueur), ou null si le fichier
    /// est absent, illisible ou corrompu. Ne propage jamais d'exception.
    /// </summary>
    public string? ReadVersion()
    {
        try
        {
            if (!File.Exists(_filePath))
                return null;

            var lines = ReadAllLinesSafe();
            if (lines.Count == 0)
                return null;

            var version = lines[0].Trim();
            return string.IsNullOrWhiteSpace(version) ? null : version;
        }
        catch (Exception)
        {
            // Fichier corrompu / verrouillé : traité comme absent.
            return null;
        }
    }

    /// <summary>
    /// Retourne l'horodatage ISO-8601 gravé (ligne 2 du marqueur), ou null si
    /// le fichier est absent, illisible, corrompu ou si la date est invalide.
    /// Ne propage jamais d'exception.
    /// </summary>
    public DateTimeOffset? MarkedAt()
    {
        try
        {
            if (!File.Exists(_filePath))
                return null;

            var lines = ReadAllLinesSafe();
            if (lines.Count < 2)
                return null;

            var raw = lines[1].Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            // Format « O » (roundtrip) écrit par Mark ; tolère aussi un horodatage
            // ISO-8601 générique (TryParse ne jette jamais).
            if (DateTimeOffset.TryParse(raw,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var parsed))
                return parsed;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Lit les lignes du marqueur en tolérant les erreurs de lecture : un IOException
    /// pendant la lecture est remonté comme une liste vide (jamais propagé).
    /// </summary>
    private List<string> ReadAllLinesSafe()
    {
        try
        {
            var text = File.ReadAllText(_filePath);
            return [.. text.Split('\n')];
        }
        catch (Exception)
        {
            return [];
        }
    }
}
