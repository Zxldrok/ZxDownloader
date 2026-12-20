namespace ZxDownloader.Core.Models;

/// <summary>
/// Métadonnées d'un média analysé par le moteur de téléchargement (yt-dlp).
/// </summary>
public sealed record MediaInfo
{
    public required string Id { get; init; }
    public string? Title { get; init; }
    public string? Url { get; init; }
    public string? Uploader { get; init; }
    public string? Channel { get; init; }
    public long? DurationSeconds { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string? UploadDate { get; init; }
    public bool IsPlaylist { get; init; }
    public string? PlaylistTitle { get; init; }
    public int PlaylistItemCount { get; init; }
    public IReadOnlyList<AvailableFormat> Formats { get; init; } = [];
    public IReadOnlyList<PlaylistItem> PlaylistItems { get; init; } = [];

    public string Duration => DurationSeconds is null
        ? "Inconnue"
        : TimeSpan.FromSeconds(DurationSeconds.Value).ToString(@"hh\:mm\:ss");
}

/// <summary>
/// Un flux média disponible (vidéo et/ou audio) tel que publié par la source.
/// </summary>
public sealed record AvailableFormat
{
    public required string FormatId { get; init; }
    public string? Extension { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public long? FileSizeBytes { get; init; }
    public double? Bitrate { get; init; }
    public bool HasVideo => Width is > 0 && Height is > 0;
    public bool HasAudio => !string.IsNullOrWhiteSpace(AudioCodec) && AudioCodec != "none";

    public string? ResolutionLabel =>
        Height is null ? null : $"{Height}p";

    public string Description
    {
        get
        {
            var parts = new List<string>();
            if (ResolutionLabel is not null) parts.Add(ResolutionLabel);
            if (HasVideo && !HasAudio) parts.Add("vidéo seule");
            else if (!HasVideo && HasAudio) parts.Add("audio seule");
            else if (HasVideo && HasAudio) parts.Add("vidéo + audio");
            if (FileSizeBytes is > 0)
            {
                var mb = FileSizeBytes.Value / 1024.0 / 1024.0;
                parts.Add($"{mb:F1} Mo");
            }
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Élément d'une liste de lecture.
/// </summary>
public sealed record PlaylistItem
{
    public required string Id { get; init; }
    public string? Title { get; init; }
    public long? DurationSeconds { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string Url { get; init; } = string.Empty;

    public string Duration => DurationSeconds is null
        ? "Inconnue"
        : TimeSpan.FromSeconds(DurationSeconds.Value).ToString(@"hh\:mm\:ss");
}
