using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.ViewModels;

/// <summary>
/// Flux principal : URL → analyse → métadonnées → choix qualité/conteneur
/// → téléchargement avec progression réelle (jamais inventée).
/// </summary>
public sealed partial class DownloadViewModel : ObservableObject
{
    private readonly IDownloadEngine _engine;
    private readonly DownloadManager _manager;
    private readonly ISettingsStore _settings;
    private readonly ThumbnailService _thumbnails;
    private readonly DispatcherQueue _dispatcher;

    private MediaInfo? _result;
    private readonly List<Guid> _trackedTaskIds = [];

    public sealed record QualityOption(string Label, FormatChoice Choice, int? Height);

    public sealed partial class PlaylistItemVm : ObservableObject
    {
        [ObservableProperty]
        private bool _isSelected = true;

        public required PlaylistItem Item { get; init; }
        public string Title => Item.Title ?? Item.Id;
        public string Duration => Item.Duration;
        public string Url => Item.Url;
    }

    public string SectionTitle => Loc.Get("download_section");
    public string UrlLabel => Loc.Get("url_label");
    public string UrlPlaceholder => Loc.Get("url_placeholder");
    public string AnalyzeLabel => Loc.Get("analyze_button");
    public string StartLabel => Loc.Get("start_button");
    public string FormatLabel => Loc.Get("format_label");
    public string ContainerLabel => Loc.Get("container_label");
    public string DestinationLabel => Loc.Get("destination_label");
    public string BrowseLabel => Loc.Get("browse_button");
    public string TitleLabel => Loc.Get("title_label");
    public string ChannelLabel => Loc.Get("channel_label");
    public string DurationLabel => Loc.Get("duration_label");
    public string PlaylistSelectAllLabel => Loc.Get("select_all");
    public string PasteLabel => Loc.Get("paste_button");
    public string AnalyzingLabel => Loc.Get("analyze_running");

    public ObservableCollection<PlaylistItemVm> PlaylistItems { get; } = [];
    public ObservableCollection<QualityOption> QualityOptions { get; } = [];

    [ObservableProperty]
    private string _urlInput = string.Empty;

    [ObservableProperty]
    private bool _isAnalyzing;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    // x:Bind ne sait pas convertir une chaîne en Visibility : les booléens
    // dérivés pilotent la visibilité des messages dans le XAML.
    [ObservableProperty]
    private bool _hasStatusMessage;

    [ObservableProperty]
    private bool _hasError;

    partial void OnStatusMessageChanged(string? value) => HasStatusMessage = value is not null;
    partial void OnErrorMessageChanged(string? value) => HasError = value is not null;

    [ObservableProperty]
    private string? _title;

    [ObservableProperty]
    private string? _channel;

    [ObservableProperty]
    private string _durationText = Loc.Get("no_result");

    [ObservableProperty]
    private BitmapImage? _thumbnail;

    [ObservableProperty]
    private bool _isPlaylist;

    // Le bloc « résultat d'analyse » s'affiche dès qu'une analyse a réussi.
    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private string _playlistInfo = string.Empty;

    [ObservableProperty]
    private QualityOption? _selectedQuality;

    [ObservableProperty]
    private string _selectedContainer = "mp4";

    public IReadOnlyList<string> ContainerOptions { get; } = ["mp4", "mkv", "webm", "mov"];

    [ObservableProperty]
    private string _destinationFolder = string.Empty;

    // Progression du téléchargement lancé (valeurs inconnues = « — »)
    [ObservableProperty]
    private bool _hasProgress;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressText = Loc.Get("progress_unknown");

    [ObservableProperty]
    private string _speedText = "—";

    [ObservableProperty]
    private string _sizeText = "—";

    [ObservableProperty]
    private string _etaText = "—";

    [ObservableProperty]
    private string _taskStatusText = Loc.Get("status_queued");

