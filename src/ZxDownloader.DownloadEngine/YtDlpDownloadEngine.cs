using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.DownloadEngine;

/// <summary>
/// Moteur de téléchargement basé sur yt-dlp : analyse JSON, sélection de
/// formats, téléchargement avec progression structurée, fusion gérée par
/// yt-dlp via FFmpeg.
/// </summary>
public sealed class YtDlpDownloadEngine : IDownloadEngine
{
    private const string ExecutableName = "yt-dlp.exe";

    private readonly IComponentLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly ILogger<YtDlpDownloadEngine> _logger;
    private readonly string? _ffmpegPath;

    /// <summary>Limite de vitesse au format yt-dlp (ex. « 5M »). Null = illimité.</summary>
    public string? SpeedLimit { get; set; }

    public event EventHandler<ProgressUpdate>? Progress;

    public YtDlpDownloadEngine(
        IComponentLocator locator,
        IProcessRunner runner,
        ILogger<YtDlpDownloadEngine> logger,
        IMediaEngine? mediaEngine = null)
    {
        _locator = locator;
        _runner = runner;
        _logger = logger;
        _ffmpegPath = mediaEngine?.ResolveExecutablePath();
    }

    public string? ResolveExecutablePath() => _locator.Find(ExecutableName);

    public async Task<string?> GetVersionAsync(CancellationToken ct = default)
    {
        var path = ResolveExecutablePath();
        if (path is null) return null;
        var result = await _runner.RunAsync(path, ["--version"], ct: ct, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        return result.Success ? result.StandardOutput.Trim() : null;
    }

    public string BuildFormatSelector(FormatChoice choice, int? height = null) => choice switch
    {
        // « bestvideo* » inclut toutes les résolutions proposées par la source (jusqu'à 8K si disponibles).
        FormatChoice.MeilleureQualite => "bestvideo*+bestaudio/best",
        FormatChoice.VideoAudioFusion => "bestvideo+bestaudio/best",
        FormatChoice.VideoSeule => "bestvideo/best",
        FormatChoice.AudioSeule => "bestaudio/best",
        FormatChoice.Resolution => height is null
            ? "bestvideo+bestaudio/best"
            : $"bestvideo[height<={height}]+bestaudio/best[height<={height}]",
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    public async Task<MediaInfo> AnalyzeAsync(string url, CancellationToken ct = default)
    {
        var executable = ResolveExecutablePath()
            ?? throw new EngineException("yt-dlp est introuvable sur ce système. Vérifiez la configuration des composants dans les Paramètres.");

        var args = new List<string> { "--no-config", "-J", "--no-download", "--flat-playlist" };
        // Un lien YouTube peut contenir en plus l'identifiant d'une liste
        // (radio : watch?v=VIDÉO&list=RD_…). Sans --no-playlist, yt-dlp
        // analyserait toute la liste — l'utilisateur a collé UN lien pour
        // UNE vidéo, on ne lui liste pas 1 000+ éléments.
        if (IsSingleVideoUrl(url))
            args.Add("--no-playlist");
        args.Add(url);

        var result = await _runner.RunAsync(
            executable,
            // --flat-playlist : les playlists (radios, mixes YouTube…) sont
            // listées sans résoudre chaque vidéo individuellement — sinon l'analyse
            // prend des minutes sur les grandes playlists (1 000+ éléments).
            args,
            ct,
            timeout: TimeSpan.FromMinutes(3)).ConfigureAwait(false);

        if (!result.Success)
        {
            var technical = $"code={result.ExitCode} stderr={Truncate(result.StandardError, 500)}";
            throw new EngineException(
                result.TimedOut ? "L'analyse de l'URL a expiré (délai dépassé)." : "L'analyse de l'URL a échoué. Vérifiez que l'adresse est correcte et accessible.",
                technical);
        }

        try
        {
            using var doc = JsonDocument.Parse(result.StandardOutput);
            return ParseMediaInfo(doc.RootElement, url);
        }
        catch (JsonException ex)
        {
            throw new EngineException("La réponse du moteur d'analyse est invalide.", ex.Message, ex);
        }
    }

    /// <summary>Un lien qui cible une vidéo précise (watch?v=… ou youtu.be/…).
    /// S'il embarque aussi un identifiant de liste (radio YouTube), on veut la
    /// vidéo seule, pas la liste entière.</summary>
    private static bool IsSingleVideoUrl(string url) =>
        Regex.IsMatch(url, @"(?:watch\?v=|youtu\.be/)[A-Za-z0-9_-]{5,}", RegexOptions.IgnoreCase);

    private static MediaInfo ParseMediaInfo(JsonElement root, string url)
    {
        var isPlaylist = root.TryGetProperty("_type", out var typeEl) &&
                         typeEl.ValueKind == JsonValueKind.String &&
                         typeEl.GetString() == "playlist";

        var formats = new List<AvailableFormat>();
        if (root.TryGetProperty("formats", out var formatsEl) && formatsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in formatsEl.EnumerateArray())
            {
                var formatId = f.TryGetProperty("format_id", out var fid) ? fid.GetString() : null;
                if (string.IsNullOrWhiteSpace(formatId)) continue;
                formats.Add(new AvailableFormat
                {
                    FormatId = formatId,
                    Extension = f.TryGetProperty("ext", out var ext) ? ext.GetString() : null,
                    VideoCodec = f.TryGetProperty("vcodec", out var vc) ? vc.GetString() : null,
                    AudioCodec = f.TryGetProperty("acodec", out var ac) ? ac.GetString() : null,
                    Width = f.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null,
                    Height = f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null,
                    FileSizeBytes = f.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number ? fs.GetInt64() : null,
                    Bitrate = f.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number ? tbr.GetDouble() : null,
                });
            }
        }

        var playlistItems = new List<PlaylistItem>();
        string? playlistTitle = null;
        if (isPlaylist && root.TryGetProperty("entries", out var entriesEl) && entriesEl.ValueKind == JsonValueKind.Array)
        {
            playlistTitle = root.TryGetProperty("title", out var pt) ? pt.GetString() : null;
            foreach (var entry in entriesEl.EnumerateArray())
            {
                var id = entry.TryGetProperty("id", out var eid) ? eid.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                // En mode --flat-playlist, l'élément expose un tableau « thumbnails »
                // plutôt qu'un champ « thumbnail » unique : on take la plus grande.
                string? itemThumb = entry.TryGetProperty("thumbnail", out var eth) && eth.ValueKind == JsonValueKind.String
                    ? eth.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(itemThumb) &&
                    entry.TryGetProperty("thumbnails", out var thumbsEl) &&
                    thumbsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var thumb in thumbsEl.EnumerateArray())
                    {
                        if (thumb.ValueKind == JsonValueKind.String)
                        {
                            var s = thumb.GetString();
                            if (!string.IsNullOrWhiteSpace(s)) itemThumb = s;
                        }
                    }
                }

                playlistItems.Add(new PlaylistItem
                {
                    Id = id,
                    Title = entry.TryGetProperty("title", out var et) ? et.GetString() : null,
                    DurationSeconds = entry.TryGetProperty("duration", out var ed) && ed.ValueKind == JsonValueKind.Number ? ed.GetInt64() : null,
                    ThumbnailUrl = string.IsNullOrWhiteSpace(itemThumb) ? null : itemThumb,
                    // Un champ « url » absent, vide ou non texte (certains
                    // extracteurs, entrées « album »…) ne doit pas hériter de
                    // l'URL de la liste entière : le ViewModel ignore ces
                    // éléments au moment de la mise en file (avec un message),
                    // plutôt que de télécharger N fois la même liste.
                    Url = entry.TryGetProperty("url", out var eu) && eu.ValueKind == JsonValueKind.String
                        ? (eu.GetString() ?? string.Empty)
                        : string.Empty,
                });
            }
        }

