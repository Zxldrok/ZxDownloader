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
        Trace("OnLaunched : création de la fenêtre principale");
        try
        {
            _window = new MainWindow();
            Trace("Fenêtre créée");
            _window.Activate();
            Trace("Fenêtre activée");
        }
        catch (Exception ex)
        {
            Trace($"CRASH OnLaunched : {ex}");
            throw;
        }
    }
}
