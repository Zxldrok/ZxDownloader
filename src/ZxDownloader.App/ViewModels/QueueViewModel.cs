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
/// File d'attente active : alimentée par les événements du gestionnaire
/// de téléchargement (ajouts, mises à jour, progression).
/// </summary>
public sealed partial class QueueViewModel : ObservableObject
{
    private readonly DownloadManager _manager;
    private readonly ThumbnailService _thumbnails;
    private readonly ConversionService _conversions;
    private readonly DispatcherQueue _dispatcher;
    private readonly Dictionary<Guid, TaskItemViewModel> _items = [];

    public ObservableCollection<TaskItemViewModel> Items { get; } = [];

    public string EmptyText => Items.Count == 0 ? Loc.Get("queue_empty") : string.Empty;
    public string SectionTitle => Loc.Get("queue_section");

    public QueueViewModel(DownloadManager manager, ThumbnailService thumbnails,
        ConversionService conversions, DispatcherQueue dispatcher)
    {
        _manager = manager;
        _thumbnails = thumbnails;
        _conversions = conversions;
        _dispatcher = dispatcher;

        _manager.TaskUpdated += OnTaskUpdated;
        _manager.ProgressReceived += OnProgress;
        _manager.TaskRemoved += OnTaskRemoved;

        foreach (var task in manager.ActiveTasks)
            AddItem(task);
    }

    private void OnTaskUpdated(object? sender, DownloadTask task) =>
        _dispatcher.TryEnqueue(() => AddOrUpdate(task));

    private void OnProgress(object? sender, ProgressUpdate update) =>
        _dispatcher.TryEnqueue(() =>
        {
            if (_items.TryGetValue(update.TaskId, out var item))
                item.RefreshFromModel();
        });

    /// <summary>Le gestionnaire a retiré une tâche : la ligne quitte la file
    /// d'attente (l'historique suit via le dépôt SQLite).</summary>
    private void OnTaskRemoved(object? sender, DownloadTask task) =>
        _dispatcher.TryEnqueue(() =>
        {
            if (_items.TryGetValue(task.Id, out var item))
            {
                _items.Remove(task.Id);
                Items.Remove(item);
                OnPropertyChanged(nameof(EmptyText));
            }
        });

    private void AddOrUpdate(DownloadTask task)
    {
        if (!_items.TryGetValue(task.Id, out var item))
        {
            item = new TaskItemViewModel(task, _manager, _thumbnails, _conversions, _dispatcher);
            item.Changed += (_, _) => OnPropertyChanged(nameof(EmptyText));
            item.RequestConversion += async (_, source) => await ConversionDialog.ShowAsync(_conversions, source);
            _items[task.Id] = item;
            Items.Add(item);
        }
        else
        {
            item.RefreshFromModel();
        }
        OnPropertyChanged(nameof(EmptyText));
    }

    private void AddItem(DownloadTask task) => AddOrUpdate(task);

    public void RemoveItem(TaskItemViewModel item)
    {
        if (_items.Remove(item.Task.Id))
        {
            Items.Remove(item);
            OnPropertyChanged(nameof(EmptyText));
        }
    }
}
