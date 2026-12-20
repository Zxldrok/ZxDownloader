using Microsoft.Extensions.Logging;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Localise les exécutables externes (yt-dlp.exe, ffmpeg.exe, ffprobe.exe) :
/// dossier de l'application, dossiers personnalisés, puis PATH système.
/// </summary>
public sealed class ComponentLocator : IComponentLocator
{
    private readonly ILogger<ComponentLocator> _logger;
    private readonly List<string> _folders = [];

    public ComponentLocator(ILogger<ComponentLocator> logger)
    {
        _logger = logger;
    }

    public void AddSearchFolder(string folder)
    {
        if (!string.IsNullOrWhiteSpace(folder) && !contains(_folders, folder))
        {
            _folders.Add(folder);
            _logger.LogInformation("Dossier de recherche de composants ajouté : {Folder}", folder);
        }

        static bool contains(List<string> list, string value) =>
            list.Contains(value, StringComparer.OrdinalIgnoreCase);
    }

    public string? Find(string executableName)
    {
        // 1) Dossiers personnalisés / dossier application
        foreach (var folder in _folders)
        {
            var candidate = Path.Combine(folder, executableName);
            if (File.Exists(candidate))
                return candidate;
        }

        // 2) PATH système
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // Segment de PATH invalide : ignoré, le suivant est testé.
            }
        }

        _logger.LogDebug("{Executable} non trouvé dans les dossiers configurés ni dans le PATH.", executableName);
        return null;
    }
}