        // Miniature : les playlists YouTube (« radios », mixes) n'exposent aucun
        // champ thumbnail. On retombe sur la miniature de la première vidéo de la
        // playlist, URL reconstruite pour YouTube (i.ytimg.com).
        var thumbnail = root.TryGetProperty("thumbnail", out var th) && th.ValueKind == JsonValueKind.String
            ? th.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(thumbnail) &&
            root.TryGetProperty("thumbnails", out var rootThumbs) &&
            rootThumbs.ValueKind == JsonValueKind.Array)
        {
            foreach (var thumb in rootThumbs.EnumerateArray())
            {
                if (thumb.ValueKind == JsonValueKind.String)
                {
                    var s = thumb.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) thumbnail = s;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(thumbnail) && playlistItems.Count > 0)
        {
            var first = playlistItems[0];
            var extractor = root.TryGetProperty("extractor_key", out var ek) && ek.ValueKind == JsonValueKind.String
                ? ek.GetString()
                : null;
            if (extractor is not null && extractor.Contains("YouTube", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(first.Id))
            {
                thumbnail = $"https://i.ytimg.com/vi/{first.Id}/hqdefault.jpg";
            }
            else
            {
                thumbnail = first.ThumbnailUrl;
            }
        }

        return new MediaInfo
        {
            Id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? url : url,
            Title = root.TryGetProperty("title", out var t) ? t.GetString() : null,
            Url = root.TryGetProperty("webpage_url", out var wu) ? wu.GetString() ?? url : url,
            Uploader = root.TryGetProperty("uploader", out var u) ? u.GetString() : null,
            Channel = root.TryGetProperty("channel", out var c) ? c.GetString() : null,
            DurationSeconds = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : null,
            ThumbnailUrl = string.IsNullOrWhiteSpace(thumbnail) ? null : thumbnail,
            UploadDate = root.TryGetProperty("upload_date", out var ud) ? ud.GetString() : null,
            IsPlaylist = isPlaylist,
            PlaylistTitle = playlistTitle,
            PlaylistItemCount = playlistItems.Count,
            Formats = formats,
            PlaylistItems = playlistItems,
        };
    }

    public async Task<string> DownloadAsync(DownloadTask task, CancellationToken ct = default)
    {
        var executable = ResolveExecutablePath()
            ?? throw new EngineException("yt-dlp est introuvable sur ce système. Vérifiez la configuration des composants dans les Paramètres.");

        var destination = task.DestinationFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(destination);

        var args = new List<string>
        {
            "--no-config",
            "--newline",
            "--no-colors",
            "--no-mtime",
            "--retries", "5",
            "--fragment-retries", "5",
            "-P", destination,
            "-o", "%(title).120B [%(id)s].%(ext)s",
            "-f", ResolveSelector(task),
        };

        if (!string.IsNullOrWhiteSpace(task.OutputContainer))
        {
            args.Add("--merge-output-format");
            args.Add(task.OutputContainer);
        }

        if (_ffmpegPath is not null)
        {
            args.Add("--ffmpeg-location");
            args.Add(_ffmpegPath);
        }

        if (!string.IsNullOrWhiteSpace(SpeedLimit))
        {
            args.Add("--limit-rate");
            args.Add(SpeedLimit);
        }

        args.Add(task.SourceUrl);

        string? lastDestination = null;
        string? lastMergedInto = null;
        // Instant de départ du processus : ancre de la fenêtre des replis de
        // détection du fichier produit quand la tâche n'expose pas son heure
        // de démarrage (plus précis que « il y a une minute »).
        var runStartUtc = DateTime.UtcNow.AddSeconds(-2);

        var result = await _runner.RunAsync(
            executable,
            args,
            ct,
            onStdOutLine: line =>
            {
                if (line.Contains("Destination:", StringComparison.Ordinal))
                    lastDestination = ExtractAfterMarker(line, "Destination:");
                else if (line.Contains("Merging formats into", StringComparison.Ordinal))
                    lastMergedInto = ExtractAfterMarker(line, "Merging formats into");

                var update = YtDlpProgressParser.Parse(line, task.Id);
                if (update is not null)
                    Progress?.Invoke(this, update);
            }).ConfigureAwait(false);

        if (result.WasCancelled || ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);

        if (!result.Success)
        {
            var technical = $"code={result.ExitCode} stderr={Truncate(result.StandardError, 800)}";
            throw new EngineException(
                result.TimedOut
                    ? "Le téléchargement a expiré (délai dépassé)."
                    : "Le téléchargement a échoué. Vérifiez votre connexion ou l'accessibilité de la source.",
                technical);
        }

        // Un produit doit exister ET contenir des données : un stub vide (fusion
        // interrompue, écriture manquée) ne doit pas passer pour un succès.
        static bool ExistsNonEmpty(string? path) =>
            path is not null && File.Exists(path) && new FileInfo(path).Length > 0;

        var outputPath = lastMergedInto ?? lastDestination;
        if (!ExistsNonEmpty(outputPath))
        {
            // Repli 1 : fichier le plus récent dans le dossier de destination,
            // produit depuis le début de la tâche — hors fichiers temporaires
            // du moteur (.part, .ytdl, .tmp) : dans un dossier partagé, le
            // fichier incomplet d'un téléchargement concurrent ne doit pas
            // être retenu comme « produit » par cette tâche.
            var windowStart = task.StartedAtUtc ?? runStartUtc;
            var newest = Directory.EnumerateFiles(destination)
                .Select(f => new FileInfo(f))
                // Revue Phase 2 : un stub 0 octet ne doit pas masquer un artefact valide.
                .Where(f => f.LastWriteTimeUtc >= windowStart && !IsTemporaryArtifact(f) && f.Length > 0)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            outputPath = newest?.FullName;

            // Repli 2 : yt-dlp a trouvé le fichier déjà présent et n'a rien
            // réécrit (« File has already been downloaded »), donc aucun
            // « Destination: » dans la sortie : on le retrouve par l'identifiant
            // de la source (le template de nommage l'embarque dans le nom).
            if (outputPath is null)
            {
                var sourceId = ExtractSourceId(task.SourceUrl);
                if (sourceId is not null)
                {
                    outputPath = Directory.EnumerateFiles(destination)
                        .Select(f => new FileInfo(f))
                        // Revue Phase 2 : même exigence de contenu que le repli 1 —
                        // un stub 0 octet ne doit pas masquer un artefact valide.
                        .Where(f => !IsTemporaryArtifact(f) && f.Length > 0 &&
                                    Path.GetFileNameWithoutExtension(f.FullName).Contains(sourceId, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .FirstOrDefault()?.FullName; // la séquence est en FileInfo : on retourne le chemin
                }
            }
        }

        // Le test explicite « is null » garde l'analyse de flux du compilateur
        // (ExistsNonEmpty, en tant que fonction locale, ne lui suffit pas pour
        // démontrer que outputPath est non-null au retour).
        if (outputPath is null || !ExistsNonEmpty(outputPath))
            throw new EngineException("Le fichier téléchargé est introuvable après exécution du moteur.", "Aucun fichier produit détecté.");

        _logger.LogInformation("Téléchargement terminé : {Path}", outputPath);
        return outputPath;
    }

    /// <summary>Extrait l'identifiant de média d'une URL source (YouTube et
    /// variantes) pour retrouver un fichier déjà téléchargeé dans le dossier
    /// de destination.</summary>
    private static string? ExtractSourceId(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var match = Regex.Match(url, @"(?:v=|youtu\.be/|/videos/|embed/)([A-Za-z0-9_-]{5,})");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Suffixes des fichiers temporaires/incomplets de yt-dlp et des
    /// fusions FFmpeg : jamais un produit final. Sans ce filtre, les replis de
    /// détection pouvaient retenir le « .part » d'un téléchargement concurrent
    /// (même dossier de destination) comme fichier final de cette tâche.</summary>
    private static bool IsTemporaryArtifact(FileInfo file) =>
        file.Extension.ToLowerInvariant() is ".part" or ".ytdl" or ".tmp" or ".temp";

    private static FormatChoice ParseChoice(DownloadTask task) =>
        task.SelectedFormatLabel switch
        {
            "Meilleure qualité" => FormatChoice.MeilleureQualite,
            "Vidéo seule" => FormatChoice.VideoSeule,
            "Audio seule" => FormatChoice.AudioSeule,
            "Vidéo + audio (fusion)" => FormatChoice.VideoAudioFusion,
            _ => FormatChoice.MeilleureQualite,
        };

    /// <summary>
    /// L'UI peut passer soit un libellé, soit un sélecteur yt-dlp complet
    /// dans SelectedFormatId. On préfère le sélecteur explicite.
    /// </summary>
    private string ResolveSelector(DownloadTask task)
    {
        var selector = task.SelectedFormatId;
        if (!string.IsNullOrWhiteSpace(selector) &&
            (selector.Contains('+') || selector.Contains('/') || selector.Contains('[')))
            return selector;

        var label = task.SelectedFormatLabel;
        if (label is not null && label.EndsWith("p", StringComparison.Ordinal) && int.TryParse(label.TrimEnd('p'), out var height))
            return BuildFormatSelector(FormatChoice.Resolution, height);

        return BuildFormatSelector(ParseChoice(task));
    }

    private static string? ExtractAfterMarker(string line, string marker)
    {
        var idx = line.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return null;
        var value = line[(idx + marker.Length)..].Trim().Trim('"');
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