    public DownloadViewModel(IDownloadEngine engine, DownloadManager manager, ISettingsStore settings,
        ThumbnailService thumbnails, DispatcherQueue dispatcher)
    {
        _engine = engine;
        _manager = manager;
        _settings = settings;
        _thumbnails = thumbnails;
        _dispatcher = dispatcher;

        DestinationFolder = _settings.GetValue("downloads.destination")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        _manager.ProgressReceived += OnProgress;
    }

    private void OnProgress(object? sender, ProgressUpdate update)
    {
        if (!_trackedTaskIds.Contains(update.TaskId))
            return;

        _dispatcher.TryEnqueue(() =>
        {
            HasProgress = true;
            if (update.Percent is not null)
            {
                ProgressPercent = update.Percent.Value;
                ProgressText = $"{update.Percent:F1} %";
            }
            SpeedText = update.SpeedBytesPerSecond is null
                ? "—"
                : $"{update.SpeedBytesPerSecond / 1024.0 / 1024.0:F2} Mo/s";
            SizeText = update.DownloadedBytes is null
                ? "—"
                : update.TotalBytes is > 0
                    ? $"{update.DownloadedBytes / 1024.0 / 1024.0:F1} / {update.TotalBytes / 1024.0 / 1024.0:F1} Mo"
                    : $"{update.DownloadedBytes / 1024.0 / 1024.0:F1} Mo";
            EtaText = update.EtaSeconds is null
                ? "—"
                : TimeSpan.FromSeconds(update.EtaSeconds.Value).ToString(@"hh\:mm\:ss");
        });
    }

    public bool CanAnalyze => !IsAnalyzing && !string.IsNullOrWhiteSpace(UrlInput);
    public bool CanStart => _result is not null && SelectedQuality is not null && !IsAnalyzing;

