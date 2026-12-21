using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.ViewModels;

/// <summary>
/// Représentation UI d'une tâche (file d'attente ou historique).
/// Les valeurs affichées sont celles de la tâche ; l'inconnu reste « — ».
/// </summary>
public sealed partial class TaskItemViewModel : ObservableObject
{
    private readonly DownloadManager _manager;
    private readonly ThumbnailService _thumbnails;
    private readonly ConversionService _conversions;
    private readonly DispatcherQueue _dispatcher;

    public DownloadTask Task { get; }

    public string Title => string.IsNullOrWhiteSpace(Task.Title) ? Task.SourceUrl : Task.Title;

    private BitmapImage? _thumbnail;
    private bool _thumbStarted;

    /// <summary>Miniature chargée à la demande : le premier accès (realisation de
    /// la ligne par le ListView) déclenche le téléchargement, la ligne s'affiche
    /// immédiatement sans image puis se met à jour quand la miniature arrive.
    /// On évite ainsi la tempête de 150 téléchargements + décodages au démarrage
    /// qui saturait le fil UI et rendait l'ouverture de l'historique lente.</summary>
    public BitmapImage? Thumbnail
    {
        get
        {
            if (_thumbnail is null && !_thumbStarted && !string.IsNullOrWhiteSpace(Task.ThumbnailUrl))
            {
                _thumbStarted = true;
                // Téléchargement hors fil UI, décodage du BitmapImage sur le fil UI
                // (affinité XAML) pour éviter la COMException.
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var bytes = await _thumbnails.DownloadAsync(Task.ThumbnailUrl);
                    if (bytes is null) return;
                    _dispatcher.TryEnqueue(async () =>
                    {
                        var image = await ThumbnailService.CreateBitmapAsync(bytes);
                        if (image is not null) Thumbnail = image;
                    });
                });
            }
            return _thumbnail;
        }
        set
        {
            _thumbnail = value;
            OnPropertyChanged(nameof(Thumbnail));
        }
    }

    public string KindDisplay => Task.Kind switch
    {
        TaskKind.Audio => Loc.Get("kind_audio"),
        TaskKind.Conversion => Loc.Get("kind_conversion"),
        _ => Loc.Get("kind_video"),
    };

    public string StatusDisplay => Task.Status switch
    {
        DownloadStatus.EnAttente => Loc.Get("status_queued"),
        DownloadStatus.Analyse => Loc.Get("status_analyzing"),
        DownloadStatus.Telechargement => Loc.Get("status_downloading"),
        DownloadStatus.Fusion => Loc.Get("status_downloading"),
        DownloadStatus.Conversion => Loc.Get("conversion_running"),
        DownloadStatus.Pause => Loc.Get("status_paused"),
        DownloadStatus.Termine => Loc.Get("status_completed"),
        DownloadStatus.Echoue => Loc.Get("status_failed"),
        DownloadStatus.Annule => Loc.Get("status_cancelled"),
        _ => Task.Status.ToString(),
    };

    public string ProgressDisplay => Task.ProgressDisplay;
    public string SpeedDisplay => Task.SpeedDisplay;
    public string SizeDisplay => Task.SizeDisplay;
    public string EtaDisplay => Task.EtaDisplay;
    public string ErrorDisplay => Task.ErrorMessage ?? string.Empty;
    public bool HasError => !string.IsNullOrEmpty(Task.ErrorMessage);
    public string CompletedDisplay
    {
        get
        {
            var completed = Task.CompletedAtUtc;
            return completed is null
                ? string.Empty
                : $"{Loc.Get("completed_at")} {completed.Value.ToLocalTime():g}";
        }
    }

    public bool IsActive => Task.Status is DownloadStatus.Telechargement
        or DownloadStatus.EnAttente or DownloadStatus.Conversion or DownloadStatus.Pause;

    public bool CanPause => Task.Status == DownloadStatus.Telechargement;
    public bool CanResume => Task.Status == DownloadStatus.Pause;
    public bool CanCancel => IsActive;
    public bool CanRetry => Task.Status is DownloadStatus.Echoue or DownloadStatus.Annule;
    /// <summary>Retrait possible pour tout ce qui n'est pas en cours d'exécution :
    /// une tâche en attente ou en pause peut être retirée sans attendre.</summary>
    public bool CanRemove => Task.Status is not (DownloadStatus.Telechargement
        or DownloadStatus.Analyse or DownloadStatus.Fusion or DownloadStatus.Conversion);
    public bool CanOpenFile => Task.Status == DownloadStatus.Termine
        && Task.OutputFilePath is not null && File.Exists(Task.OutputFilePath);

    public bool CanOpenFolder => Task.DestinationFolder is not null && Directory.Exists(Task.DestinationFolder)
        || (Task.OutputFilePath is not null && Directory.Exists(Path.GetDirectoryName(Task.OutputFilePath) ?? string.Empty));

    /// <summary>Meta-données compactes sur une seule ligne (gain de fluidité :
    /// un seul TextBlock par ligne dans le gabarit au lieu de six).</summary>
    public string MetaDisplay
    {
        get
        {
            var parts = new List<string> { KindDisplay, StatusDisplay };
            foreach (var p in new[] { ProgressDisplay, SpeedDisplay, SizeDisplay, EtaDisplay })
                if (!string.IsNullOrWhiteSpace(p)) parts.Add(p);
            return string.Join("  ·  ", parts);
        }
    }

    public string PauseLabel => Loc.Get("pause_button");
    public string ResumeLabel => Loc.Get("resume_button");
    public string CancelLabel => Loc.Get("cancel_button");
    public string RetryLabel => Loc.Get("retry_button");
    public string RemoveLabel => Loc.Get("remove_button");
    public string OpenFileLabel => Loc.Get("open_file_button");
    public string OpenFolderLabel => Loc.Get("open_folder_button");
    public string ConvertLabel => Loc.Get("conversion_button");

    public event EventHandler? Changed;

    /// <summary>Demande de retrait d'une ligne périmée (absente de la file active) :
    /// le ViewModel créateur retire la ligne de sa liste après suppression en base.</summary>
    public event EventHandler? RowRemoved;

    public TaskItemViewModel(DownloadTask task, DownloadManager manager, ThumbnailService thumbnails,
        ConversionService conversions, DispatcherQueue dispatcher)
    {
        Task = task;
        _manager = manager;
        _thumbnails = thumbnails;
        _conversions = conversions;
        _dispatcher = dispatcher;
        // Les miniatures sont chargées à la première realisation de la ligne
        // (voir le getter Thumbnail) : rien n'est lancé au démarrage.
    }

    /// <summary>Rafraîchit les affichages après une mise à jour du modèle.</summary>
    public void RefreshFromModel()
    {
        // KindDisplay est rafraîchi en plus des affichages de statut/progression :
        // SyncFrom recopie Kind depuis l'instance vivante du gestionnaire.
        // (Title est immuable après création — init-only sur DownloadTask — il ne
        // nécessite aucune notification.)
        OnPropertyChanged(nameof(KindDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(MetaDisplay));
        OnPropertyChanged(nameof(ProgressDisplay));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(EtaDisplay));
        OnPropertyChanged(nameof(ErrorDisplay));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CompletedDisplay));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanOpenFile));
        OnPropertyChanged(nameof(CanOpenFolder));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copie les champs affichables mutables d'une instance vivante du
    /// gestionnaire vers cette ligne. L'historique charge ses propres instances
    /// depuis la base : quand une tâche suivie ici progresse ou se termine dans
    /// le gestionnaire, sa ligne doit refléter le nouvel état sans attendre un
    /// rechargement. Les champs d'identité (Id, SourceUrl, CreatedAtUtc) et les
    /// champs immuables après création (Title, ThumbnailUrl — init-only) ne sont
    /// pas recopiés.</summary>
    public void SyncFrom(DownloadTask source)
    {
        Task.Kind = source.Kind;
        Task.Status = source.Status;
        Task.SelectedFormatLabel = source.SelectedFormatLabel;
        Task.SelectedFormatId = source.SelectedFormatId;
        Task.OutputContainer = source.OutputContainer;
        Task.OutputFilePath = source.OutputFilePath;
        Task.DestinationFolder = source.DestinationFolder;
        Task.ProgressPercent = source.ProgressPercent;
        Task.DownloadedBytes = source.DownloadedBytes;
        Task.TotalBytes = source.TotalBytes;
        Task.SpeedBytesPerSecond = source.SpeedBytesPerSecond;
        Task.EtaSeconds = source.EtaSeconds;
        Task.StartedAtUtc = source.StartedAtUtc;
        Task.CompletedAtUtc = source.CompletedAtUtc;
        Task.ErrorMessage = source.ErrorMessage;
        Task.RetryCount = source.RetryCount;
    }

    public bool CanConvert => _conversions.CanConvert(Task);

    [RelayCommand]
    private void Pause() => _manager.Pause(Task.Id);

    [RelayCommand]
    private void Resume() => _manager.ResumeAsync(Task.Id);

    [RelayCommand]
    private async Task CancelAsync()
    {
        // Action destructive : on confirme avant de stopper le téléchargement
        // en cours (le fichier partiel reste récupérable via « Réessayer »).
        if (!await ConfirmationDialog.ShowAsync(
                Loc.Get("confirm_cancel_title"), Loc.Get("confirm_cancel_message")))
            return;
        await _manager.CancelAsync(Task.Id);
    }

    [RelayCommand]
    private void Retry() => _manager.RetryAsync(Task.Id);

    [RelayCommand]
    private void Remove() => _ = RemoveAsync();

    /// <summary>Retrait du media : si la tâche est dans la file active, le gestionnaire
    /// la retire, supprime l'enregistrement d'historique et émet TaskRemoved (les listes
    /// se mettent à jour toutes seules). Sinon il s'agit d'une ligne périmée chargée
    /// depuis la base : on supprime l'enregistrement et on demande le retrait de la ligne.</summary>
    private async Task RemoveAsync()
    {
        // Action destructive : suppression définitive de la tâche et de son
        // enregistrement dans l'historique ; on demande confirmation.
        if (!await ConfirmationDialog.ShowAsync(
                Loc.Get("confirm_remove_title"), Loc.Get("confirm_remove_message")))
            return;

        if (_manager.Remove(Task.Id))
            return;

        var services = AppServices.Current;
        var repository = services?.Repository;
        if (repository is null)
            return;
        try
        {
            await repository.DeleteAsync(Task.Id);
        }
        catch (Exception ex)
        {
            services!.Logger.Error($"Suppression de l'historique impossible pour la tâche {Task.Id}", ex);
            return; // la ligne reste plutôt que de disparaître sans précaution
        }
        RowRemoved?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (Task.OutputFilePath is not null)
            ShellOps.OpenFile(Task.OutputFilePath);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = Task.DestinationFolder
            ?? (Task.OutputFilePath is null ? null : Path.GetDirectoryName(Task.OutputFilePath));
        if (folder is not null)
            ShellOps.OpenFolder(folder);
    }

    /// <summary>Demande une conversion ; le créateur de cette instance affiche le dialogue.</summary>
    public event EventHandler<DownloadTask>? RequestConversion;

    [RelayCommand]
    private void Convert() => RequestConversion?.Invoke(this, Task);

    public async Task StartConversionAsync(string targetExtension, int? audioBitrateKbps)
    {
        await _conversions.CreateAsync(Task, targetExtension, audioBitrateKbps);
        RefreshFromModel();
    }
}
