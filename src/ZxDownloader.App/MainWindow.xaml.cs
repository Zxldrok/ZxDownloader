using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Pages;
using ZxDownloader.App.Services;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;

namespace ZxDownloader.App;

public sealed partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly Dictionary<string, Page> _pages = [];
    private readonly DispatcherQueueTimer _bannerTimer;
    // Type de la page affichée : Frame.Content est affecté directement (les
    // instances pré-créées sont réutilisées), donc CurrentSourcePageType ne
    // suit pas la navigation et on suit le type nous-mêmes.
    private Type? _currentPageType;

    // Mémoire de la taille de l'écran pour le dimensionnement adaptatif de la
    // fenêtre (WinUI 3 n'expose pas d'API XAML pour cela).
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    public MainWindow()
    {
        InitializeComponent();
        _services = AppServices.Current!;

        // Chrome étendu : la barre de titre dessinée dans le XAML (logo émeraude)
        // prend la place du titre système ; les boutons de fenêtre restent ceux
        // du système, teintés noir pour se fondre dans le design sombre.
        var titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(255, 14, 15, 18);
        titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 35, 35, 38);
        titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 45, 45, 48);
        titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 236, 236, 236);
        titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 14, 15, 18);

        ApplyLabels();
        ApplySelectionState(NavDownload);

        // Taille initiale adaptative : la fenêtre se cale sur l'écran de
        // l'utilisateur (moins 80 px de marge) plutôt qu'une taille fixe trop
        // petite qui masquait les boutons des lignes. Plafonnée pour rester
        // raisonnable sur les grands écrans, planchernée pour les petits.
        var screenW = GetSystemMetrics(SM_CXSCREEN);
        var screenH = GetSystemMetrics(SM_CYSCREEN);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(
            Math.Min(Math.Max(screenW - 80, 960), 1280),
            Math.Min(Math.Max(screenH - 80, 620), 820)));

        _services.SettingsVm.LanguageChanged += _ => ApplyLabels();
        _services.SettingsVm.ClipboardChanged += enabled =>
        {
            if (enabled) _services.Clipboard.Start();
            else _services.Clipboard.Stop();
        };

        // La détection du presse-papiers émet depuis son fil de surveillance :
        // le dialogue de proposition est marshalisé vers le fil UI ci-dessous.
        _services.Clipboard.UrlDetected += OnClipboardUrlDetected;

        _services.Manager.TaskUpdated += OnTaskUpdated;

        _bannerTimer = DispatcherQueue.CreateTimer();
        _bannerTimer.Tick += (_, _) => { NotificationBanner.Visibility = Visibility.Collapsed; };

        ContentFrame.Navigate(typeof(DownloadPage));
        // La page courante est mise en cache pour que les clics de navigation
        // réutilisent l'instance plutôt que de la reconstruire.
        _pages[typeof(DownloadPage).FullName!] = (Page)ContentFrame.Content!;
        _currentPageType = typeof(DownloadPage);

        // Les autres pages sont pré-créées au démarrage : la construction XAML
        // de HistoryPage (la plus lourde) se payait au premier clic et rendait
        // le bouton Historique lent. Échec défensif : la page est alors créée
        // à la volée au clic (avec l'erreur journalisée).
        foreach (var t in new[] { typeof(QueuePage), typeof(HistoryPage), typeof(SettingsPage) })
        {
            try
            {
                _pages[t.FullName!] = (Page)Activator.CreateInstance(t)!;
            }
            catch (Exception ex)
            {
                AppServices.Current?.Logger.Error($"Pré-création de {t.Name} impossible", ex);
            }
        }

        // Échauffement de l'historique : on l'affiche une fois puis revient sur
        // Télécharger (avant l'activation de la fenêtre, donc invisible). La
        // compilation du gabarit des lignes et la réalisation des premières
        // lignes se payent ici plutôt qu'au premier clic : le bouton Historique
        // devient ensuite instantané.
        try
        {
            if (_pages.TryGetValue(typeof(HistoryPage).FullName!, out var history))
            {
                ContentFrame.Content = history;
                ContentFrame.Content = _pages[typeof(DownloadPage).FullName!];
                _currentPageType = typeof(DownloadPage);
            }
        }
        catch (Exception ex)
        {
            AppServices.Current?.Logger.Error($"Échauffement de l'historique impossible", ex);
        }

    }

    private void ApplyLabels()
    {
        NavDownload.Content = Loc.Get("nav_download");
        NavQueue.Content = Loc.Get("nav_queue");
        NavHistory.Content = Loc.Get("nav_history");
        NavSettings.Content = Loc.Get("nav_settings");
    }

    private void OnNavClicked(object sender, RoutedEventArgs e)
    {
        var nav = (Button)sender;
        var target = ReferenceEquals(nav, NavDownload) ? typeof(DownloadPage)
            : ReferenceEquals(nav, NavQueue) ? typeof(QueuePage)
            : ReferenceEquals(nav, NavHistory) ? typeof(HistoryPage)
            : typeof(SettingsPage);

        ApplySelectionState(nav);
        if (_currentPageType == target) return;

        if (!_pages.TryGetValue(target.FullName!, out var page))
        {
            try
            {
                page = (Page)Activator.CreateInstance(target)!;
                _pages[target.FullName!] = page;
            }
            catch (Exception ex)
            {
                // Cas dégradé : ressources XAML introuvables (build périmée ou
                // mélangée). Une page cassée ne doit pas emporter l'application
                // entière : on journalise et on reste sur la page courante.
                AppServices.Current?.Logger.Error($"Navigation vers {target.Name} impossible", ex);
                NotificationBanner.Text = Loc.Get("error_generic");
                NotificationBanner.Visibility = Visibility.Visible;
                _bannerTimer.Stop();
                _bannerTimer.Start();
                return;
            }
        }
        // Navigation vers l'INSTANCE pré-créée : affecter Frame.Content (et non
        // Navigate(typeof(...))) évite de reconstruire la page à chaque clic.
        ContentFrame.Content = page;
        _currentPageType = target;
    }

    /// <summary>Marque l'entrée sélectionnée de la barre latérale (fond et texte).</summary>
    private void ApplySelectionState(Button selected)
    {
        var res = Application.Current!.Resources;
        foreach (var nav in new[] { NavDownload, NavQueue, NavHistory, NavSettings })
        {
            var isSelected = ReferenceEquals(nav, selected);
            nav.Background = isSelected
                ? (Microsoft.UI.Xaml.Media.Brush)res["SubtleSurfaceBrush"]
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(default);
            nav.Foreground = isSelected
                ? (Microsoft.UI.Xaml.Media.Brush)res["TextPrimaryBrush"]
                : (Microsoft.UI.Xaml.Media.Brush)res["TextSecondaryBrush"];
        }
    }

    private void OnTaskUpdated(object? sender, ZxDownloader.Core.Models.DownloadTask task)
    {
        if (!_services.SettingsVm.NotificationsEnabled) return;
        if (task.Status != ZxDownloader.Core.Models.DownloadStatus.Termine
            && task.Status != ZxDownloader.Core.Models.DownloadStatus.Echoue) return;

        // Le gestionnaire de téléchargement émet cet événement depuis son worker
        // (thread d'arrière-plan) : la bannière et le timer vivent sur le thread UI,
        // donc on marshalise — sans quoi WinRT rejette avec un COMException vide.
        DispatcherQueue.TryEnqueue(() =>
        {
            var prefix = task.Status == ZxDownloader.Core.Models.DownloadStatus.Termine
                ? Loc.Get("status_completed")
                : Loc.Get("status_failed");

            NotificationBanner.Text = $"{prefix} — {task.Title}";
            NotificationBanner.Visibility = Visibility.Visible;
            _bannerTimer.Stop();
            _bannerTimer.Start();
        });
    }

    /// <summary>Un lien a été détecté dans le presse-papiers (option activée dans
    /// les paramètres) : on le propose à l'utilisateur via un dialogue. S'il
    /// accepte, une tâche est ajoutée à la file avec les réglages par défaut et
    /// la navigation bascule sur la File d'attente pour suivre le téléchargement.
    /// Cet événement était auparavant défini mais jamais souscrit : l'option
    /// « Détection automatique du presse-papiers » ne produisait aucun effet.</summary>
    private void OnClipboardUrlDetected(object? sender, string url)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = Loc.Get("clipboard_detected_title"),
                    Content = url,
                    PrimaryButtonText = Loc.Get("clipboard_download_button"),
                    CloseButtonText = Loc.Get("clipboard_ignore_button"),
                    // WinUI 3 : Window n'expose pas de propriété XamlRoot ; on la
                    // récupère via le Frame déjà en place dans la fenêtre.
                    XamlRoot = ContentFrame.XamlRoot,
                };
                var choice = await dialog.ShowAsync();
                if (choice != ContentDialogResult.Primary)
                    return;

                var task = new DownloadTask
                {
                    SourceUrl = url,
                    Kind = TaskKind.Video,
                    SelectedFormatLabel = Loc.Get("quality_best"),
                    // Sélecteur de format explicite : indépendant de la langue de l'interface.
                    SelectedFormatId = _services.Engine.BuildFormatSelector(FormatChoice.MeilleureQualite, null),
                    OutputContainer = _services.SettingsVm.DefaultVideoContainer,
                    DestinationFolder = _services.SettingsVm.DestinationFolder,
                };
                await _services.Manager.EnqueueAsync(task);

                // Le téléchargement est visible dans la File d'attente : on l'y montre.
                if (_pages.TryGetValue(typeof(QueuePage).FullName!, out var queuePage))
                {
                    ContentFrame.Content = queuePage;
                    _currentPageType = typeof(QueuePage);
                    ApplySelectionState(NavQueue);
                }

                NotificationBanner.Text = Loc.Get("clipboard_download_started");
                NotificationBanner.Visibility = Visibility.Visible;
                _bannerTimer.Stop();
                _bannerTimer.Start();
            }
            catch (Exception ex)
            {
                AppServices.Current?.Logger.Error("Téléchargement du lien presse-papiers impossible", ex);
                NotificationBanner.Text = Loc.Get("error_generic");
                NotificationBanner.Visibility = Visibility.Visible;
                _bannerTimer.Stop();
                _bannerTimer.Start();
            }
        });
    }
}