    // x:Bind ne rafraîchit IsEnabled que sur un PropertyChanged de la propriété
    // liée : les booléens dérivés doivent être notifiés manuellement.
    partial void OnUrlInputChanged(string value)
    {
        AnalyzeCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAnalyze));
    }

    partial void OnSelectedQualityChanged(QualityOption? value)
    {
        StartCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanStart));
    }

    partial void OnIsAnalyzingChanged(bool value)
    {
        AnalyzeCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAnalyze));
        OnPropertyChanged(nameof(CanStart));
    }

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        ErrorMessage = null;
        StatusMessage = null;

        var urls = UrlValidator.ExtractUrls(UrlInput);
        if (urls.Count == 0)
        {
            ErrorMessage = Loc.Get("url_invalid");
            return;
        }

        IsAnalyzing = true;
        // Le texte « Analyse en cours… » est désormais affiché par la barre de
        // chargement (ProgressRing) du XAML ; StatusMessage reste pour les autres messages.
        try
        {
            var info = await _engine.AnalyzeAsync(urls[0]);
            ApplyResult(info);
            StatusMessage = null;
        }
        catch (EngineException ex)
        {
            ErrorMessage = ex.Message;
            if (ex.ProprieteTechnique is not null)
                AppServices.Current?.Logger.Debug($"Analyse : {ex.ProprieteTechnique}");
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("error_generic");
            AppServices.Current?.Logger.Error("Analyse échouée", ex);
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    private void ApplyResult(MediaInfo info)
    {
        _result = info;
        HasResult = true;
        // Le bouton « Télécharger » dépend de _result : notifier CanStart
        // pour que le x:Bind du bouton se réactive sans recréer la page.
        OnPropertyChanged(nameof(CanStart));
        Title = info.Title ?? info.Url;
        Channel = info.Channel ?? info.Uploader;
        DurationText = info.Duration;
        IsPlaylist = info.IsPlaylist;

        PlaylistInfo = info.IsPlaylist
            ? $"{Loc.Get("playlist_detected")} : {info.PlaylistItemCount} {Loc.Get("playlist_items")}"
            : string.Empty;

        PlaylistItems.Clear();
        foreach (var item in info.PlaylistItems)
            PlaylistItems.Add(new PlaylistItemVm { Item = item });

        QualityOptions.Clear();
        QualityOptions.Add(new QualityOption(Loc.Get("quality_best"), FormatChoice.MeilleureQualite, null));
        var heights = info.Formats
            .Where(f => f.Height is > 0)
            .Select(f => f.Height!.Value)
            .Distinct()
            .OrderByDescending(h => h);
        foreach (var height in heights)
            QualityOptions.Add(new QualityOption($"{height}p", FormatChoice.Resolution, height));
        QualityOptions.Add(new QualityOption(Loc.Get("quality_video_only"), FormatChoice.VideoSeule, null));
        QualityOptions.Add(new QualityOption(Loc.Get("quality_audio_only"), FormatChoice.AudioSeule, null));

        SelectedQuality = QualityOptions.FirstOrDefault();

        if (info.ThumbnailUrl is not null)
        {
            var url = info.ThumbnailUrl;
            // Téléchargement sur le fil d'arrière-plan, décodage du BitmapImage
            // sur le fil UI (affinité XAML) pour éviter la COMException.
            _ = Task.Run(async () =>
            {
                var bytes = await _thumbnails.DownloadAsync(url);
                if (bytes is null) return;
                _dispatcher.TryEnqueue(async () =>
                {
                    var image = await ThumbnailService.CreateBitmapAsync(bytes);
                    if (image is not null) Thumbnail = image;
                });
            });
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        ErrorMessage = null;
        if (_result is null || SelectedQuality is null)
            return;

        var isAudio = SelectedQuality.Choice == FormatChoice.AudioSeule;
        var kind = isAudio ? TaskKind.Audio : TaskKind.Video;
        var container = isAudio ? null : SelectedContainer;

        var targets = new List<(string Url, string? Title)>();
        if (_result.IsPlaylist && _result.PlaylistItems.Count > 0)
        {
            var selected = PlaylistItems.Where(p => p.IsSelected).ToList();
            if (selected.Count == 0)
            {
                ErrorMessage = Loc.Get("no_items_selected");
                return;
            }
            // Éléments sans URL exploitable (certains extracteurs, entrées
            // « album », éléments de liste en mode flat) : les mettre en file
            // reviendrait à re-télécharger la liste entière N fois, ou à faire
            // échouer le moteur. On les exclut et on le signale.
            var skipped = selected.Count(t => string.IsNullOrWhiteSpace(t.Url));
            var enqueued = selected.Where(t => !string.IsNullOrWhiteSpace(t.Url)).ToList();
            if (enqueued.Count == 0)
            {
                ErrorMessage = Loc.Get("playlist_items_without_url");
                return;
            }
            foreach (var item in enqueued)
                targets.Add((item.Url, item.Title));
            if (skipped > 0)
                ErrorMessage = string.Format(Loc.Get("playlist_items_skipped_no_url"), skipped);
        }
        else
        {
            targets.Add((_result.Url ?? UrlInput, _result.Title));
        }

        foreach (var (url, title) in targets)
        {
            var task = new DownloadTask
            {
                SourceUrl = url,
                Title = title,
                ThumbnailUrl = _result.ThumbnailUrl,
                Kind = kind,
                SelectedFormatLabel = SelectedQuality.Label,
                // Sélecteur explicite : indépendant de la langue de l'interface.
                SelectedFormatId = _engine.BuildFormatSelector(SelectedQuality.Choice, SelectedQuality.Height),
                OutputContainer = container,
                DestinationFolder = DestinationFolder,
            };
            try
            {
                await _manager.EnqueueAsync(task);
                _trackedTaskIds.Add(task.Id);
            }
            catch (InvalidOperationException ex)
            {
                ErrorMessage = ex.Message;
                AppServices.Current?.Logger.Warn(ex.ToString());
            }
        }

        StatusMessage = Loc.Get("download_started");
        TaskStatusText = Loc.Get("status_queued");
        StartCommand.NotifyCanExecuteChanged();
    }

    public void OnFolderChosen(string path) => DestinationFolder = path;
}
