namespace ZxDownloader.Core.Models;

public enum DownloadStatus
{
    EnAttente,
    Analyse,
    Telechargement,
    Fusion,
    Conversion,
    Pause,
    Termine,
    Echoue,
    Annule,
}

public enum TaskKind
{
    Video,
    Audio,
    Conversion,
}

/// <summary>
/// Représente une tâche du gestionnaire de téléchargement.
/// Les valeurs de progression sont soit connues, soit explicitement inconnues
/// (null) — jamais inventées.
/// </summary>
public sealed class DownloadTask
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string SourceUrl { get; init; }
    public string? Title { get; init; }
    public string? ThumbnailUrl { get; init; }
    public TaskKind Kind { get; set; } = TaskKind.Video;
    public DownloadStatus Status { get; set; } = DownloadStatus.EnAttente;

    public string? SelectedFormatLabel { get; set; }
    public string? SelectedFormatId { get; set; }
    public string? OutputContainer { get; set; }
    public string? OutputFilePath { get; set; }
    public string? DestinationFolder { get; set; }

    // Progression (null = inconnu, jamais simulé)
    public double? ProgressPercent { get; set; }
    public long? DownloadedBytes { get; set; }
    public long? TotalBytes { get; set; }
    public double? SpeedBytesPerSecond { get; set; }
    public double? EtaSeconds { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }

    public string ProgressDisplay =>
        ProgressPercent is null ? "—" : $"{ProgressPercent:F1} %";

    public string SpeedDisplay =>
        SpeedBytesPerSecond is null
            ? "—"
            : $"{SpeedBytesPerSecond / 1024.0 / 1024.0:F2} Mo/s";

    public string SizeDisplay =>
        DownloadedBytes is null
            ? "—"
            : TotalBytes is > 0
                ? $"{DownloadedBytes / 1024.0 / 1024.0:F1} / {TotalBytes / 1024.0 / 1024.0:F1} Mo"
                : $"{DownloadedBytes / 1024.0 / 1024.0:F1} Mo";

    public string EtaDisplay =>
        EtaSeconds is null
            ? "—"
            : TimeSpan.FromSeconds(EtaSeconds.Value).ToString(@"hh\:mm\:ss");
}
