using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.ViewModels;

/// <summary>
/// Historique persistant (SQLite) : recherche, filtrage par statut,
/// survit aux redémarrages de l'application.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IDownloadRepository _repository;
    private readonly DownloadManager _manager;
    private readonly ThumbnailService _thumbnails;
    private readonly ConversionService _conversions;
    private readonly DispatcherQueue _dispatcher;

    public ObservableCollection<TaskItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusFilter = Loc.Get("filter_all");

    public IReadOnlyList<string> StatusFilters { get; } =
    [
        Loc.Get("filter_all"),
        Loc.Get("filter_completed"),
        Loc.Get("filter_failed"),
    ];

    public string EmptyText => Items.Count == 0 ? Loc.Get("history_empty") : string.Empty;
    public string SectionTitle => Loc.Get("history_section");
    public string SearchPlaceholder => Loc.Get("search_placeholder");

    public HistoryViewModel(IDownloadRepository repository, DownloadManager manager,
        ThumbnailService thumbnails, ConversionService conversions, DispatcherQueue dispatcher)
    {
        _repository = repository;
        _manager = manager;
        _thumbnails = thumbnails;
        _conversions = conversions;
        _dispatcher = dispatcher;

        // Un retrait effectué depuis la file d'attente (ou une autre liste) doit
        // aussi effacer la ligne de l'historique : le gestionnaire émet TaskRemoved.
        _manager.TaskRemoved += OnTaskRemoved;

        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        // LoadAsync est appelé sans attente (_ = LoadAsync()) : une exception
        // non capturée ici remonterait sur le fil UI et ferait crasher l'app
        // (notamment lors de la première navigation vers Historique).
        try
        {
            var query = SearchQuery.Trim();
            IReadOnlyList<DownloadTask> tasks = string.IsNullOrEmpty(query)
                ? await _repository.GetAllAsync()
                : await _repository.SearchAsync(query);

            var filter = StatusFilter;
            if (filter == Loc.Get("filter_completed"))
                tasks = tasks.Where(t => t.Status == DownloadStatus.Termine).ToList();
            else if (filter == Loc.Get("filter_failed"))
                tasks = tasks.Where(t => t.Status is DownloadStatus.Echoue or DownloadStatus.Annule).ToList();

            // Garde de fluidité : la liste arrive déjà triée du plus récent au
            // plus ancien ; on n'affiche que les 60 dernières tâches pour que
            // la page reste instantanée même avec un gros historique (chaque
            // ligne realisée est un poids pour le fil UI). La recherche permet
            // de retrouver les plus anciennes.
            if (tasks.Count > 60)
                tasks = tasks.Take(60).ToList();

            _dispatcher.TryEnqueue(() =>
            {
                Items.Clear();
                foreach (var task in tasks)
                {
                    var item = new TaskItemViewModel(task, _manager, _thumbnails, _conversions, _dispatcher);
                    item.RequestConversion += async (_, source) => await ConversionDialog.ShowAsync(_conversions, source);
                    // Ligne périmée retirée directement (tâche absente de la file
                    // active) : le ViewModel demande sa suppression de la liste.
                    item.RowRemoved += (_, _) =>
                    {
                        if (Items.Remove(item))
                            OnPropertyChanged(nameof(EmptyText));
                    };
                    Items.Add(item);
                }
                OnPropertyChanged(nameof(EmptyText));
            });
        }
        catch (Exception ex)
        {
            AppServices.Current?.Logger.Error($"Chargement de l'historique impossible", ex);
        }
    }

    /// <summary>Une tâche a été retirée ailleurs (file d'attente) : la ligne
    /// correspondante quitte l'historique affiché.</summary>
    private void OnTaskRemoved(object? sender, DownloadTask task) =>
        _dispatcher.TryEnqueue(() =>
        {
            var victim = Items.FirstOrDefault(i => i.Task.Id == task.Id);
            if (victim is not null && Items.Remove(victim))
                OnPropertyChanged(nameof(EmptyText));
        });

    // Debounce : la recherche se recharge 300 ms après la dernière frappe au
    // lieu de rejouer la requête SQLite et de recréer les lignes à chaque
    // touche (cause du lag ressenti en tapant dans la recherche).
    private CancellationTokenSource? _reloadCts;

    private void ScheduleReload()
    {
        _reloadCts?.Cancel();
        _reloadCts = new CancellationTokenSource();
        var ct = _reloadCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, ct);
                await LoadAsync();
            }
            catch (OperationCanceledException) { }
        });
    }

    partial void OnSearchQueryChanged(string value) => ScheduleReload();
    partial void OnStatusFilterChanged(string value) => ScheduleReload();
}
