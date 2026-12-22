using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions; // NullLogger
using ZxDownloader.Core; // IComponentLocator (Contracts.cs)
using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>
/// Tests de sécurité du service d'installation des composants externes :
/// garde anti zip-slip sur l'extraction FFmpeg, annulation en cours de
/// téléchargement, échec réseau propre. Même technique de substitution que
/// ComponentInstallerServiceTests : DownloadToFileAsync est public virtual et
/// est remplacé par un comportement injecté (fixture ZIP en mémoire, fake
/// respectant le CancellationToken, fake réseau en erreur).
/// </summary>
public class ComponentInstallerSecurityTests
{
    /// <summary>Faux locator : retourne un chemin fictif pour les exécutables « présents », null sinon. Enregistre les dossiers ajoutés.</summary>
    private sealed class FakeLocator : IComponentLocator
    {
        private readonly HashSet<string> _present;

        public List<string> AddedFolders { get; } = [];

        public FakeLocator(params string[] presentExecutables) =>
            _present = new HashSet<string>(presentExecutables, StringComparer.OrdinalIgnoreCase);

        public string? Find(string executableName) =>
            _present.Contains(executableName) ? Path.Combine("C:\\fake", executableName) : null;

        public void AddSearchFolder(string folder) => AddedFolders.Add(folder);
    }

    /// <summary>Faux runner : enregistre les appels et répond Success (vérifications --version / -version).</summary>
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<(string Executable, string[] Arguments)> Calls { get; } = [];

