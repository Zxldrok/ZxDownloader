using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using Microsoft.UI.Xaml;
using ZxDownloader.App.Services;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App;

/// <summary>
/// Coordinateur du parcours « premier lancement ». Quand le marqueur
/// d'installation est absent, il affiche l'assistant (InstallerWindow, même
/// thème sombre que l'app), installe les composants manquants (yt-dlp, FFmpeg)
/// avec suivi de progression, crée le raccourci Bureau, grave le marqueur —
/// puis le bouton « Ouvrir ZX Downloader » laisse place à la fenêtre principale.
/// En échec, l'utilisateur peut réessayer ou quitter l'assistant (le marqueur
/// reste absent : le parcours est rejoué au prochain lancement). Les exceptions
/// du parcours ne crashent jamais l'application.
/// </summary>
public sealed class FirstLaunchCoordinator
{
    private readonly AppServices _services;
    private readonly Action<Window> _openMainWindow;

    // CTS en cours d'installation : annulé si l'utilisateur ferme l'assistant
    // avant la fin (interrompt proprement le téléchargement ; les fichiers
    // temporaires sont nettoyés par le service). Recréé à chaque tentative.
    private CancellationTokenSource? _currentCts;

    public FirstLaunchCoordinator(AppServices services, Action<Window> openMainWindow)
    {
        _services = services;
        _openMainWindow = openMainWindow;
    }

    /// <summary>Point d'entrée (App.OnLaunched) : crée et active l'assistant puis
    /// lance le parcours d'installation en tâche de fond. Ne bloque jamais le
    /// démarrage : toute erreur est journalisée et reflétée dans l'assistant.</summary>
    public void Start()
    {
        var wizard = new InstallerWindow();
        wizard.StartRequested += OnStartRequested;
        wizard.RetryRequested += OnRetryRequested;
        wizard.Closed += (_, _) => _currentCts?.Cancel();
        wizard.Activate();

        _ = RunInstallationAsync(wizard);
    }

    /// <summary>« Ouvrir ZX Downloader » : l'installation a réussi et le marqueur
    /// est gravé. La fenêtre principale est ouverte AVANT la fermeture de
    /// l'assistant pour qu'une fenêtre soit toujours active à aucun instant.</summary>
    private void OnStartRequested(object? sender, EventArgs e)
    {
        if (sender is not InstallerWindow wizard)
            return;

        var main = new MainWindow();
        _openMainWindow(main);
        wizard.Close();
    }

    /// <summary>« Réessayer » : relance le parcours sur le même assistant. Un nouveau
    /// CTS est créé ; DetectMissing ne redemande que les composants toujours
    /// manquants (les succès précédents ne sont pas réinstallés).</summary>
    private void OnRetryRequested(object? sender, EventArgs e)
    {
        if (sender is not InstallerWindow wizard)
            return;

        _ = RunInstallationAsync(wizard);
    }

