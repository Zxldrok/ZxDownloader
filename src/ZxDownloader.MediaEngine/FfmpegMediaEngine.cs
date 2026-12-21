using Microsoft.Extensions.Logging;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.MediaEngine;

/// <summary>
/// Moteur média basé sur FFmpeg : conversion de conteneurs, extraction
/// audio avec bitrate choisi, copie de flux si compatible (pas de
/// ré-encoding inutile), sondage des codecs.
/// </summary>
public sealed class FfmpegMediaEngine : IMediaEngine
{
    private static readonly HashSet<string> LosslessAudioCodecs =
    [
        "flac", "alac", "pcm_s16le", "pcm_s24le", "pcm_s32le", "truehd", "wavpack",
    ];

    private static readonly HashSet<string> VideoContainers =
    [
        "mp4", "mkv", "webm", "mov", "ts", "m4v",
    ];

    private static readonly HashSet<string> AudioContainers =
    [
        "mp3", "m4a", "flac", "wav", "opus", "ogg", "aac", "wma",
    ];

    private readonly IComponentLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly ILogger<FfmpegMediaEngine> _logger;

    public FfmpegMediaEngine(IComponentLocator locator, IProcessRunner runner, ILogger<FfmpegMediaEngine> logger)
    {
        _locator = locator;
        _runner = runner;
        _logger = logger;
    }

    public string? ResolveExecutablePath() => _locator.Find("ffmpeg.exe");
    public string? ResolveProbePath() => _locator.Find("ffprobe.exe");

    public async Task<string?> GetVersionAsync(CancellationToken ct = default)
    {
        var path = ResolveExecutablePath();
        if (path is null) return null;
        var result = await _runner.RunAsync(path, ["-version"], ct: ct, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!result.Success) return null;
        var firstLine = result.StandardOutput.Split('\n').FirstOrDefault();
        return firstLine?.Trim();
    }

    public async Task<string> ConvertAsync(
        string inputPath,
        string outputExtension,
        AudioBitrate? bitrate,
        bool streamCopyWhenPossible,
        CancellationToken ct = default)
    {
        var ffmpeg = ResolveExecutablePath()
            ?? throw new EngineException("FFmpeg est introuvable sur ce système. Vérifiez la configuration des composants dans les Paramètres.");

        if (!File.Exists(inputPath))
            throw new EngineException("Le fichier source à convertir est introuvable.");

        var ext = outputExtension.TrimStart('.').ToLowerInvariant();
        if (!VideoContainers.Contains(ext) && !AudioContainers.Contains(ext))
            throw new EngineException($"Le format « {ext} » n'est pas pris en charge pour la conversion.");

        var outputPath = BuildOutputPath(inputPath, ext);

        // Copie de flux si le conteneur cible accepte les codecs du source :
        // évite un ré-encoding inutile et préserve la qualité d'origine.
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", inputPath };

        if (streamCopyWhenPossible && CanStreamCopy(inputPath, ext))
        {
            args.AddRange(["-c", "copy", "-map", "0"]);
        }
        else if (AudioContainers.Contains(ext) && bitrate is not null)
        {
            // Extraction/conversion audio avec bitrate explicite.
            args.AddRange(["-vn", "-c:a", AudioCodecFor(ext), "-b:a", $"{(int)bitrate.Value / 1000}k", "-map", "0:a?"]);
        }
        else
        {
            args.AddRange(["-c", "copy", "-map", "0"]);
        }

        args.Add(outputPath);

        // Instant de départ : ancre de la fenêtre des fichiers écrits par CET
        // processus (même pattern que le moteur yt-dlp). Un fichier plus ancien
        // que la fenêtre appartient à un autre essai et ne doit pas être touché.
        var runStartUtc = DateTime.UtcNow.AddSeconds(-2);

        var result = await _runner.RunAsync(ffmpeg, args, ct, timeout: TimeSpan.FromHours(2)).ConfigureAwait(false);

        // Annulation : FFmpeg est tué en pleine écriture et l'annulation est
        // terminale — le fichier partiel ne sera pas repris. Sans ce contrôle
        // (aligné sur YtDlpDownloadEngine), l'annulation d'une conversion
        // remontait en « échec » avec un message trompeur, et le fichier
        // tronqué restait sur le disque en attendant d'être « ouvert » par
        // l'UI comme un produit valide.
        if (result.WasCancelled || ct.IsCancellationRequested)
        {
            DeletePartialOutput(outputPath, runStartUtc);
            throw new OperationCanceledException(ct);
        }

        if (!result.Success)
        {
            // Échec : FFmpeg peut laisser un fichier partiel ou corrompu avant
            // de s'arrêter — on le retire pour ne pas le présenter comme un
            // produit ouvrable.
            DeletePartialOutput(outputPath, runStartUtc);
            var technical = $"code={result.ExitCode} stderr={Truncate(result.StandardError, 600)}";
            throw new EngineException(
                "La conversion a échoué. Le format source et le format cible ne sont peut-être pas compatibles.",
                technical);
        }

        _logger.LogInformation("Conversion terminée : {Input} → {Output}", inputPath, outputPath);
        return outputPath;
    }

