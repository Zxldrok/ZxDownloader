using System.IO.Compression;
using Microsoft.Extensions.Logging;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Composant externe absent du système, prêt à être installé.
/// </summary>
public sealed record MissingComponent
{
    /// <summary>Nom exact de l'exécutable attendu par le locator ("yt-dlp.exe" ou "ffmpeg.exe").</summary>
    public required string ExecutableName { get; init; }

    /// <summary>Nom lisible du composant ("yt-dlp" ou "FFmpeg").</summary>
    public required string DisplayName { get; init; }

    /// <summary>Taille approximative du téléchargement, en octets.</summary>
    public long EstimatedSizeBytes { get; init; }

    /// <summary>Description en français de la source officielle du composant.</summary>
    public required string SourceDescription { get; init; }
}

/// <summary>
/// Progression d'une installation en cours.
/// </summary>
public sealed record InstallerProgress
{
    /// <summary>DisplayName du composant en cours ("yt-dlp" / "FFmpeg").</summary>
    public required string ComponentName { get; init; }

    /// <summary>Phase courante de l'installation.</summary>
    public required InstallerPhase Phase { get; init; }

    /// <summary>Pourcentage téléchargé (0-100) pendant le téléchargement, null sinon.</summary>
    public double? Percent { get; init; }

    /// <summary>Nombre d'octets déjà téléchargés, si disponible.</summary>
    public long? DownloadedBytes { get; init; }

    /// <summary>Taille totale annoncée par le serveur, si disponible.</summary>
    public long? TotalBytes { get; init; }
}

/// <summary>
/// Phase d'une installation de composant externe.
/// </summary>
public enum InstallerPhase
{
    /// <summary>Téléchargement du composant depuis la source officielle.</summary>
    Download,

    /// <summary>Extraction / mise en place des fichiers sur disque.</summary>
    Extract,

    /// <summary>Vérification de l'exécutable installé (appel --version / -version).</summary>
    Verify,
}

/// <summary>
/// Résultat d'une tentative d'installation des composants manquants.
/// </summary>
public sealed class ComponentInstallOutcome
{
    internal ComponentInstallOutcome(
        bool allSucceeded,
        IReadOnlyList<string> installed,
        IReadOnlyList<string> failed,
        string? errorMessage)
    {
        AllSucceeded = allSucceeded;
        Installed = installed;
        Failed = failed;
        ErrorMessage = errorMessage;
    }

    /// <summary>True si tous les composants demandés ont été installés et vérifiés (ou si rien n'était demandé).</summary>
    public bool AllSucceeded { get; }

    /// <summary>DisplayNames des composants installés avec succès.</summary>
    public IReadOnlyList<string> Installed { get; }

    /// <summary>DisplayNames des composants en échec.</summary>
    public IReadOnlyList<string> Failed { get; }

    /// <summary>Message utilisateur en français du premier échec, null si tout est OK ou si rien n'était demandé.</summary>
    public string? ErrorMessage { get; }
}