        public Task<ProcessResult> RunAsync(
            string executable,
            IEnumerable<string> arguments,
            CancellationToken ct = default,
            TimeSpan? timeout = null,
            Action<string>? onStdOutLine = null,
            string? workingDirectory = null)
        {
            var args = arguments.ToArray();
            Calls.Add((executable, args));

            return Task.FromResult(new ProcessResult
            {
                ExitCode = 0,
                StandardOutput = "version 1.0",
                StandardError = string.Empty,
            });
        }
    }

    /// <summary>Sous-classe qui substitue le téléchargement réseau par le comportement fourni par le test.
    /// Sans comportement injecté : payload yt-dlp fictif + ZIP gyan.dev valide en mémoire.</summary>
    private sealed class ConfigurableInstaller : ComponentInstallerService
    {
        /// <summary>Signature : (url, filePath, componentName, ct) → Task. Doit respecter ct (annulation).</summary>
        public Func<string, string, string, CancellationToken, Task>? DownloadBehavior { get; init; }

        public ConfigurableInstaller(
            IComponentLocator locator,
            IProcessRunner runner,
            ILogger<ComponentInstallerService> logger,
            string componentsFolder)
            : base(locator, runner, logger, componentsFolder) { }

        public override Task DownloadToFileAsync(
            string url,
            string filePath,
            IProgress<InstallerProgress>? progress,
            string componentName,
            CancellationToken ct)
            => DownloadBehavior is { } behavior
                ? behavior(url, filePath, componentName, ct)
                : DefaultDownload(componentName, filePath);

        private static Task DefaultDownload(string componentName, string filePath)
        {
            if (componentName == "yt-dlp")
            {
                File.WriteAllBytes(filePath, new byte[] { 0x7F, 0x45, 0x4C, 0x46, 42, 42, 42 }); // payload fictif
            }
            else
            {
                File.WriteAllBytes(filePath, BuildZipArchive(includeValidBin: true, includeSlipEntries: false));
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Construit une archive ZIP en mémoire simulant l'archive gyan.dev :
    /// entrées légitimes bin\ffmpeg.exe / bin\ffprobe.exe (optionnelles) et/ou
    /// entrées malveillantes zip-slip (optionnelles). Chaque flux d'entrée est
    /// fermé (scope) avant la création de l'entrée suivante : ZipArchive refuse
    /// la création d'une entrée tant que la précédente reste ouverte.</summary>
    private static byte[] BuildZipArchive(bool includeValidBin, bool includeSlipEntries)
    {
        using var memory = new MemoryStream();
        using var archive = new ZipArchive(memory, ZipArchiveMode.Create, true);

        // Chaque flux d'entrée est Fermé (scope) avant la création de l'entrée
        // suivante : ZipArchive refuse la création d'une entrée tant que la
        // précédente reste ouverte (même piège que le test existant).
        if (includeValidBin)
        {
            using (var ffmpegStream = archive.CreateEntry("ffmpeg-1.0-essentials_build/bin/ffmpeg.exe").Open())
                ffmpegStream.Write(new byte[] { 1, 2, 3 }, 0, 3);

            using (var ffprobeStream = archive.CreateEntry("ffmpeg-1.0-essentials_build/bin/ffprobe.exe").Open())
                ffprobeStream.Write(new byte[] { 4, 5, 6 }, 0, 3);
        }

        if (includeSlipEntries)
        {
            // Entrées zip-slip : remontée au-delà du dossier d'extraction,
            // en backslashes Windows et en slashes Unix — les deux doivent être
            // rejetées par le garde du service.
            using (var slipBackslash = archive.CreateEntry("..\\..\\evil.txt").Open())
                slipBackslash.Write(new byte[] { 0x45, 0x56, 0x49, 0x4C }, 0, 4); // "EVIL"

            using (var slipForward = archive.CreateEntry("../../evil2.txt").Open())
                slipForward.Write(new byte[] { 0x45, 0x56, 0x49, 0x4C }, 0, 4); // "EVIL"
        }

        archive.Dispose(); // flush du catalogue central avant lecture de la mémoire
        return memory.ToArray();
    }

    private static string NewFolder() =>
        Path.Combine(Path.GetTempPath(), $"ZxSecurityTests-{Guid.NewGuid():N}");

    /// <summary>Chemin visé par l'entrée malveillante "..\\..\\evil.txt" depuis le dossier
    /// d'extraction (folder\ffmpeg-extract-{guid}) : folder\..\.. = dossier parent du temp.</summary>
    private static string SlipTargetFolder(string componentsFolder) =>
        Path.GetFullPath(Path.Combine(componentsFolder, "..", ".."));

    [Fact]
    public async Task InstallMissingAsync_ZipSlipEntries_RejectedWithoutWritingOutsideTargetFolder()
    {
        var folder = NewFolder();
        var locator = new FakeLocator();
        var runner = new FakeProcessRunner();
        var service = new ConfigurableInstaller(locator, runner, NullLogger<ComponentInstallerService>.Instance, folder)
        {
            DownloadBehavior = (url, filePath, componentName, ct) =>
            {
                if (componentName == "yt-dlp")
                {
                    File.WriteAllBytes(filePath, new byte[] { 0x7F, 0x45, 0x4C, 0x46, 42, 42, 42 });
                    return Task.CompletedTask;
                }

                // Archive légitime + entrées zip-slip : le garde doit ignorer les
                // secondes et extraire les premières.
                File.WriteAllBytes(filePath, BuildZipArchive(includeValidBin: true, includeSlipEntries: true));
                return Task.CompletedTask;
            },
        };

        // Cibles des entrées malveillantes si le garde était cassé (artefacts du test,
        // nettoyés uniquement s'ils ont été créés par cette régression).
        var slipTarget = Path.GetFullPath(Path.Combine(SlipTargetFolder(folder), "evil.txt"));
        var slipTarget2 = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "evil2.txt"));
        var preExisted1 = File.Exists(slipTarget);
        var preExisted2 = File.Exists(slipTarget2);

        try
        {
            var outcome = await service.InstallMissingAsync();

            // Les entrées légitimes sont installées : le garde refuse uniquement les malveillantes.
            Assert.Contains("yt-dlp", outcome.Installed);
            Assert.True(outcome.Installed.Contains("FFmpeg"), $"ErrorMessage={outcome.ErrorMessage} / Failed=[{string.Join(", ", outcome.Failed)}]");
            Assert.Empty(outcome.Failed);

            // Rien ne doit avoir été écrit hors du dossier de composants.
            Assert.False(File.Exists(slipTarget), "Entrée zip-slip '..\\..\\evil.txt' écrite hors du dossier cible !");
            Assert.False(File.Exists(slipTarget2), "Entrée zip-slip '../../evil2.txt' écrite hors du dossier cible !");

            // Les exécutables légitimes sont bien présents dans le dossier de composants.
            Assert.True(File.Exists(Path.Combine(folder, "ffmpeg.exe")));
            Assert.True(File.Exists(Path.Combine(folder, "ffprobe.exe")));
        }
        finally
        {
            if (!preExisted1 && File.Exists(slipTarget)) File.Delete(slipTarget);
            if (!preExisted2 && File.Exists(slipTarget2)) File.Delete(slipTarget2);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task InstallMissingAsync_ArchiveWithOnlyZipSlipEntries_ComponentFailsCleanly()
    {
        var folder = NewFolder();
        var locator = new FakeLocator();
        var runner = new FakeProcessRunner();
        var service = new ConfigurableInstaller(locator, runner, NullLogger<ComponentInstallerService>.Instance, folder)
        {
            DownloadBehavior = (url, filePath, componentName, ct) =>
            {
                if (componentName == "yt-dlp")
                {
                    File.WriteAllBytes(filePath, new byte[] { 0x7F, 0x45, 0x4C, 0x46, 42, 42, 42 });
                    return Task.CompletedTask;
                }

                // Archive ne contenant QUE des entrées zip-slip : rien d'extrayable
                // dans bin\ → le composant doit finir en Failed, sans exception non gérée.
                File.WriteAllBytes(filePath, BuildZipArchive(includeValidBin: false, includeSlipEntries: true));
                return Task.CompletedTask;
            },
        };

        var slipTarget = Path.GetFullPath(Path.Combine(SlipTargetFolder(folder), "evil.txt"));
        var slipTarget2 = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "evil2.txt"));
        var preExisted1 = File.Exists(slipTarget);
        var preExisted2 = File.Exists(slipTarget2);

        try
        {
            var outcome = await service.InstallMissingAsync(); // ne doit pas lever d'exception

            Assert.False(outcome.AllSucceeded);
            Assert.Contains("FFmpeg", outcome.Failed);
            Assert.Contains("yt-dlp", outcome.Installed); // composant independent n'est pas bloqué
            Assert.NotNull(outcome.ErrorMessage);

            // Rien écrit hors du dossier de composants.
            Assert.False(File.Exists(slipTarget));
            Assert.False(File.Exists(slipTarget2));

            // Pas d'exécutable FFmpeg crédité à tort.
            Assert.False(File.Exists(Path.Combine(folder, "ffmpeg.exe")));
        }
        finally
        {
            if (!preExisted1 && File.Exists(slipTarget)) File.Delete(slipTarget);
            if (!preExisted2 && File.Exists(slipTarget2)) File.Delete(slipTarget2);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task InstallMissingAsync_CancellationDuringDownload_ThrowsOperationCanceledExceptionCleanly()
    {
        var folder = NewFolder();
        var locator = new FakeLocator();
        var runner = new FakeProcessRunner();
        var service = new ConfigurableInstaller(locator, runner, NullLogger<ComponentInstallerService>.Instance, folder)
        {
            DownloadBehavior = async (_, _, _, ct) =>
            {
                // Téléchargement lent simulé : attend l'annulation puis lève
                // OperationCanceledException (Task.Delay respecte le token).
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
        };

        using var cts = new CancellationTokenSource();
        var installTask = service.InstallMissingAsync(ct: cts.Token);

        // L'installation démarre synchroniquement jusqu'au premier await incomplet
        // (le fake), puis l'utilisateur annule en cours de téléchargement.
        await Task.Delay(50);
        cts.Cancel();

        // Annulation propagée proprement : pas de crash, pas d'exception avalée.
        // TaskCanceledException (levée par Task.Delay) dérive d'OperationCanceledException.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installTask);

        // Aucun composant installé ni crédité dans le locator après annulation.
        Assert.Empty(locator.AddedFolders);
        Assert.False(File.Exists(Path.Combine(folder, "yt-dlp.exe")));
        Assert.False(File.Exists(Path.Combine(folder, "ffmpeg.exe")));

        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task InstallMissingAsync_NetworkFailure_MarksComponentsFailedWithoutCrashing()
    {
        var folder = NewFolder();
        var locator = new FakeLocator();
        var runner = new FakeProcessRunner();
        var service = new ConfigurableInstaller(locator, runner, NullLogger<ComponentInstallerService>.Instance, folder)
        {
            DownloadBehavior = (_, _, _, _) => throw new IOException("Échec réseau simulé (connexion interrompue)."),
        };

        try
        {
            var outcome = await service.InstallMissingAsync(); // ne doit pas lever d'exception

            // Les deux composants sont capturés composant par composant : Failed, pas de crash.
            Assert.False(outcome.AllSucceeded);
            Assert.Contains("yt-dlp", outcome.Failed);
            Assert.Contains("FFmpeg", outcome.Failed);
            Assert.Empty(outcome.Installed);
            Assert.NotNull(outcome.ErrorMessage);

            // Rien d'installé sur disque, rien crédité dans le locator.
            Assert.False(File.Exists(Path.Combine(folder, "yt-dlp.exe")));
            Assert.Empty(locator.AddedFolders);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
