using System.Diagnostics;
using Microsoft.UI.Dispatching;
using ZxDownloader.App.ViewModels;
using ZxDownloader.Core;
using ZxDownloader.Core.Services;
using ZxDownloader.DownloadEngine;
using ZxDownloader.MediaEngine;
using ZxDownloader.Persistence;

namespace ZxDownloader.App.Services;

/// <summary>
/// Racine de composition : construit tous les services de l'application
/// (injection manuelle via interfaces, testable et centralisée).
/// </summary>
public sealed class AppServices
{
    public static AppServices? Current { get; private set; }

    public string DataFolder { get; }
    public string LogFolder { get; }
    public string ComponentsFolder { get; }
    public FileLogger Logger { get; }
    public IComponentLocator Locator { get; }
    public IProcessRunner Runner { get; }
    // Installateur automatique des composants manquants (yt-dlp, FFmpeg) au
    // premier lancement : détecte, télécharge depuis les sources officielles,
    // vérifie les binaires et enregistre le dossier dans le locator.
    public ComponentInstallerService ComponentInstaller { get; }
    // Marqueur d'installation du premier lancement (%LOCALAPPDATA%\ZXDownloader\
    // install.marker) : sa présence détermine le parcours de démarrage — absent =
    // assistant d'installation, présent = app directe.
    public InstallMarkerService InstallMarker { get; }
    // Création du raccourci Bureau « ZX Downloader » après une installation
    // réussie (best-effort : un échec n'empêche pas le parcours de succès).
    public ShortcutService Shortcut { get; }
    public IMediaEngine MediaEngine { get; }
    public IDownloadEngine Engine { get; }
    public ISettingsStore Settings { get; }
    public IDownloadRepository Repository { get; }
    public DownloadManager Manager { get; }
    public ThumbnailService Thumbnails { get; }
    public ClipboardMonitorService Clipboard { get; }
    public ConversionService Conversions { get; }

    // ViewModels créés une seule fois : l'état de l'interface survit aux navigations.
    public DownloadViewModel DownloadVm { get; }
    public QueueViewModel QueueVm { get; }
    public HistoryViewModel HistoryVm { get; }
    public SettingsViewModel SettingsVm { get; }
    // Bloc d'état du pied de barre latérale (compteurs d'activité + santé des
    // composants). Start() est appelé par MainWindow après la construction,
    // pour que les journalisations d'erreurs best-effort fonctionnent.
    public SidebarStatusViewModel SidebarStatusVm { get; }

    private AppServices()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DataFolder = Path.Combine(localAppData, "ZXDownloader");
        LogFolder = Path.Combine(DataFolder, "logs");
        ComponentsFolder = Path.Combine(DataFolder, "components");
        Directory.CreateDirectory(DataFolder);
        Directory.CreateDirectory(LogFolder);
        Directory.CreateDirectory(ComponentsFolder);

        Logger = new FileLogger(Path.Combine(LogFolder, $"zx-downloader-{DateTime.UtcNow:yyyyMMdd}.log"));
        // Purge au démarrage : les fichiers journaux plus vieux que la rétention
        // (30 jours) sont supprimés — sinon le dossier logs s'accumule
        // indéfiniment. Un fichier verrouillé par une autre instance est ignoré.
        Logger.PurgeOldLogs();
        // Le journal file est désormais branché sur tous les services : un
        // NullLogger avalait silencieusement les erreurs des moteurs et du
        // gestionnaire de file (échecs « invisibles » dans les logs).
        Locator = new ComponentLocator(new FileLoggerAdapter<ComponentLocator>(Logger));
        Locator.AddSearchFolder(ComponentsFolder);
        Runner = new ProcessRunner(new FileLoggerAdapter<ProcessRunner>(Logger));
        ComponentInstaller = new ComponentInstallerService(
            Locator, Runner, new FileLoggerAdapter<ComponentInstallerService>(Logger), ComponentsFolder);
        // Marqueur d'installation (premier lancement) et raccourci Bureau :
        // utilisés par FirstLaunchCoordinator quand le marqueur est absent.
        InstallMarker = new InstallMarkerService(Path.Combine(DataFolder, "install.marker"));
        Shortcut = new ShortcutService();

        MediaEngine = new FfmpegMediaEngine(Locator, Runner, new FileLoggerAdapter<FfmpegMediaEngine>(Logger));
        Engine = new YtDlpDownloadEngine(Locator, Runner, new FileLoggerAdapter<YtDlpDownloadEngine>(Logger), MediaEngine);

        Settings = new SqliteSettingsStore(Path.Combine(DataFolder, "settings.db"), new FileLoggerAdapter<SqliteSettingsStore>(Logger));
        Repository = new SqliteRepository(Path.Combine(DataFolder, "history.db"), new FileLoggerAdapter<SqliteRepository>(Logger));

        Manager = new DownloadManager(Engine, Repository, new FileLoggerAdapter<DownloadManager>(Logger), MediaEngine);
        // Reconciliation au démarrage : les tâches non terminées persistées avant
        // un arrêt (crash, fermeture) sont marquées « interrompue » — détaché pour
        // ne pas bloquer la construction ; les events TaskUpdated mettront à jour
        // les listes une fois les ViewModels branchés.
        _ = Task.Run(() => Manager.ReconcileInterruptedAsync());
        Thumbnails = new ThumbnailService();
        Clipboard = new ClipboardMonitorService();
        Conversions = new ConversionService(Manager, MediaEngine);

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        DownloadVm = new DownloadViewModel(Engine, Manager, Settings, Thumbnails, dispatcher);
        QueueVm = new QueueViewModel(Manager, Thumbnails, Conversions, dispatcher);
        HistoryVm = new HistoryViewModel(Repository, Manager, Thumbnails, Conversions, dispatcher);
        SettingsVm = new SettingsViewModel(Settings, Manager, Clipboard,
            (YtDlpDownloadEngine)Engine, MediaEngine);
        SidebarStatusVm = new SidebarStatusViewModel(Manager, Repository, Engine, MediaEngine, dispatcher);
    }

    public static AppServices Create()
    {
        Current ??= new AppServices();
        return Current;
    }
}

/// <summary>Ouvre un fichier ou un dossier avec l'application par défaut de Windows.</summary>
public static class ShellOps
{
    public static void OpenFile(string path)
    {
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}
