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
    // Type de la page affichée : la navigation bascule la visibilité des pages
    // hébergées dans PageHost (elles sont pré-créées et conservées, ce qui
    // supprime la reconstruction de l'arbre visuel à chaque clic — cause de la
    // lenteur d'ouverture des onglets).
    private Type? _currentPageType;
    private readonly Dictionary<Type, Page> _pages = [];
    private readonly DispatcherQueueTimer _bannerTimer;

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

        // Bloc d'état du pied de barre latérale : les propriétés du ViewModel
        // sont marshallées sur le fil UI par le ViewModel lui-même, donc le
        // handler ci-dessous s'exécute sur le fil UI sans marshallé additionnel.
        _services.SidebarStatusVm.PropertyChanged += (_, _) => ApplySidebarStatus();
        ApplySidebarStatus();
        _services.SidebarStatusVm.Start();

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

        // Les quatre pages sont pré-créées et hébergées dans PageHost, puis
        // basculées par visibilité. La plus lourde (HistoryPage) est créée
        // en premier pour que l'échec défensif ci-dessous reste possible ;
        // une page dont la création échoue est créée à la volée au clic
        // (avec l'erreur journalisée).
        foreach (var t in new[] { typeof(DownloadPage), typeof(QueuePage), typeof(HistoryPage), typeof(SettingsPage) })
        {
            try
            {
                var page = (Page)Activator.CreateInstance(t)!;
                _pages[t] = page;
                PageHost.Children.Add(page);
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
            if (_pages.TryGetValue(typeof(HistoryPage), out var history) &&
                _pages.TryGetValue(typeof(DownloadPage), out var download))
            {
                history.Visibility = Visibility.Visible;
                download.Visibility = Visibility.Collapsed;
                _currentPageType = typeof(DownloadPage);
            }
        }
        catch (Exception ex)
        {
            AppServices.Current?.Logger.Error($"Échauffement de l'historique impossible", ex);
        }

        // La page courante est visible au démarrage.
        ShowPage(typeof(DownloadPage));

    }

    /// <summary>Bascule l'affichage sur une page hébergée dans PageHost :
    // seule la visibilité change, les arbres visuels des pages pré-créées
    // sont conservés d'un clic à l'autre (navigation instantanée).</summary>
    private void ShowPage(Type target)
    {
        if (!_pages.TryGetValue(target, out var page))
        {
            try
            {
                page = (Page)Activator.CreateInstance(target)!;
                _pages[target] = page;
                PageHost.Children.Add(page);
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

        foreach (var other in _pages.Values)
            other.Visibility = ReferenceEquals(other, page) ? Visibility.Visible : Visibility.Collapsed;
        _currentPageType = target;
    }

    private void ApplyLabels()
    {
        NavDownload.Content = Loc.Get("nav_download");
        NavQueue.Content = Loc.Get("nav_queue");
        NavHistory.Content = Loc.Get("nav_history");
        NavSettings.Content = Loc.Get("nav_settings");
        ApplySidebarStatus();
    }

    /// <summary>Met à jour le bloc d'état du pied de barre latérale depuis le
    /// ViewModel : libellés localisés, compteurs d'activité et dots de santé
    /// des composants (verts si détectés, rouges sinon, version en tooltip).
    /// Appelée à la construction, à chaque changement de propriété du ViewModel
    /// (déjà marshallé sur le fil UI par le ViewModel) et à chaque changement
    /// de langue.</summary>
    private void ApplySidebarStatus()
    {
        var vm = _services.SidebarStatusVm;
        var res = Application.Current!.Resources;

        SidebarActivityLabel.Text = Loc.Get("sidebar_activity");
        SidebarComponentsLabel.Text = Loc.Get("sidebar_components");
        YtDlpName.Text = Loc.Get("component_ytdlp");
        FfmpegName.Text = Loc.Get("component_ffmpeg");

        SidebarActiveText.Text = string.Format(Loc.Get("sidebar_running"), vm.ActiveCount);
        SidebarQueuedText.Text = string.Format(Loc.Get("sidebar_queued"), vm.QueuedCount);
        SidebarCompletedText.Text = string.Format(Loc.Get("sidebar_done"), vm.CompletedCount);

        // Dots : émeraude quand il y a de l'activité, gris sinon ; les dots
        // composants suivent la détection (vert = prêt, rouge = absent).
        SidebarActiveDot.Fill = vm.ActiveCount > 0
            ? (Microsoft.UI.Xaml.Media.Brush)res["AccentBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)res["TextSecondaryBrush"];
        SidebarQueuedDot.Fill = vm.QueuedCount > 0
            ? (Microsoft.UI.Xaml.Media.Brush)res["AccentBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)res["TextSecondaryBrush"];
        SidebarCompletedDot.Fill = vm.CompletedCount > 0
            ? (Microsoft.UI.Xaml.Media.Brush)res["AccentBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)res["TextSecondaryBrush"];

        // Dots composants : vert si détecté, rouge sinon. La version détectée
        // est affichée en petit texte à côté du nom (ToolTip n'existe pas sur
        // les FrameworkElement en WinUI 3 — breaking change depuis UWP).
        YtDlpDot.Fill = vm.YtDlpReady
            ? (Microsoft.UI.Xaml.Media.Brush)res["SuccessBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)res["DangerBrush"];
        YtDlpVersionText.Text = vm.YtDlpVersion;

        FfmpegDot.Fill = vm.FfmpegReady
            ? (Microsoft.UI.Xaml.Media.Brush)res["SuccessBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)res["DangerBrush"];
        FfmpegVersionText.Text = vm.FfmpegVersion;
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
        ShowPage(target);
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
                    // récupère via le conteneur de pages déjà en place dans la
                    // fenêtre.
                    XamlRoot = PageHost.XamlRoot,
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
                ShowPage(typeof(QueuePage));
                ApplySelectionState(NavQueue);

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
