using System;
using System.IO;
using Microsoft.UI.Xaml;
using ZxDownloader.App.Services;

namespace ZxDownloader.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>Fenêtre principale, exposée pour les pickers de fichiers.</summary>
    public Window? MainWindow => _window;

    private static string TraceFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ZXDownloader", "logs", "startup.log");

    private static void Trace(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TraceFile)!);
            File.AppendAllText(TraceFile, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { /* la traces ne doit jamais bloquer l'app */ }
    }

    public App()
    {
        Trace("Démarrage du constructeur App()");
        InitializeComponent();
        Trace("Ressources XAML chargées");
        // Le root de composition est créé sur le thread UI, avant la fenêtre.
        AppServices.Create();
        Trace("Services créés");

        UnhandledException += (_, e) =>
        {
            Trace($"EXCEPTION NON GÉRÉE : {e.Exception}");
            e.Handled = true;
        };
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Trace("OnLaunched : vérification du marqueur d'installation");
        try
        {
            var services = AppServices.Current!;
            if (services.InstallMarker.IsInstalled())
            {
                // Parcours nominal (installation déjà effectuée) : la fenêtre
                // principale s'ouvre directement. La vérification des composants
                // reste active en auto-réparation (cas : marqueur présent mais un
                // composant supprimé manuellement).
                _window = new MainWindow();
                Trace("Fenêtre principale créée");
                _window.Activate();
                Trace("Fenêtre principale activée");
                (_window as MainWindow)?.CheckComponentsOnStartup();
                Trace("Vérification des composants lancée");
            }
            else
            {
                // Premier lancement : l'assistant d'installation (même thème sombre
                // que l'app) prend la place de la fenêtre principale. Il installe
                // les composants manquants, crée le raccourci Bureau et grave le
                // marqueur ; « Ouvrir ZX Downloader » ouvre ensuite la principale.
                var coordinator = new FirstLaunchCoordinator(services, window =>
                {
                    _window = window;
                    window.Activate();
                });
                coordinator.Start();
                Trace("Assistant premier lancement activé (marqueur absent)");
            }
        }
        catch (Exception ex)
        {
            Trace($"CRASH OnLaunched : {ex}");
            throw;
        }
    }
}