    /// <summary>Supprime le fichier de sortie s'il a été écrit par cet essai
    /// (fenêtre temporelle de démarrage) : le nettoyage ne doit jamais toucher
    /// un fichier plus ancien produit par un autre processus. Un échec de
    /// suppression (fichier verroulé par l'antivirus ou l'indexation) est
    /// journalisé mais n'empêche pas l'exception d'origine de remonter.</summary>
    private void DeletePartialOutput(string outputPath, DateTime windowStartUtc)
    {
        try
        {
            if (File.Exists(outputPath) && new FileInfo(outputPath).LastWriteTimeUtc >= windowStartUtc)
                File.Delete(outputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Fichier partiel {Path} non supprimé après l'échec de la conversion.", outputPath);
        }
    }

    /// <summary>
    /// La copie de flux n'est possible que si les codecs du fichier source
    /// sont acceptés tel quel dans le conteneur cible (conteneurs "universels").
    /// </summary>
    private bool CanStreamCopy(string inputPath, string targetExt)
    {
        // Sans sondage fiable, on ne copie que vers des conteneurs souples
        // (mkv) ou identiques au conteneur source détecté par extension.
        var sourceExt = Path.GetExtension(inputPath).TrimStart('.').ToLowerInvariant();
        return targetExt == sourceExt || targetExt == "mkv";
    }

    private static string AudioCodecFor(string ext) => ext switch
    {
        "mp3" => "libmp3lame",
        "m4a" => "aac",
        "flac" => "flac",
        "opus" => "libopus",
        "ogg" => "libvorbis",
        "aac" => "aac",
        "wma" => "wmav2",
        _ => throw new EngineException($"Aucun codec audio disponible pour « {ext} »."),
    };

    private static string BuildOutputPath(string inputPath, string ext)
    {
        var dir = Path.GetDirectoryName(inputPath) ?? ".";
        var name = Path.GetFileNameWithoutExtension(inputPath);
        var candidate = Path.Combine(dir, $"{name}.{ext}");
        int i = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{name} ({i}).{ext}");
            i++;
        }
        return candidate;
    }

    public async Task<MediaProbeResult> ProbeAsync(string filePath, CancellationToken ct = default)
    {
        var probe = ResolveProbePath() ?? ResolveExecutablePath();
        if (probe is null)
            throw new EngineException("FFmpeg/ffprobe est introuvable sur ce système.");

        if (!File.Exists(filePath))
            throw new EngineException("Le fichier à sonder est introuvable.");

        var result = await _runner.RunAsync(
            probe,
            ["-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "csv=p=0", filePath],
            ct,
            timeout: TimeSpan.FromMinutes(2)).ConfigureAwait(false);

        var videoCodecs = new List<string>();
        var audioCodecs = new List<string>();
        foreach (var line in result.StandardOutput.Split('\n'))
        {
            var parts = line.Trim().Split(',');
            if (parts.Length >= 2)
            {
                // ffprobe CSV output order can vary: "codec_type,codec_name" or
                // "codec_name,codec_type". Detect which field is the type.
                var type = parts[0] is "video" or "audio" ? parts[0] : parts[1];
                var codec = parts[0] is "video" or "audio" ? parts[1] : parts[0];
                if (type == "video") videoCodecs.Add(codec);
                else if (type == "audio") audioCodecs.Add(codec);
            }
        }

        return new MediaProbeResult
        {
            FilePath = filePath,
            Container = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant(),
            VideoCodecs = videoCodecs,
            AudioCodecs = audioCodecs,
            Success = result.Success,
            RawOutput = result.StandardOutput,
        };
    }

    /// <summary>Indique si le bitrate est applicable (codec audio non lossless).</summary>
    public static bool BitrateApplicable(string audioCodec) =>
        !LosslessAudioCodecs.Contains(audioCodec.ToLowerInvariant());

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
