using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions; // NullLogger
using ZxDownloader.Core; // IComponentLocator (Contracts.cs)
using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>
/// Tests du service d'installation automatique des composants externes
/// (yt-dlp, FFmpeg). Le téléchargement réseau est substitué par une écriture
/// de payload local (DownloadToFileAsync est public virtual pour ce cas).
/// </summary>
public class ComponentInstallerServiceTests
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

    /// <summary>Faux runner : enregistre les appels et répond Success, sauf échec de vérification configuré.</summary>
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<(string Executable, string[] Arguments)> Calls { get; } = [];

        /// <summary>Si true, l'appel de vérification "--version" renvoie un code 1 (échec).</summary>
        public bool FailYtDlpVersionCheck { get; init; }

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

            var exitCode = FailYtDlpVersionCheck && args.Contains("--version") ? 1 : 0;
            return Task.FromResult(new ProcessResult
            {
                ExitCode = exitCode,
                StandardOutput = exitCode == 0 ? "version 1.0" : string.Empty,
                StandardError = exitCode == 0 ? string.Empty : "erreur simulée",
            });
        }
    }

    /// <summary>Sous-classe qui substitue le téléchargement réseau par un payload local.</summary>
    private sealed class TestableInstaller : ComponentInstallerService
    {
        public TestableInstaller(
            IComponentLocator locator,
            IProcessRunner runner,
            ILogger<ComponentInstallerService> logger,
            string componentsFolder)
            : base(locator, runner, logger, componentsFolder) { }

        /// <summary>Écrit un payload local au lieu d'appeler le réseau : bytes quelconques pour yt-dlp, un ZIP construit en mémoire pour FFmpeg.</summary>
        public override Task DownloadToFileAsync(
            string url,
            string filePath,
            IProgress<InstallerProgress>? progress,
            string componentName,
            CancellationToken ct)
        {
            if (componentName == "yt-dlp")
            {
                File.WriteAllBytes(filePath, new byte[] { 0x7F, 0x45, 0x4C, 0x46, 42, 42, 42 }); // payload fictif
            }
            else
            {
                // Archive simulant le ZIP gyan.dev : bin\ffmpeg.exe, bin\ffprobe.exe + fichier poubelle hors bin\.
                // Chaque flux d'entrée est Fermé (scope) avant la création de l'entrée suivante :
                // ZipArchive refuse la création d'une entrée tant que la précédente reste ouverte.
                using var memory = new MemoryStream();
                using var archive = new ZipArchive(memory, ZipArchiveMode.Create, true);

                using (var ffmpegStream = archive.CreateEntry("ffmpeg-1.0-essentials_build/bin/ffmpeg.exe").Open())
                    ffmpegStream.Write(new byte[] { 1, 2, 3 }, 0, 3);

                using (var ffprobeStream = archive.CreateEntry("ffmpeg-1.0-essentials_build/bin/ffprobe.exe").Open())
                    ffprobeStream.Write(new byte[] { 4, 5, 6 }, 0, 3);

                using (var garbageStream = archive.CreateEntry("ffmpeg-1.0-essentials_build/poubelle.txt").Open())
                    garbageStream.Write(new byte[] { 9 }, 0, 1);

                archive.Dispose(); // flush du catalogue central avant lecture de la mémoire
                File.WriteAllBytes(filePath, memory.ToArray());
            }

            return Task.CompletedTask;
        }
    }

    private static (TestableInstaller Service, FakeLocator Locator, FakeProcessRunner Runner, string Folder)
        CreateFixture(bool ytDlpPresent = false, bool ffmpegPresent = false, bool failYtDlpCheck = false)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"ZxInstallerTests-{Guid.NewGuid():N}");
        var present = new List<string>();
        if (ytDlpPresent) present.Add("yt-dlp.exe");
        if (ffmpegPresent) present.Add("ffmpeg.exe");

        var locator = new FakeLocator([.. present]);
        var runner = new FakeProcessRunner { FailYtDlpVersionCheck = failYtDlpCheck };
        var service = new TestableInstaller(locator, runner, NullLogger<ComponentInstallerService>.Instance, folder);
        return (service, locator, runner, folder);
    }

    [Fact]
    public void DetectMissing_BothPresent_ReturnsEmpty()
    {
        var (service, _, _, folder) = CreateFixture(ytDlpPresent: true, ffmpegPresent: true);
        try
        {
            var missing = service.DetectMissing();
            Assert.Empty(missing);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void DetectMissing_YtDlpAbsent_ReturnsSingleEntry()
    {
        var (service, _, _, folder) = CreateFixture(ffmpegPresent: true);
        try
        {
            var missing = service.DetectMissing();
            Assert.Single(missing);
            Assert.Equal("yt-dlp.exe", missing[0].ExecutableName);
            Assert.Equal("yt-dlp", missing[0].DisplayName);
            Assert.Equal(25_000_000, missing[0].EstimatedSizeBytes);
            Assert.Equal("GitHub — release officielle yt-dlp", missing[0].SourceDescription);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void DetectMissing_BothAbsent_ReturnsYtDlpThenFfmpeg()
    {
        var (service, _, _, folder) = CreateFixture();
        try
        {
            var missing = service.DetectMissing();
            Assert.Equal(2, missing.Count);
            Assert.Equal("yt-dlp", missing[0].DisplayName);
            Assert.Equal(25_000_000, missing[0].EstimatedSizeBytes);
            Assert.Equal("FFmpeg", missing[1].DisplayName);
            Assert.Equal(95_000_000, missing[1].EstimatedSizeBytes);
            Assert.Equal("gyan.dev — build Windows officiel essentials", missing[1].SourceDescription);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task InstallMissingAsync_FakeDownload_InstallsAndVerifiesEverything()
    {
        var (service, locator, runner, folder) = CreateFixture();
        try
        {
            var outcome = await service.InstallMissingAsync();

            Assert.True(outcome.AllSucceeded, $"Installation inattendue en échec : {outcome.ErrorMessage}");
            Assert.Contains("yt-dlp", outcome.Installed);
            Assert.Contains("FFmpeg", outcome.Installed);
            Assert.Empty(outcome.Failed);
            Assert.Null(outcome.ErrorMessage);

            // Les trois exécutables doivent atterrir dans le dossier de composants avec les noms exacts.
            Assert.True(File.Exists(Path.Combine(folder, "yt-dlp.exe")));
            Assert.True(File.Exists(Path.Combine(folder, "ffmpeg.exe")));
            Assert.True(File.Exists(Path.Combine(folder, "ffprobe.exe")));

            // Le locator doit recevoir le dossier de composants après au moins une installation réussie.
            Assert.Contains(folder, locator.AddedFolders);

            // Le runner doit avoir vérifié chaque exécutable avec les arguments convenus.
            var ytDlpChecks = runner.Calls.Where(c =>
                Path.GetFileName(c.Executable) == "yt-dlp.exe" && c.Arguments.Contains("--version")).ToList();
            Assert.Single(ytDlpChecks);

            var ffmpegChecks = runner.Calls.Where(c =>
                Path.GetFileName(c.Executable) == "ffmpeg.exe" && c.Arguments.Contains("-version")).ToList();
            Assert.Single(ffmpegChecks);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task InstallMissingAsync_VerificationFails_MarksFailedAndDeletesFile()
    {
        var (service, _, _, folder) = CreateFixture(failYtDlpCheck: true);
        try
        {
            var outcome = await service.InstallMissingAsync();

            Assert.False(outcome.AllSucceeded);
            Assert.Contains("yt-dlp", outcome.Failed);
            Assert.NotNull(outcome.ErrorMessage);

            // Le fichier yt-dlp produit doit être supprimé après échec de vérification.
            Assert.False(File.Exists(Path.Combine(folder, "yt-dlp.exe")));

            // FFmpeg (vérifié avec -version, non concerné par l'échec configuré) est malgré tout installé.
            Assert.Contains("FFmpeg", outcome.Installed);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task InstallMissingAsync_AlreadyCancelled_ThrowsOperationCanceledException()
    {
        var (service, _, _, folder) = CreateFixture();
        using var cts = new CancellationTokenSource();
        try
        {
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.InstallMissingAsync(ct: cts.Token));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
