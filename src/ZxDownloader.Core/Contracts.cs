using ZxDownloader.Core.Models;

namespace ZxDownloader.Core;

/// <summary>
/// Moteur de téléchargement (yt-dlp).
/// </summary>
public interface IDownloadEngine : IAsyncDisposable
{
    /// <summary>Vérifie la dépendance et retourne son chemin résolu.</summary>
    string? ResolveExecutablePath();

    /// <summary>Version du composant (ex. « 2026.12.06 ») ou null si absent.
    /// Asynchrone : la version est lue en lançant le binaire externe, ce qui ne
    /// doit jamais bloquer le fil d'appel (UI).</summary>
    Task<string?> GetVersionAsync(CancellationToken ct = default);

    /// <summary>Signale la progression structurée des téléchargements en cours.</summary>
    event EventHandler<ProgressUpdate>? Progress;

    /// <summary>Analyse une URL et retourne les métadonnées disponibles.</summary>
    Task<MediaInfo> AnalyzeAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Télécharge le média avec suivi de progression structuré.
    /// Retourne le chemin du fichier produit.
    /// </summary>
    Task<string> DownloadAsync(DownloadTask task, CancellationToken ct = default);

    /// <summary>Construit le sélecteur de formats yt-dlp à partir du choix utilisateur.</summary>
    string BuildFormatSelector(FormatChoice choice, int? height = null);
}

/// <summary>Choix de qualité formulé par l'utilisateur.</summary>
public enum FormatChoice
{
    MeilleureQualite,
    Resolution,          // vidéo + audio à la résolution choisie
    VideoSeule,
    AudioSeule,
    VideoAudioFusion,    // meilleure vidéo + meilleur audio, fusionnés
}

/// <summary>
/// Moteur média (FFmpeg) : conversion, fusion, sondage.
/// </summary>
public interface IMediaEngine
{
    string? ResolveExecutablePath();
    string? ResolveProbePath();

    /// <summary>Version du composant (ex. « 6.0 ») ou null si absent. Asynchrone :
    /// la lecture lance le binaire externe et ne doit pas bloquer le fil d'appel.</summary>
    Task<string?> GetVersionAsync(CancellationToken ct = default);

    /// <summary>Convertit un fichier média vers le conteneur/format demandé.</summary>
    Task<string> ConvertAsync(string inputPath, string outputExtension,
        AudioBitrate? bitrate, bool streamCopyWhenPossible, CancellationToken ct = default);

    /// <summary>Sondage léger : codecs et conteneur du fichier.</summary>
    Task<MediaProbeResult> ProbeAsync(string filePath, CancellationToken ct = default);
}

public sealed record MediaProbeResult
{
    public required string FilePath { get; init; }
    public string? Container { get; init; }
    public IReadOnlyList<string> VideoCodecs { get; init; } = [];
    public IReadOnlyList<string> AudioCodecs { get; init; } = [];
    public bool Success { get; init; }
    public string? RawOutput { get; init; }
}

public enum AudioBitrate
{
    K128 = 128_000,
    K192 = 192_000,
    K256 = 256_000,
    K320 = 320_000,
}

/// <summary>
/// Dépôt de persistance (SQLite) : historique et paramètres.
/// </summary>
public interface IDownloadRepository
{
    Task SaveAsync(DownloadTask task);
    Task<IReadOnlyList<DownloadTask>> GetAllAsync();
    Task<IReadOnlyList<DownloadTask>> SearchAsync(string query);
    Task<DownloadTask?> GetAsync(Guid id);
    Task UpdateAsync(DownloadTask task);

    /// <summary>Supprime l'enregistrement d'une tâche (retrait depuis l'historique
    /// ou la file d'attente). Retourne vrai si une ligne a été supprimée.</summary>
    Task<bool> DeleteAsync(Guid id);
}

public interface ISettingsStore
{
    string GetValue(string key, string? defaultValue = null);
    void SetValue(string key, string value);
    IReadOnlyDictionary<string, string> GetAll();
}

/// <summary>
/// Localisateur de composants externes (yt-dlp, FFmpeg).
/// </summary>
public interface IComponentLocator
{
    string? Find(string executableName);
    void AddSearchFolder(string folder);
}

/// <summary>Signalement de progression d'une tâche en cours.</summary>
public sealed record ProgressUpdate
{
    public required Guid TaskId { get; init; }
    public double? Percent { get; init; }
    public long? DownloadedBytes { get; init; }
    public long? TotalBytes { get; init; }
    public double? SpeedBytesPerSecond { get; init; }
    public double? EtaSeconds { get; init; }
}
