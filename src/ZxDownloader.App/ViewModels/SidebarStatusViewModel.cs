using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.ViewModels;

/// <summary>
/// Statut affiché dans la barre latérale : compteurs de tâches et état des
/// composants externes (yt-dlp, FFmpeg). Les compteurs « actifs » et « en file »
/// proviennent de l'état mémoire du gestionnaire ; « terminées » est lu depuis le
/// dépôt SQLite pour survivre aux redémarrages.
/// </summary>
public sealed partial class SidebarStatusViewModel : ObservableObject
{
    private readonly DownloadManager _manager;
    private readonly IDownloadRepository _repository;
    private readonly IDownloadEngine _engine;
    private readonly IMediaEngine _mediaEngine;
    private readonly DispatcherQueue _dispatcher;

    /// <summary>Annule le refresh programmé pour regrouper les rafales d'événements
    /// en un seul passage après ~300 ms de silence.</summary>
    private CancellationTokenSource? _debounceCts;

    /// <summary>Tâches en cours de traitement (analyse, téléchargement, fusion, conversion).</summary>
    [ObservableProperty]
    private int _activeCount;

    /// <summary>Tâches en attente ou en pause.</summary>
    [ObservableProperty]
    private int _queuedCount;

    /// <summary>Tâches terminées au total (source : dépôt SQLite, donc persistées
    /// entre les redémarrages, contrairement à l'état mémoire du gestionnaire).</summary>
    [ObservableProperty]
    private int _completedCount;

    /// <summary>Le binaire yt-dlp a été détecté et a rapporté une version.</summary>
    [ObservableProperty]
    private bool _ytDlpReady;

    /// <summary>Le binaire FFmpeg a été détecté et a rapporté une version.</summary>
    [ObservableProperty]
    private bool _ffmpegReady;

    /// <summary>Texte du tooltip pour yt-dlp : version détectée ou composant absent.</summary>
    [ObservableProperty]
    private string _ytDlpInfo = string.Empty;

    /// <summary>Texte du tooltip pour FFmpeg : version détectée ou composant absent.</summary>
    [ObservableProperty]
    private string _ffmpegInfo = string.Empty;

    /// <summary>Version brute de yt-dlp pour l'affichage inline du pied de barre
    /// latérale (vide si le composant n'est pas détecté). ToolTip n'existe pas
    /// sur les FrameworkElement en WinUI 3 : la version est donc affichée en
    /// petit texte à côté du nom plutôt qu'en tooltip.</summary>
    [ObservableProperty]
    private string _ytDlpVersion = string.Empty;

    /// <summary>Version brute de FFmpeg pour l'affichage inline (vide si absent).</summary>
    [ObservableProperty]
    private string _ffmpegVersion = string.Empty;

    public SidebarStatusViewModel(DownloadManager manager, IDownloadRepository repository,
        IDownloadEngine engine, IMediaEngine mediaEngine, DispatcherQueue dispatcher)
    {
        _manager = manager;
        _repository = repository;
        _engine = engine;
        _mediaEngine = mediaEngine;
        _dispatcher = dispatcher;
    }

    /// <summary>Démarre la surveillance : souscription aux événements du
    /// gestionnaire (rafales débouncées à ~300 ms), premier refresh des
    /// compteurs immédiat, puis lecture détachée des versions des composants
    /// (GetVersionAsync lance les binaires externes : jamais sur le fil UI).</summary>
    public void Start()
    {
        _manager.TaskUpdated += OnTaskUpdated;
        _manager.TaskRemoved += OnTaskRemoved;

        // Fire-and-forget : le refresh lit le dépôt SQLite et ne doit pas
        // bloquer le fil d'appel du constructeur de AppServices.
        _ = RefreshCountersAsync();
        _ = RefreshComponentsAsync();
    }

    private void OnTaskUpdated(object? sender, DownloadTask task) => ScheduleRefresh();
    private void OnTaskRemoved(object? sender, DownloadTask task) => ScheduleRefresh();

    /// <summary>Regroupe les rafales d'événements : chaque événement annule le
    /// refresh précédent et programme un passage unique ~300 ms plus tard.</summary>
    private void ScheduleRefresh()
    {
        _debounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token).ConfigureAwait(false);
                await RefreshCountersAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Rafale plus récente : ce refresh est remplacé par le suivant.
            }
            catch (Exception ex)
            {
                AppServices.Current?.Logger.Warn($"Refresh des compteurs annulé en erreur :: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>Recalcule les compteurs et publie les propriétés sur le fil UI
    /// via le dispatcher. Les compteurs mémoire sont gratuits ; la lecture du
    /// dépôt est best-effort : en cas d'échec la valeur précédente est conservée.</summary>
    private async Task RefreshCountersAsync()
    {
        int active = 0, queued = 0;
        foreach (var task in _manager.ActiveTasks)
        {
            switch (task.Status)
            {
                case DownloadStatus.Analyse:
                case DownloadStatus.Telechargement:
                case DownloadStatus.Fusion:
                case DownloadStatus.Conversion:
                    active++;
                    break;
                case DownloadStatus.EnAttente:
                case DownloadStatus.Pause:
                    queued++;
                    break;
            }
        }

        int completed = CompletedCount;
        try
        {
            var all = await _repository.GetAllAsync().ConfigureAwait(false);
            completed = all.Count(t => t.Status == DownloadStatus.Termine);
        }
        catch (Exception ex)
        {
            // Dépôt momentanément inaccessible : on garde la dernière valeur connue.
            AppServices.Current?.Logger.Warn($"Lecture du dépôt pour le compteur « terminées » échouée :: {ex.GetType().Name}: {ex.Message}");
        }

        // Les événements arrivent sur des threads worker : les propriétés
        // observable sont mises à jour sur le fil UI, comme les autres ViewModels.
        _dispatcher.TryEnqueue(() =>
        {
            ActiveCount = active;
            QueuedCount = queued;
            CompletedCount = completed;
        });
    }

    /// <summary>Lit les versions des composants en détaché (les deux
    /// GetVersionAsync lancent des processus externes), puis publie l'état et
    /// les textes de tooltip sur le fil UI. Public : appelé aussi par
    /// MainWindow après une installation automatique des composants pour
    /// basculer les dots du pied de barre latérale en vert immédiatement.</summary>
    public async Task RefreshComponentsAsync()
    {
        try
        {
            var yt = await _engine.GetVersionAsync().ConfigureAwait(false);
            var ff = await _mediaEngine.GetVersionAsync().ConfigureAwait(false);

            _dispatcher.TryEnqueue(() =>
            {
                YtDlpReady = yt is not null;
                FfmpegReady = ff is not null;
                YtDlpInfo = yt is null ? Loc.Get("component_missing") : $"{Loc.Get("component_version")} : {yt}";
                FfmpegInfo = ff is null ? Loc.Get("component_missing") : $"{Loc.Get("component_version")} : {ff}";
                YtDlpVersion = yt ?? string.Empty;
                FfmpegVersion = ff ?? string.Empty;
            });
        }
        catch (Exception ex)
        {
            // Refresh best-effort : l'UI garde les valeurs par défaut plutôt que
            // de propager une exception depuis le fire-and-forget de Start().
            AppServices.Current?.Logger.Warn($"Lecture des versions des composants échouée :: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