/// <summary>
/// Service d'installation automatique des composants externes (yt-dlp, FFmpeg).
/// Détecte les exécutables manquants via le locator, les télécharge depuis les
/// sources officielles dans le dossier de composants de l'application, les
/// extrait/vérifie (--version / -version) puis les enregistre dans le locator.
/// Les erreurs réseau/IO sont capturées par composant : l'application ne crashe
/// jamais à cause d'un échec d'installation.
/// </summary>
// NB : la classe n'est pas « sealed » — DownloadToFileAsync est public virtual
// (exigence du contrat) pour que les tests substituent un faux téléchargement
// sans réseau. Un membre virtual dans une classe sealed est impossible (CS0549).
public class ComponentInstallerService
{
    /// <summary>URL du binaire officiel yt-dlp (release GitHub « latest »).</summary>
    public const string YT_DLP_URL = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    /// <summary>URL de l'archive « essentials » officielle FFmpeg (gyan.dev, build Windows).</summary>
    public const string FFMPEG_URL = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private const long DownloadTimeoutMinutes = 10;
    private const int ChunkSizeBytes = 64 * 1024; // 64 Ko
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Timeout « idle » par chunk de lecture réseau : si aucune donnée
    /// n'arrive dans ce délai, la connexion est considérée figée et l'échec est
    /// converti en IOException (échec du composant) plutôt qu'un blocage infini.</summary>
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>HttpClient statique : une seule connexion réutilisée, pas de proxy, timeout global 10 min.</summary>
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        UseProxy = false,
    })
    {
        Timeout = TimeSpan.FromMinutes(DownloadTimeoutMinutes),
    };

    private readonly IComponentLocator _locator;
    private readonly IProcessRunner _runner;
    private readonly ILogger<ComponentInstallerService> _logger;
    private readonly string _componentsFolder;

    public ComponentInstallerService(
        IComponentLocator locator,
        IProcessRunner runner,
        ILogger<ComponentInstallerService> logger,
        string componentsFolder)
    {
        _locator = locator;
        _runner = runner;
        _logger = logger;
        _componentsFolder = componentsFolder;
    }

    /// <summary>
    /// Détecte les composants manquants (yt-dlp.exe puis ffmpeg.exe via locator.Find).
    /// Retourne une liste vide si les deux sont présents.
    /// </summary>
    public IReadOnlyList<MissingComponent> DetectMissing()
    {
        var missing = new List<MissingComponent>();

        if (_locator.Find("yt-dlp.exe") is null)
            missing.Add(new MissingComponent
            {
                ExecutableName = "yt-dlp.exe",
                DisplayName = "yt-dlp",
                EstimatedSizeBytes = 25_000_000,
                SourceDescription = "GitHub — release officielle yt-dlp",
            });

        if (_locator.Find("ffmpeg.exe") is null)
            missing.Add(new MissingComponent
            {
                ExecutableName = "ffmpeg.exe",
                DisplayName = "FFmpeg",
                EstimatedSizeBytes = 95_000_000,
                SourceDescription = "gyan.dev — build Windows officiel essentials",
            });

        return missing;
    }

    /// <summary>
    /// Télécharge et installe les composants manquants dans componentsFolder,
    /// avec vérification --version / -version via runner. Séquentiel (pas de
    /// téléchargements parallèles). Lance OperationCanceledException si ct est
    /// annulé à tout moment.
    /// </summary>
    public async Task<ComponentInstallOutcome> InstallMissingAsync(
        IProgress<InstallerProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Création idempotente du dossier de composants.
        Directory.CreateDirectory(_componentsFolder);

        var missing = DetectMissing();
        var installed = new List<string>();
        var failed = new List<string>();
        string? errorMessage = null;

        foreach (var component in missing)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                await InstallComponentAsync(component, progress, ct).ConfigureAwait(false);
                installed.Add(component.DisplayName);
                _logger.LogInformation("Composant {Component} installé et vérifié.", component.DisplayName);
            }
            catch (OperationCanceledException)
            {
                // Annulation utilisateur : propagée, jamais avalée.
                throw;
            }
            catch (Exception ex)
            {
                // Échec réseau/IO/extraction/vérification : un composant en échec
                // n'empêche pas l'installation des autres ni le démarrage de l'app.
                _logger.LogError(ex, "Échec d'installation du composant {Component}.", component.DisplayName);
                failed.Add(component.DisplayName);
                errorMessage ??= $"L'installation de {component.DisplayName} a échoué : {ex.Message}";
            }
        }

        // Le locator déduplique : idempotent même si plusieurs composants ont réussi.
        if (installed.Count > 0)
            _locator.AddSearchFolder(_componentsFolder);

        return new ComponentInstallOutcome(
            allSucceeded: failed.Count == 0 && installed.Count == missing.Count,
            installed,
            failed,
            errorMessage);
    }

    /// <summary>
    /// Téléchargement testable : public virtual pour que les tests substituent
    /// un faux téléchargement (écriture d'un payload local) à la place du réseau.
    /// Télécharge `url` vers `filePath` en signalant la progression (chunks,
    /// Percent/DownloadedBytes/TotalBytes). En cas de HTTP non-succès ou
    /// d'exception : journalisé puis rethrow (l'appelant capture).
    /// </summary>
    public virtual async Task DownloadToFileAsync(
        string url,
        string filePath,
        IProgress<InstallerProgress>? progress,
        string componentName,
        CancellationToken ct)
    {
        try
        {
            using var response = await SharedHttp
                .SendAsync(new HttpRequestMessage(HttpMethod.Get, url), HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            var downloaded = 0L;

            // Écriture asynchrone par chunks de 64 Ko, avec progression par chunk.
            await using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None,
                ChunkSizeBytes, FileOptions.Asynchronous);
            await using var contentStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[ChunkSizeBytes];
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                // Fenêtre d'attente « idle » par chunk : HttpClient.Timeout ne couvre
                // pas la lecture du corps après les en-têtes (ResponseHeadersRead),
                // donc une connexion qui s'arrête mid-stream figerait ReadAsync
                // indéfiniment. Un CTS lié annulé après IdleReadTimeout, recréé à
                // chaque chunk, interrompt la lecture ; l'échec est converti en
                // IOException (échec du composant) et jamais en annulation utilisateur.
                using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idleCts.CancelAfter(IdleReadTimeout);
                int read;
                try
                {
                    read = await contentStream.ReadAsync(buffer.AsMemory(), idleCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException(
                        $"Le téléchargement de {componentName} est figé : aucune donnée reçue depuis {IdleReadTimeout.TotalSeconds:0} s.");
                }

                if (read == 0)
                    break;

                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                downloaded += read;

                progress?.Report(new InstallerProgress
                {
                    ComponentName = componentName,
                    Phase = InstallerPhase.Download,
                    Percent = total is > 0 ? Math.Round(downloaded * 100.0 / total.Value, 1) : null,
                    DownloadedBytes = downloaded,
                    TotalBytes = total,
                });
            }
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Échec du téléchargement de {Component} depuis {Url}.", componentName, url);
            throw;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Échec d'écriture du fichier {File} pour {Component}.", filePath, componentName);
            throw;
        }
    }

    /// <summary>Installe un composant : téléchargement vers un fichier temporaire, mise en place finale, vérification.</summary>
    private async Task InstallComponentAsync(MissingComponent component, IProgress<InstallerProgress>? progress, CancellationToken ct)
    {
        // Nom de fichier temporaire unique (Guid) : deux installations concurrentes
        // ou un temp obsolète d'une tentative précédente ne se marchent pas dessus.
        var extension = component.DisplayName == "yt-dlp" ? ".exe.download" : ".zip.download";
        var tempPath = Path.Combine(_componentsFolder, $"{component.DisplayName}-{Guid.NewGuid():N}{extension}");

        try
        {
            await DownloadToFileAsync(component.DisplayName == "yt-dlp" ? YT_DLP_URL : FFMPEG_URL,
                tempPath, progress, component.DisplayName, ct).ConfigureAwait(false);

            if (component.DisplayName == "yt-dlp")
            {
                // Renommage vers le chemin final attendu par le locator.
                var finalPath = Path.Combine(_componentsFolder, "yt-dlp.exe");
                File.Move(tempPath, finalPath, overwrite: true);

                // En cas d'échec de vérification, le binaire est supprimé : un fichier
                // cassé laissé sur disque serait crédité « installé » par le locator
                // au prochain lancement.
                await VerifyAsync(finalPath, ["--version"], component.DisplayName, progress, ct, [finalPath]).ConfigureAwait(false);
            }
            else
            {
                await InstallFfmpegAsync(tempPath, component, progress, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            // Nettoyage du temp si l'installation du composant a échoué avant la
            // mise en place finale (téléchargement partiel, Move/Verify en échec).
            // En succès, le temp a déjà été renommé/extraité : suppression no-op.
            TryDeleteFile(tempPath);
        }
    }

    /// <summary>Vérifie un exécutable installé (--version / -version) via le runner ;
    /// en cas d'échec, supprime les fichiers produits (`filesToDeleteOnFailure`)
    /// pour qu'un binaire cassé ne soit pas crédité « installé » au prochain lancement.</summary>
    private async Task VerifyAsync(string executable, string[] arguments, string displayName,
        IProgress<InstallerProgress>? progress, CancellationToken ct, string[] filesToDeleteOnFailure)
    {
        progress?.Report(new InstallerProgress { ComponentName = displayName, Phase = InstallerPhase.Verify });

        var result = await _runner.RunAsync(executable, arguments, ct, VerificationTimeout).ConfigureAwait(false);
        if (!result.Success)
        {
            foreach (var file in filesToDeleteOnFailure)
                TryDeleteFile(file);

            _logger.LogWarning("Vérification de {Component} échouée (code {Code}) ; fichier(s) produit(s) supprimé(s).",
                displayName, result.ExitCode);

            throw new InvalidOperationException(
                $"La vérification de {displayName} a échoué (code {result.ExitCode} : {Trim(result.StandardError, result.StandardOutput)}).");
        }
    }

    /// <summary>Extrait l'archive FFmpeg, copie ffmpeg.exe et ffprobe.exe dans le dossier de composants, puis vérifie et nettoie.</summary>
    private async Task InstallFfmpegAsync(string zipPath, MissingComponent component,
        IProgress<InstallerProgress>? progress, CancellationToken ct)
    {
        var extractDir = Path.Combine(_componentsFolder, $"ffmpeg-extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(extractDir);

        try
        {
            progress?.Report(new InstallerProgress { ComponentName = component.DisplayName, Phase = InstallerPhase.Extract });

            // Extraction manuelle entrée par entrée avec GUARD anti zip-slip :
            // toute entrée dont le chemin résout hors du dossier d'extraction est
            // refusée (warning + ignorée) plutôt que propagée. Le préfixe comparé
            // inclut le séparateur de dossier : sinon un dossier voisin partageant
            // le préfixe (ex. « ffmpeg-extract-<abc>2 ») passerait le garde.
            var extractRoot = Path.GetFullPath(extractDir) + Path.DirectorySeparatorChar;
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();

                var fullPath = Path.GetFullPath(Path.Combine(extractDir, entry.FullName));
                if (!fullPath.StartsWith(extractRoot, PathComparison()))
                {
                    _logger.LogWarning("Entrée ZIP suspecte ignorée (zip-slip) : {Entry}", entry.FullName);
                    continue;
                }

                if (string.IsNullOrEmpty(entry.Name))
                    continue; // dossier pur : pas de fichier à créer

                var directory = Path.GetDirectoryName(fullPath)!;
                Directory.CreateDirectory(directory);
                entry.ExtractToFile(fullPath, overwrite: true);
            }

            // Les exécutables attendus se trouvent dans le sous-dossier bin\ de l'archive gyan.dev.
            var ffmpegExe = FindInBin(extractDir, "ffmpeg.exe");
            var ffprobeExe = FindInBin(extractDir, "ffprobe.exe");
            if (ffmpegExe is null || ffprobeExe is null)
                throw new InvalidOperationException(
                    "ffmpeg.exe ou ffprobe.exe introuvable dans le sous-dossier bin\\ de l'archive téléchargée.");

            // Noms EXACTS attendus par le locator : ffmpeg.exe et ffprobe.exe.
            File.Copy(ffmpegExe, Path.Combine(_componentsFolder, "ffmpeg.exe"), overwrite: true);
            File.Copy(ffprobeExe, Path.Combine(_componentsFolder, "ffprobe.exe"), overwrite: true);

            // Échec de vérification : les deux exécutables copiés sont supprimés.
            await VerifyAsync(Path.Combine(_componentsFolder, "ffmpeg.exe"), ["-version"],
                component.DisplayName, progress, ct,
                [Path.Combine(_componentsFolder, "ffmpeg.exe"), Path.Combine(_componentsFolder, "ffprobe.exe")]).ConfigureAwait(false);
        }
        finally
        {
            // Nettoyage du ZIP et du dossier d'extraction, réussi ou échec.
            TryDeleteFile(zipPath);
            TryDeleteDirectory(extractDir);
        }
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Retourne le premier fichier nommé `name` situé sous un dossier « bin » de l'arbre d'extraction.</summary>
    private static string? FindInBin(string root, string name)
    {
        foreach (var file in Directory.EnumerateFiles(root, name, SearchOption.AllDirectories))
        {
            var directoryName = Path.GetFileName(Path.GetDirectoryName(file));
            if (string.Equals(directoryName, "bin", StringComparison.OrdinalIgnoreCase))
                return file;
        }
        return null;
    }

    private static string Trim(string first, string second)
    {
        var text = !string.IsNullOrWhiteSpace(first) ? first : second;
        var summary = text.Split('\n').FirstOrDefault()?.Trim() ?? string.Empty;
        return summary.Length > 200 ? summary[..200] : summary;
    }

    private void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { _logger.LogWarning(ex, "Impossible de supprimer {Path}.", path); }
    }

    private void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException ex) { _logger.LogWarning(ex, "Impossible de supprimer le dossier {Path}.", path); }
    }
}