    private async Task RunInstallationAsync(InstallerWindow wizard)
    {
        // CTS lié à la durée de vie de l'installation en cours : pas de Dispose
        // (objet process-lifetime, aucun timer n'est enregistré dessus — il est
        // libéré par le GC après la tentative). Annulé via wizard.Closed.
        var cts = new CancellationTokenSource();
        _currentCts = cts;

        try
        {
            // Réinitialisation des trois étapes (cas du « Réessayer » inclus).
            wizard.UpdateStep("ytdlp", InstallerStepState.Pending);
            wizard.UpdateStep("ffmpeg", InstallerStepState.Pending);
            wizard.UpdateStep("shortcut", InstallerStepState.Pending);

            var progress = new Progress<InstallerProgress>(update =>
            {
                // DisplayName du service (« yt-dlp » / « FFmpeg ») → id d'étape
                // de l'assistant (« ytdlp » / « ffmpeg »). Les méthodes publiques
                // de l'assistant marshallent elles-mêmes via DispatcherQueue, donc
                // le callback peut survenir depuis un thread du pool.
                var stepId = MapStepId(update.ComponentName);
                if (stepId is null)
                    return;

                wizard.UpdateStep(stepId, InstallerStepState.Active);
                if (update.Phase == InstallerPhase.Download && update.Percent is { } percent)
                    wizard.SetDownloadProgress(stepId, percent);
            });

            var outcome = await _services.ComponentInstaller
                .InstallMissingAsync(progress, cts.Token)
                .ConfigureAwait(false);

            if (outcome.AllSucceeded)
            {
                // Composants en place (ou rien n'était manquant) : étapes vertes.
                wizard.UpdateStep("ytdlp", InstallerStepState.Done);
                wizard.UpdateStep("ffmpeg", InstallerStepState.Done);

                // Raccourci Bureau : best-effort, n'empêche pas le succès global.
                wizard.UpdateStep("shortcut", InstallerStepState.Active);
                var shortcutCreated = CreateShortcut();
                wizard.UpdateStep("shortcut", shortcutCreated ? InstallerStepState.Done : InstallerStepState.Failed);

                // Marqueur gravé AVANT que l'utilisateur puisse fermer l'app : une
                // fermeture brutale se répare elle-même au prochain lancement
                // (DetectMissing ne redemande que les truly manquants).
                _services.InstallMarker.Mark(GetAppVersion());

                wizard.ShowSuccess();
                return;
            }

            // Au moins un composant en échec : reflet dans les étapes + message
            // utilisateur en français (fourni par le service).
            foreach (var installedName in outcome.Installed)
            {
                var stepId = MapStepId(installedName);
                if (stepId is not null)
                    wizard.UpdateStep(stepId, InstallerStepState.Done);
            }
            foreach (var failedName in outcome.Failed)
            {
                var stepId = MapStepId(failedName);
                if (stepId is not null)
                    wizard.UpdateStep(stepId, InstallerStepState.Failed);
            }
            wizard.UpdateStep("shortcut", InstallerStepState.Pending); // non tenté

            wizard.ShowError(outcome.ErrorMessage ?? string.Empty);
            return;
        }
        catch (OperationCanceledException)
        {
            // Assistant fermé pendant l'installation : la fenêtre se ferme et l'app
            // quitte ; le marqueur reste absent → parcours rejoué au prochain
            // lancement. Rien à afficher (l'assistant a disparu).
        }
        catch (Exception ex)
        {
            // Erreur inattendue du parcours : journalisée + reflétée dans l'assistant.
            _services.Logger.Warn($"Parcours premier lancement interrompu :: {ex.GetType().Name} : {ex.Message}");
            wizard.ShowError(ex.Message);
        }
        finally
        {
            _currentCts = null;
        }
    }

    /// <summary>Mapping DisplayName (service) → id d'étape (assistant).</summary>
    private static string? MapStepId(string componentName) => componentName switch
    {
        "yt-dlp" => "ytdlp",
        "FFmpeg" => "ffmpeg",
        _ => null,
    };

    /// <summary>Crée le raccourci Bureau « ZX Downloader.lnk » pointant vers
    /// l'exécutable en cours. Best-effort : false en cas d'échec (cible ou chemin).</summary>
    private bool CreateShortcut()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var shortcutPath = Path.Combine(desktop, "ZX Downloader.lnk");
        return _services.Shortcut.TryCreate(shortcutPath, GetExePath(), "ZX Downloader");
    }

    /// <summary>Chemin de l'exécutable en cours d'exécution. MainModule est correct
    /// en publication dossier ET en single-file ; repli sur le nom d'apphost connu
    /// (ZxDownloader.App.exe) si l'accès échoue.</summary>
    private static string GetExePath()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            var path = proc.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;
        }
        catch
        {
            // MainModule peut lever sur certaines configurations : repli ci-dessous.
        }
        return Path.Combine(AppContext.BaseDirectory, "ZxDownloader.App.exe");
    }

    /// <summary>Version du produit pour la ligne du marqueur d'installation :
    /// InformationalVersion de l'assembly managée (indépendante des ressources PE
    /// de l'apphost), repli « 1.0.0 ».</summary>
    private static string GetAppVersion()
    {
        try
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            var version = assembly.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(version))
                return version;
            return assembly.GetName().Version?.ToString() ?? "1.0.0";
        }
        catch
        {
            return "1.0.0";
        }
    }
}
