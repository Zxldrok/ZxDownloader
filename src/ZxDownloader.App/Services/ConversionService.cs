using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.Services;

/// <summary>
/// Création de tâches de conversion à partir d'un fichier déjà téléchargé.
/// La conversion est une tâche à part entière (progression distincte,
/// persistée dans l'historique).
/// </summary>
public sealed class ConversionService
{
    private readonly DownloadManager _manager;
    private readonly IMediaEngine _mediaEngine;

    public ConversionService(DownloadManager manager, IMediaEngine mediaEngine)
    {
        _manager = manager;
        _mediaEngine = mediaEngine;
    }

    public bool CanConvert(DownloadTask task) =>
        task.Status == DownloadStatus.Termine
        && task.Kind != TaskKind.Conversion
        && task.OutputFilePath is not null
        && File.Exists(task.OutputFilePath)
        && _mediaEngine.ResolveExecutablePath() is not null;

    public async Task<DownloadTask> CreateAsync(DownloadTask source, string targetExtension, int? audioBitrateKbps)
    {
        var task = new DownloadTask
        {
            SourceUrl = source.SourceUrl,
            Title = $"{source.Title} (conversion)",
            ThumbnailUrl = source.ThumbnailUrl,
            Kind = TaskKind.Conversion,
            OutputFilePath = source.OutputFilePath!,
            DestinationFolder = source.DestinationFolder,
            SelectedFormatId = audioBitrateKbps is null
                ? targetExtension
                : $"{targetExtension}|{audioBitrateKbps}",
            SelectedFormatLabel = targetExtension.ToUpperInvariant()
                + (audioBitrateKbps is null ? string.Empty : $" · {audioBitrateKbps} kb/s"),
        };
        await _manager.EnqueueAsync(task);
        return task;
    }
}
